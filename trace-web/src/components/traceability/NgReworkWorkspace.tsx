'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import type {
  NgStationInfo,
  NgUnitInfo,
  NgWorkspaceSummary,
  OkScanResult,
  ProductionContext,
  RecordNgResult,
  RecordReworkResult,
} from '@/types';
import { beep } from '@/lib/beep';
import { cn } from '@/lib/cn';
import { formatWibDateTime } from '@/lib/datetime';
import { formatNumber } from '@/lib/formatters';
import { scanInputProps } from '@/lib/scanInput';
import { Icon } from '@/components/ui/Icon';
import { EmptyState, KpiCard, Notice, PageHeader, Panel, StatusBadge } from '@/components/ui/SharedUi';
import type { Tone } from '@/components/ui/SharedUi';
import { ScanCodePreview } from './ScanCodePreview';

export type NgWorkspaceView = 'ng' | 'repair' | 'pairing';

interface NgReworkWorkspaceProps {
  view: NgWorkspaceView;
  pageTitle: string;
  initialRef?: string;
  initialSummary: NgWorkspaceSummary;
  initialStations: NgStationInfo[];
  contextVersion: number | null;
  production: ProductionContext | null;
  reworkActions: string[];
}

interface AlertState {
  tone: 'ok' | 'error' | 'rework';
  text: string;
  stale?: boolean;
  chip?: string;
}

interface QueueProps {
  title: string;
  units: NgUnitInfo[];
  tone: Tone;
  empty: string;
  actionLabel?: string;
  onAction?: (unit: NgUnitInfo) => void;
}

const VIEW_META: Record<NgWorkspaceView, { eyebrow: string; description: string; panelTitle: string; hint: string }> = {
  ng: {
    eyebrow: 'Pos Karantina NG',
    description: 'Catat unit NG yang disisihkan dari line dengan ID Internal, asal station, dan defect-nya.',
    panelTitle: 'Input Pencatatan Unit NG',
    hint: 'Pilih asal station & defect, lalu pindai ID Internal unit NG.',
  },
  repair: {
    eyebrow: 'Pos Perbaikan Unit',
    description: 'Catat penyelesaian repair unit NG sebelum dikembalikan ke station gagalnya pada WO yang sama.',
    panelTitle: 'Input Penyelesaian Repair',
    hint: 'Setiap repair menambah satu percobaan; unit kembali ke station tempat NG terakhir.',
  },
  pairing: {
    eyebrow: 'Station Inspeksi Akhir • Pasca ST-08 Laser QR',
    description: 'Validasi OK akhir dan pasangkan ID Internal yang sudah lulus ST-08 dengan Serial Number PLN.',
    panelTitle: 'Final Station Inspection — Scan OK & Pairing SN PLN',
    hint: 'Pindai ID Internal (INT:) lalu Serial Number PLN (urut +1).',
  },
};

function newKey(prefix: string): string {
  const random =
    globalThis.crypto?.randomUUID?.() ?? `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  return `${prefix}-${random}`.toUpperCase().slice(0, 120);
}

function useIdempotencyKey(prefix: string): { take: (signature: string) => string; reset: () => void } {
  const ref = useRef<{ signature: string; key: string }>({ signature: '', key: newKey(prefix) });
  const take = (signature: string): string => {
    if (ref.current.signature !== signature) ref.current = { signature, key: newKey(prefix) };
    return ref.current.key;
  };
  const reset = (): void => {
    ref.current = { signature: '', key: newKey(prefix) };
  };
  return { take, reset };
}

type PostOutcome<T> = { ok: true; data: T } | { ok: false; error: string; code?: string };

async function postJson<T>(
  path: string,
  body: Record<string, string>,
  contextVersion: number | null,
): Promise<PostOutcome<T>> {
  const headers: Record<string, string> = { 'content-type': 'application/json' };
  if (typeof contextVersion === 'number') headers['x-trace-context-version'] = String(contextVersion);

  let response: Response;
  try {
    response = await fetch(path, { method: 'POST', headers, body: JSON.stringify(body) });
  } catch {
    return {
      ok: false,
      error: 'Tidak dapat menghubungi server. Periksa koneksi lalu ulangi dengan data yang sama.',
    };
  }

  if (response.ok) {
    try {
      return { ok: true, data: (await response.json()) as T };
    } catch {
      return { ok: false, error: 'Respons server tidak dapat dibaca; periksa riwayat unit sebelum mengulang.' };
    }
  }

  try {
    const payload = (await response.json()) as { error?: string; code?: string };
    return { ok: false, error: payload.error ?? 'Transaksi ditolak backend.', code: payload.code };
  } catch {
    return { ok: false, error: `Transaksi ditolak backend (HTTP ${response.status}).` };
  }
}

function staleAlertOf(error: string, code?: string): AlertState {
  const stale = code === 'CONTEXT_STALE' || code === 'NO_PRODUCTION_SESSION';
  return {
    tone: 'error',
    text: stale ? `${error} Konteks produksi di layar sudah usang.` : error,
    stale,
  };
}

function unitRefOf(unit: NgUnitInfo): string {
  return unit.labelPayload ?? unit.serial ?? unit.id;
}

function UnitQueue({ title, units, tone, empty, actionLabel, onAction }: QueueProps) {
  return (
    <Panel title={title} actions={<StatusBadge tone={tone}>{formatNumber(units.length)}</StatusBadge>}>
      {units.length === 0 ? (
        <EmptyState>{empty}</EmptyState>
      ) : (
        <div className="list">
          {units.map((unit) => (
            <div key={unit.id} className="list-row">
              <div>
                <b className="mono">{unitRefOf(unit)}</b>
                <p>
                  {unit.stageCode || '—'} • {formatWibDateTime(unit.lastEventAtUtc)}
                </p>
              </div>
              <div className="list-tail">
                <span className={cn('badge', tone === 'ok' ? 'ok' : tone === 'ng' ? 'ng' : 'rw')}>
                  {unit.attempts}/{unit.maxAttempts}
                </span>
                {actionLabel && onAction ? (
                  <div style={{ marginTop: 6 }}>
                    <button type="button" className="link" onClick={() => onAction(unit)}>
                      {actionLabel}
                    </button>
                  </div>
                ) : null}
              </div>
            </div>
          ))}
        </div>
      )}
    </Panel>
  );
}

/**
 * Layar Repair Unit & Pairing ID Internal + Serial Number PLN.
 */
export function NgReworkWorkspace({
  view,
  pageTitle,
  initialRef = '',
  initialSummary,
  initialStations,
  contextVersion,
  production,
  reworkActions,
}: NgReworkWorkspaceProps) {
  const [summary, setSummary] = useState<NgWorkspaceSummary>(initialSummary);
  const [alert, setAlert] = useState<AlertState | null>(null);
  const [busy, setBusy] = useState(false);

  const stations = initialStations.filter((item) => item.code.toUpperCase() !== 'ST-09');
  const [stationCode, setStationCode] = useState(stations[0]?.code ?? '');
  const [defectId, setDefectId] = useState(stations[0]?.defects[0]?.id ?? '');
  const [ngLabel, setNgLabel] = useState('');
  const [ngNote, setNgNote] = useState('');

  const [repairRef, setRepairRef] = useState(initialRef.trim().toUpperCase());
  const [repairAction, setRepairAction] = useState(reworkActions[0] ?? 'Perbaikan selesai');
  const [repairNote, setRepairNote] = useState('');

  const [okLabel, setOkLabel] = useState('');
  const [okSerial, setOkSerial] = useState('');
  const [pairPreview, setPairPreview] = useState('');

  const ngInputRef = useRef<HTMLInputElement | null>(null);
  const repairInputRef = useRef<HTMLInputElement | null>(null);
  const okLabelRef = useRef<HTMLInputElement | null>(null);
  const okSerialRef = useRef<HTMLInputElement | null>(null);

  const ngKey = useIdempotencyKey('NG');
  const repairKey = useIdempotencyKey('RPR');
  const okKey = useIdempotencyKey('PAIR');

  const station = stations.find((item) => item.code === stationCode) ?? stations[0];
  const stationDefects = station?.defects ?? [];
  const defect = stationDefects.find((item) => item.id === defectId) ?? stationDefects[0];

  useEffect(() => {
    if (view === 'repair' && initialRef.trim()) {
      setRepairRef(initialRef.trim().toUpperCase());
    }
  }, [view, initialRef]);

  useEffect(() => {
    setAlert(null);
    if (view === 'ng') ngInputRef.current?.focus();
    if (view === 'repair') repairInputRef.current?.focus();
    if (view === 'pairing') okLabelRef.current?.focus();
  }, [view]);

  const refreshSummary = useCallback(async (): Promise<void> => {
    try {
      const response = await fetch('/api/v1/ng/summary', { cache: 'no-store' });
      if (response.ok) setSummary((await response.json()) as NgWorkspaceSummary);
    } catch {
      // Server sedang mati: ringkasan terakhir tetap ditampilkan.
    }
  }, []);

  const fail = useCallback((error: string, code?: string): void => {
    setAlert(staleAlertOf(error, code));
    beep('error');
  }, []);

  const submitNg = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const label = ngLabel.trim();
    if (!label || !station || !defect || busy) return;

    const key = ngKey.take([label, station.code, defect.id, ngNote.trim()].join('|'));
    setBusy(true);
    const outcome = await postJson<RecordNgResult>(
      '/api/v1/ng/records/ng',
      {
        label,
        stationCode: station.code,
        defectId: defect.id,
        note: ngNote.trim(),
        idempotencyKey: key,
      },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    ngKey.reset();
    setNgLabel('');
    setNgNote('');
    const hold = outcome.data.unit.status === 'QC_HOLD';
    setAlert({
      tone: hold ? 'rework' : 'ok',
      text: outcome.data.message,
      chip: outcome.data.unit.labelPayload ?? outcome.data.labelPayload,
    });
    beep(hold ? 'rework' : 'ok');
    await refreshSummary();
    ngInputRef.current?.focus();
  };

  const submitRepair = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const unitRef = repairRef.trim();
    if (!unitRef) return;
    const action = repairAction.trim().slice(0, 60) || 'REPAIR';

    const key = repairKey.take([unitRef, action, repairNote.trim()].join('|'));
    setBusy(true);
    const outcome = await postJson<RecordReworkResult>(
      '/api/v1/ng/records/repair',
      { unitRef, action, note: repairNote.trim(), idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    repairKey.reset();
    setRepairRef('');
    setRepairNote('');
    setAlert({ tone: 'ok', text: outcome.data.message });
    beep('ok');
    await refreshSummary();
    repairInputRef.current?.focus();
  };

  const submitPairing = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const label = okLabel.trim();
    const serial = okSerial.trim();
    if (!label || !serial || busy) return;

    const key = okKey.take(['PAIR', label, serial].join('|'));
    setBusy(true);
    const outcome = await postJson<OkScanResult>(
      '/api/v1/ng/records/ok',
      { mode: 'REWORK', serial, label, note: '', idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    okKey.reset();
    setOkLabel('');
    setOkSerial('');
    setPairPreview('');
    setAlert({
      tone: 'ok',
      text: outcome.data.message,
      chip: outcome.data.okScan.serial,
    });
    beep('ok');
    await refreshSummary();
    okLabelRef.current?.focus();
  };

  const fillRepairForm = (unit: NgUnitInfo): void => {
    setRepairRef(unitRefOf(unit));
    setRepairNote('');
    setAlert(null);
    window.setTimeout(() => repairInputRef.current?.focus(), 0);
  };

  const fillPairingForm = (unit: NgUnitInfo): void => {
    const label = unit.labelPayload ?? '';
    setOkLabel(label);
    setPairPreview(label);
    setAlert(null);
    window.setTimeout(() => okSerialRef.current?.focus(), 0);
  };

  const meta = VIEW_META[view];
  const readyList = summary.readyPairing ?? [];
  const headerBadge =
    view === 'pairing' ? (
      <StatusBadge tone="ok">{formatNumber(summary.counts.okFinalToday)} lulus final hari ini</StatusBadge>
    ) : view === 'ng' ? (
      <StatusBadge tone="ng">{formatNumber(summary.counts.ngEventsToday)} kejadian NG hari ini</StatusBadge>
    ) : (
      <StatusBadge tone="rework">{formatNumber(summary.counts.quarantine)} menunggu repair</StatusBadge>
    );

  return (
    <div className="stack">
      <PageHeader
        eyebrow={meta.eyebrow}
        title={pageTitle}
        description={meta.description}
        actions={headerBadge}
      />

      {production ? (
        <section className="context-strip" aria-label="Konteks produksi">
          <div className="context-item">
            <small>WO aktif</small>
            <b className="mono">{production.activeWorkOrderNumber ?? '—'}</b>
          </div>
          <div className="context-item">
            <small>Klien / Tujuan</small>
            <b>{production.workOrderClient ?? '—'}</b>
          </div>
          <div className="context-item">
            <small>Line / Mesin</small>
            <b>
              {production.lineCode} — {production.lineName}
            </b>
          </div>
          <div className="context-item">
            <small>Shift</small>
            <b>{production.shiftCode}</b>
          </div>
          <div className="context-item">
            <small>Model / SKU</small>
            <b>{production.skuCode}</b>
          </div>
          {production.poleName ? (
            <div className="context-item">
              <small>Series / Pole</small>
              <b>{production.poleName} ({production.innerCapacity ?? 12}/inner)</b>
            </div>
          ) : null}
          <div className="context-item">
            <small>Leader Sesi</small>
            <b>{production.operatorName}</b>
          </div>
        </section>
      ) : (
        <div className="scan-alert error" role="status">
          Belum ada sesi produksi aktif pada Line ini. Leader Produksi harus memulai sesi di Control Room.
        </div>
      )}

      {view === 'ng' ? (
        <div className="kpis">
          <KpiCard
            label="Kejadian NG Hari Ini"
            value={formatNumber(summary.counts.ngEventsToday)}
            meta="Pencatatan di Pos Scan NG (WIB)"
            tone="ng"
            highlight
          />
          <KpiCard
            label="Unit NG Aktif"
            value={formatNumber(summary.counts.quarantine)}
            meta="Menunggu proses di Pos Repair"
            tone="ng"
          />
          <KpiCard
            label="Tahan QC"
            value={formatNumber(summary.qcHold.length)}
            meta={`Mencapai batas ${summary.maxAttempts}x repair`}
            tone="rework"
          />
        </div>
      ) : null}

      {view === 'repair' ? (
        <div className="kpis">
          <KpiCard
            label="Menunggu Repair"
            value={formatNumber(summary.counts.quarantine)}
            meta="Unit NG dari Pos Scan NG"
            tone="ng"
            highlight
          />
          <KpiCard
            label="Selesai Repair Hari Ini"
            value={formatNumber(summary.counts.reworkToday)}
            meta="Total perbaikan hari ini (WIB)"
            tone="rework"
          />
          <KpiCard
            label="Menunggu Uji Ulang Station"
            value={formatNumber(summary.counts.retest)}
            meta="Kembali ke station tempat NG terakhir"
            tone="ok"
          />
        </div>
      ) : null}

      {view === 'pairing' ? (
        <div className="kpis">
          <KpiCard
            label="Siap Final Inspection"
            value={formatNumber(summary.counts.readyPairing ?? readyList.length)}
            meta="Lulus ST-08 Laser QR"
            tone="ok"
            highlight
          />
          <KpiCard
            label="Lulus Final Hari Ini"
            value={formatNumber(summary.counts.okFinalToday)}
            meta="Siap masuk Packing Inner (WIB)"
            tone="ok"
          />
          <KpiCard
            label="Progress WO Aktif"
            value={`${formatNumber(summary.activeWoOkCount ?? 0)} / ${formatNumber(summary.activeWoTargetQty ?? 0)}`}
            meta={production?.activeWorkOrderNumber ?? 'Belum ada WO aktif'}
          />
        </div>
      ) : null}

      {alert ? (
        <div className={cn('scan-alert', alert.tone)} role="status">
          <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'center' }}>
            <span>{alert.text}</span>
            {alert.chip ? <b className="mono">{alert.chip}</b> : null}
            {alert.stale ? (
              <button type="button" className="link" onClick={() => window.location.reload()}>
                Muat ulang
              </button>
            ) : null}
          </div>
        </div>
      ) : null}

      <section className="split-grid">
        <div className="stack">
          {view === 'ng' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              {stations.length === 0 || !station ? (
                <Notice tone="rework">
                  Belum ada pos QC aktif untuk keluarga SKU sesi ini. Atur master stage & defect di Super Admin.
                </Notice>
              ) : (
                <form className="scan-form" onSubmit={submitNg}>
                  <ScanCodePreview value={ngLabel} />
                  <label className="grow">
                    ID Internal Unit (INT:)
                    <input
                      {...scanInputProps}
                      ref={ngInputRef}
                      className="scan-input mono"
                      value={ngLabel}
                      onChange={(event) => setNgLabel(event.target.value.toUpperCase())}
                      placeholder="SCAN QR INT:261224:B01:0001"
                      autoComplete="off"
                      autoFocus
                      disabled={busy || !production}
                    />
                  </label>
                  <label style={{ flex: '1 1 190px' }}>
                    Asal Station
                    <select value={station.code} onChange={(event) => setStationCode(event.target.value)}>
                      {stations.map((item) => (
                        <option key={item.id} value={item.code}>
                          {item.code} — {item.name}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label style={{ flex: '1 1 210px' }}>
                    Defect
                    <select value={defect?.id ?? ''} onChange={(event) => setDefectId(event.target.value)}>
                      {stationDefects.map((item) => (
                        <option key={item.id} value={item.id}>
                          {item.groupCode} • {item.name}
                        </option>
                      ))}
                    </select>
                  </label>
                  <label style={{ flex: '1 1 190px' }}>
                    Catatan (opsional)
                    <input
                      value={ngNote}
                      maxLength={300}
                      onChange={(event) => setNgNote(event.target.value)}
                      placeholder="≤300 karakter"
                      autoComplete="off"
                      disabled={busy || !production}
                    />
                  </label>
                  <button type="submit" className="btn-primary" disabled={busy || !production || !ngLabel.trim()}>
                    <Icon name="warning" size={14} /> Catat NG
                  </button>
                </form>
              )}
              <div className="stat-inline" style={{ marginTop: 14 }}>
                <span>
                  Batas percobaan <b>{summary.maxAttempts}x</b>
                </span>
                <span>
                  Kejadian NG hari ini <b className="mono">{formatNumber(summary.counts.ngEventsToday)}</b>
                </span>
                <span>
                  Repair hari ini <b className="mono">{formatNumber(summary.counts.reworkToday)}</b>
                </span>
              </div>
            </Panel>
          ) : null}

          {view === 'repair' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              <form className="scan-form" onSubmit={submitRepair}>
                <ScanCodePreview value={repairRef} />
                <label className="grow">
                  ID Internal Unit (INT:)
                  <input
                    {...scanInputProps}
                    ref={repairInputRef}
                    className="scan-input mono"
                    value={repairRef}
                    onChange={(event) => setRepairRef(event.target.value.toUpperCase())}
                    placeholder="SCAN QR INT:000001"
                    autoComplete="off"
                    disabled={busy || !production}
                  />
                </label>
                <label style={{ flex: '1 1 260px' }}>
                  Tindakan Repair
                  <select value={repairAction} onChange={(event) => setRepairAction(event.target.value)}>
                    {(reworkActions.length > 0 ? reworkActions : ['Perbaikan selesai']).map((item) => (
                      <option key={item} value={item}>
                        {item}
                      </option>
                    ))}
                  </select>
                </label>
                <label style={{ flex: '1 1 190px' }}>
                  Catatan (opsional)
                  <input
                    value={repairNote}
                    maxLength={300}
                    onChange={(event) => setRepairNote(event.target.value)}
                    placeholder="≤300 karakter"
                    autoComplete="off"
                    disabled={busy || !production}
                  />
                </label>
                <button type="submit" className="btn-primary" disabled={busy || !production || !repairRef.trim()}>
                  <Icon name="refresh" size={14} /> Catat Repair Selesai
                </button>
              </form>
              <p className="helper" style={{ marginTop: 12 }}>
                Unit harus di-repair di hari yang sama dan dapat masuk ke WO yang sama setelah lulus uji ulang mulai
                dari station tempat NG terakhir.
              </p>
            </Panel>
          ) : null}

          {view === 'pairing' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              {!production?.activeWorkOrderNumber ? (
                <Notice tone="rework">
                  WO aktif belum dipilih pada sesi produksi. Pairing ID & SN ditolak sampai WO tujuan tersedia.
                </Notice>
              ) : null}
              {summary.nextExpectedOkSerial ? (
                <Notice tone="ok">
                  Serial Number PLN berikutnya: <b className="mono">{summary.nextExpectedOkSerial}</b>{' '}
                  ({formatNumber(summary.activeWoOkCount ?? 0)}/{formatNumber(summary.activeWoTargetQty ?? 0)})
                </Notice>
              ) : null}

              <form className="scan-form" onSubmit={submitPairing}>
                <ScanCodePreview value={pairPreview} />
                <label className="grow">
                  1. ID Internal (INT:)
                  <input
                    {...scanInputProps}
                    ref={okLabelRef}
                    className="scan-input mono"
                    value={okLabel}
                    onChange={(event) => {
                      const value = event.target.value.toUpperCase();
                      setOkLabel(value);
                      setPairPreview(value);
                    }}
                    onKeyDown={(event) => {
                      if (event.key === 'Enter' || event.key === 'Tab') {
                        if (event.shiftKey || !event.currentTarget.value.trim()) return;
                        event.preventDefault();
                        okSerialRef.current?.focus();
                      }
                    }}
                    placeholder="SCAN QR INT:000001"
                    autoComplete="off"
                    disabled={busy || !production}
                  />
                </label>
                <label className="grow">
                  2. Serial Number PLN
                  <input
                    {...scanInputProps}
                    ref={okSerialRef}
                    className="scan-input mono"
                    value={okSerial}
                    onChange={(event) => {
                      const value = event.target.value.toUpperCase();
                      setOkSerial(value);
                      setPairPreview(value);
                    }}
                    placeholder="SCAN SERIAL NUMBER PLN"
                    autoComplete="off"
                    disabled={busy || !production}
                  />
                </label>
                <button
                  type="submit"
                  className="btn-primary"
                  disabled={busy || !production || !okLabel.trim() || !okSerial.trim()}
                >
                  <Icon name="check" size={14} /> Simpan Final OK &amp; Pairing
                </button>
              </form>
              <p className="helper" style={{ marginTop: 12 }}>
                Pindai QR ID Internal terlebih dahulu lalu pindai Serial Number PLN yang baru dicetak. Unit yang
                diperbaiki lewat Repair dapat masuk ke WO yang sama.
              </p>
            </Panel>
          ) : null}
        </div>

        <div className="stack">
          {view === 'ng' ? (
            <>
              <UnitQueue
                title="Daftar Unit NG Terdaftar"
                units={summary.quarantine}
                tone="ng"
                empty="Belum ada unit NG terdaftar."
              />
              <UnitQueue
                title="Tahan QC"
                units={summary.qcHold}
                tone="ng"
                empty="Tidak ada unit tertahan QC."
              />
            </>
          ) : null}

          {view === 'repair' ? (
            <>
              <UnitQueue
                title="Antrean Menunggu Repair"
                units={summary.quarantine}
                tone="ng"
                empty="Tidak ada unit menunggu repair."
                actionLabel="Pilih"
                onAction={fillRepairForm}
              />
              <UnitQueue
                title="Selesai Repair — Menunggu Uji Ulang Station"
                units={summary.retest}
                tone="rework"
                empty="Tidak ada unit menunggu uji ulang station."
              />
            </>
          ) : null}

          {view === 'pairing' ? (
            <UnitQueue
              title="Antrean Siap Final Inspection"
              units={readyList}
              tone="ok"
              empty="Belum ada unit yang lulus ST-08 dan menunggu Final Station Inspection."
              actionLabel="Pilih"
              onAction={fillPairingForm}
            />
          ) : null}
        </div>
      </section>
    </div>
  );
}
