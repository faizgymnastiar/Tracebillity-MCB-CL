'use client';

import { useRouter } from 'next/navigation';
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

export type NgWorkspaceView = 'ng' | 'rework' | 'ok';
type OkMode = 'SERIAL' | 'REWORK';

interface NgReworkWorkspaceProps {
  view: NgWorkspaceView;
  pageTitle: string;
  initialRef?: string;
  initialSummary: NgWorkspaceSummary;
  initialStations: NgStationInfo[];
  /** Versi konteks sesi produksi; backend menolak transaksi bila sudah basi. */
  contextVersion: number | null;
  production: ProductionContext | null;
  /** Daftar tindakan rework dari konfigurasi (mis. "RW-01: Kalibrasi Ulang"). */
  reworkActions: string[];
}

interface AlertState {
  tone: 'ok' | 'error' | 'rework';
  text: string;
  /** Konteks produksi basi: tampilkan tombol muat ulang. */
  stale?: boolean;
  /** Label internal yang harus ditempel/dilepas — hanya setelah transaksi dinyatakan sah. */
  chip?: string;
  removeLabel?: boolean;
}

interface PairDraft {
  label: string;
  serial: string;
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
    eyebrow: 'Traceability • Karantina NG',
    description: 'Catat unit NG ke karantina menggunakan label QR internal pada satu station dan satu defect.',
    panelTitle: 'Scan NG',
    hint: 'QR internal NG wajib; satu pos + satu defect per kejadian.',
  },
  rework: {
    eyebrow: 'Traceability • Rework',
    description: 'Catat penyelesaian perbaikan unit sebelum dikembalikan ke jalur uji ulang.',
    panelTitle: 'Rework Selesai',
    hint: 'Setiap rework menambah satu percobaan.',
  },
  ok: {
    eyebrow: 'Traceability • Gerbang Akhir',
    description: 'Kunci hasil scan OK akhir dengan serial saja atau pasangan label internal + serial.',
    panelTitle: 'OK Akhir',
    hint: 'Mode serial saja atau pasangan label + serial.',
  },
};

type PostOutcome<T> = { ok: true; data: T } | { ok: false; error: string; code?: string };

function newKey(prefix: string): string {
  const random =
    globalThis.crypto?.randomUUID?.() ?? `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  return `${prefix}-${random}`.toUpperCase().slice(0, 120);
}

/**
 * Satu percobaan simpan = satu kunci. Retry dengan isi yang sama memakai kunci lama
 * (backend mengembalikan hasil lama), sedangkan scan berikutnya mendapat kunci baru.
 */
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
                  {unit.stageCode} • {formatWibDateTime(unit.lastEventAtUtc)}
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
 * Layar Scan NG, Rework Selesai, dan OK Akhir (Fase 3) sebagai tampilan mandiri per menu sidebar.
 * Layar hanya memanggil /api/v1/ng/**; klasifikasi QR, aturan percobaan, dan transisi status
 * tetap diputuskan oleh backend.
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
  const router = useRouter();
  const [summary, setSummary] = useState<NgWorkspaceSummary>(initialSummary);
  const [alert, setAlert] = useState<AlertState | null>(null);
  const [busy, setBusy] = useState(false);

  const stations = initialStations;
  const [stationCode, setStationCode] = useState(stations[0]?.code ?? '');
  const [defectId, setDefectId] = useState(stations[0]?.defects[0]?.id ?? '');
  const [ngLabel, setNgLabel] = useState('');
  const [ngNote, setNgNote] = useState('');

  const [reworkRef, setReworkRef] = useState(initialRef.trim().toUpperCase());
  const [reworkAction, setReworkAction] = useState(reworkActions[0] ?? 'Perbaikan selesai');
  const [reworkNote, setReworkNote] = useState('');

  const [okMode, setOkMode] = useState<OkMode>('SERIAL');
  const [okSerial, setOkSerial] = useState('');
  const [okLabel, setOkLabel] = useState('');
  const [pair, setPair] = useState<PairDraft | null>(null);
  const [pairPreview, setPairPreview] = useState('');

  const ngInputRef = useRef<HTMLInputElement | null>(null);
  const reworkInputRef = useRef<HTMLInputElement | null>(null);
  const okSerialRef = useRef<HTMLInputElement | null>(null);
  const okLabelRef = useRef<HTMLInputElement | null>(null);

  const ngKey = useIdempotencyKey('NG');
  const reworkKey = useIdempotencyKey('RWK');
  const okKey = useIdempotencyKey('OK');

  useEffect(() => {
    if (view === 'rework' && initialRef.trim()) {
      setReworkRef(initialRef.trim().toUpperCase());
    }
  }, [view, initialRef]);

  useEffect(() => {
    setAlert(null);
    setPair(null);
    if (view === 'ng') ngInputRef.current?.focus();
    if (view === 'rework') reworkInputRef.current?.focus();
    if (view === 'ok') (okMode === 'REWORK' ? okLabelRef : okSerialRef).current?.focus();
  }, [view, okMode]);

  const station = stations.find((item) => item.code === stationCode) ?? stations[0];
  const stationDefects = station?.defects ?? [];
  const defect = stationDefects.find((item) => item.id === defectId) ?? stationDefects[0];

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
    if (!label || !station || !defect) return;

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

  const submitRework = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const unitRef = reworkRef.trim();
    if (!unitRef) return;
    const action = reworkAction.trim().slice(0, 60) || 'REWORK';

    const key = reworkKey.take([unitRef, action, reworkNote.trim()].join('|'));
    setBusy(true);
    const outcome = await postJson<RecordReworkResult>(
      '/api/v1/ng/records/rework',
      { unitRef, action, note: reworkNote.trim(), idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    reworkKey.reset();
    setReworkRef('');
    setReworkNote('');
    setAlert({ tone: 'ok', text: outcome.data.message });
    beep('ok');
    await refreshSummary();
    reworkInputRef.current?.focus();
  };

  const submitOkSerial = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const serial = okSerial.trim();
    if (!serial) return;

    const key = okKey.take(['SERIAL', serial].join('|'));
    setBusy(true);
    const outcome = await postJson<OkScanResult>(
      '/api/v1/ng/records/ok',
      { mode: 'SERIAL', serial, label: '', note: '', idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    okKey.reset();
    setOkSerial('');
    setAlert({ tone: 'ok', text: outcome.data.message });
    beep('ok');
    await refreshSummary();
    okSerialRef.current?.focus();
  };

  const stagePair = (event: FormEvent<HTMLFormElement>): void => {
    event.preventDefault();
    const label = okLabel.trim();
    const serial = okSerial.trim();
    if (!label || !serial) return;
    setAlert(null);
    setPair({ label, serial });
  };

  const savePair = async (): Promise<void> => {
    if (!pair) return;

    const key = okKey.take(['REWORK', pair.label, pair.serial].join('|'));
    setBusy(true);
    const outcome = await postJson<OkScanResult>(
      '/api/v1/ng/records/ok',
      { mode: 'REWORK', serial: pair.serial, label: pair.label, note: '', idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    okKey.reset();
    const label = outcome.data.unit.labelPayload ?? pair.label;
    setPair(null);
    setOkLabel('');
    setOkSerial('');
    setAlert({
      tone: 'ok',
      text: outcome.data.message,
      chip: label,
      removeLabel: outcome.data.removeLabel,
    });
    beep('ok');
    await refreshSummary();
    okLabelRef.current?.focus();
  };

  const navigateToRework = (unit: NgUnitInfo): void => {
    const ref = unitRefOf(unit);
    router.push(`/modules/traceability/rework?ref=${encodeURIComponent(ref)}`);
  };

  const fillReworkForm = (unit: NgUnitInfo): void => {
    setReworkRef(unitRefOf(unit));
    setReworkNote('');
    setAlert(null);
    window.setTimeout(() => reworkInputRef.current?.focus(), 0);
  };

  const startPairFor = (unit: NgUnitInfo): void => {
    const label = unit.labelPayload ?? '';
    setOkMode('REWORK');
    setOkLabel(label);
    setOkSerial(unit.serial ?? '');
    setPairPreview(label);
    setPair(null);
    setAlert(null);
  };

  const meta = VIEW_META[view];
  const headerBadge =
    view === 'ok' ? (
      <StatusBadge tone="ok">{formatNumber(summary.counts.okFinalToday)} OK akhir hari ini</StatusBadge>
    ) : view === 'rework' ? (
      <StatusBadge tone="rework">{formatNumber(summary.counts.retest)} menunggu uji ulang</StatusBadge>
    ) : (
      <StatusBadge tone="ng">{formatNumber(summary.counts.quarantine)} unit di karantina</StatusBadge>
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
            <small>Operator</small>
            <b>{production.operatorName}</b>
          </div>
        </section>
      ) : (
        <div className="scan-alert error" role="status">
          Belum ada sesi produksi aktif. Mulai sesi produksi di beranda sebelum menyimpan transaksi.
        </div>
      )}

      <div className="kpis">
        <KpiCard
          label="Karantina NG"
          value={formatNumber(summary.counts.quarantine)}
          meta="Menunggu rework selesai"
          tone="ng"
          highlight={view === 'ng'}
        />
        <KpiCard
          label="Uji ulang"
          value={formatNumber(summary.counts.retest)}
          meta="Selesai rework, belum OK akhir"
          tone="rework"
          highlight={view === 'rework'}
        />
        <KpiCard
          label="Tahan QC"
          value={formatNumber(summary.counts.qcHold)}
          meta={`Batas ${summary.maxAttempts} percobaan terlampaui`}
          tone="ng"
        />
        <KpiCard
          label="OK akhir hari ini"
          value={formatNumber(summary.counts.okFinalToday)}
          meta="Lulus gerbang akhir (WIB)"
          tone="ok"
          highlight={view === 'ok'}
        />
      </div>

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

      {alert?.removeLabel && alert.chip ? (
        <Notice tone="rework">
          Transaksi OK akhir sudah tersimpan. Lepaskan stiker <b className="mono">{alert.chip}</b> dari unit sekarang;
          stiker yang sudah dilepas tidak boleh dipakai ulang.
        </Notice>
      ) : null}

      <section className="split-grid">
        <div className="stack">
          {view === 'ng' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              {stations.length === 0 || !station ? (
                <Notice tone="rework">
                  Belum ada pos QC aktif untuk keluarga SKU sesi ini. Atur master stage & defect di Super Admin
                  sebelum mencatat NG.
                </Notice>
              ) : (
                <form className="scan-form" onSubmit={submitNg}>
                  <ScanCodePreview value={ngLabel} />
                  <label className="grow">
                    Label internal NG
                    <input
                      {...scanInputProps}
                      ref={ngInputRef}
                      className="scan-input mono"
                      value={ngLabel}
                      onChange={(event) => setNgLabel(event.target.value.toUpperCase())}
                      placeholder="SCAN QR NG:000123"
                      autoComplete="off"
                      autoFocus
                    />
                  </label>
                  <label style={{ flex: '1 1 190px' }}>
                    Station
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
                    />
                  </label>
                  <button type="submit" className="btn-primary" disabled={busy || !ngLabel.trim()}>
                    <Icon name="warning" size={14} /> Karantina NG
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
                  Rework hari ini <b className="mono">{formatNumber(summary.counts.reworkToday)}</b>
                </span>
              </div>
            </Panel>
          ) : null}

          {view === 'rework' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              <form className="scan-form" onSubmit={submitRework}>
                <ScanCodePreview value={reworkRef} />
                <label className="grow">
                  Label NG atau serial unit
                  <input
                    {...scanInputProps}
                    ref={reworkInputRef}
                    className="scan-input mono"
                    value={reworkRef}
                    onChange={(event) => setReworkRef(event.target.value.toUpperCase())}
                    placeholder="SCAN NG:000123 ATAU SERIAL"
                    autoComplete="off"
                  />
                </label>
                <label style={{ flex: '1 1 260px' }}>
                  Tindakan perbaikan
                  <select value={reworkAction} onChange={(event) => setReworkAction(event.target.value)}>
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
                    value={reworkNote}
                    maxLength={300}
                    onChange={(event) => setReworkNote(event.target.value)}
                    placeholder="≤300 karakter"
                    autoComplete="off"
                  />
                </label>
                <button type="submit" className="btn-primary" disabled={busy || !reworkRef.trim()}>
                  <Icon name="refresh" size={14} /> Catat rework
                </button>
              </form>
              <p className="helper" style={{ marginTop: 12 }}>
                Percobaan dihitung saat rework dicatat. Setelah batas tercapai, NG berikutnya langsung menahan unit di
                Tahan QC dan tidak boleh masuk packing.
              </p>
            </Panel>
          ) : null}

          {view === 'ok' ? (
            <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
              {!production?.activeWorkOrderNumber ? (
                <Notice tone="rework">
                  WO aktif belum dipilih pada sesi produksi. OK akhir ditolak sampai WO tujuan tersedia.
                </Notice>
              ) : null}
              {summary.nextExpectedOkSerial ? (
                <Notice tone="ok">
                  Serial OK berikutnya: <b className="mono">{summary.nextExpectedOkSerial}</b>{' '}
                  ({formatNumber(summary.activeWoOkCount ?? 0)}/{formatNumber(summary.activeWoTargetQty ?? 0)})
                </Notice>
              ) : null}

              <div className="seg-tabs" role="tablist" aria-label="Mode OK akhir" style={{ marginBottom: 14 }}>
                <button
                  type="button"
                  role="tab"
                  aria-selected={okMode === 'SERIAL'}
                  className={cn('seg-tab', okMode === 'SERIAL' && 'active')}
                  onClick={() => {
                    setOkMode('SERIAL');
                    setPair(null);
                  }}
                >
                  Serial saja
                </button>
                <button
                  type="button"
                  role="tab"
                  aria-selected={okMode === 'REWORK'}
                  className={cn('seg-tab', okMode === 'REWORK' && 'active', okMode === 'REWORK' && 'tone-rw')}
                  onClick={() => {
                    setOkMode('REWORK');
                    setPair(null);
                    setPairPreview('');
                  }}
                >
                  Pasangan label + serial
                </button>
              </div>

              {okMode === 'SERIAL' ? (
                <form className="scan-form" onSubmit={submitOkSerial}>
                  <ScanCodePreview value={okSerial} />
                  <label className="grow">
                    Serial Number
                    <input
                      {...scanInputProps}
                      ref={okSerialRef}
                      className="scan-input mono"
                      value={okSerial}
                      onChange={(event) => setOkSerial(event.target.value.toUpperCase())}
                      placeholder="SCAN SERIAL NUMBER"
                      autoComplete="off"
                    />
                  </label>
                  <button type="submit" className="btn-primary" disabled={busy || !okSerial.trim()}>
                    <Icon name="check" size={14} /> Simpan OK
                  </button>
                </form>
              ) : (
                <>
                  <form className="scan-form" onSubmit={stagePair}>
                    <ScanCodePreview value={pairPreview} />
                    <label className="grow">
                      Label internal NG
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
                        placeholder="SCAN NG:000123"
                        autoComplete="off"
                      />
                    </label>
                    <label className="grow">
                      Serial hasil rework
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
                        placeholder="SCAN SERIAL NUMBER"
                        autoComplete="off"
                      />
                    </label>
                    <button type="submit" className="btn-primary" disabled={!okLabel.trim() || !okSerial.trim()}>
                      <Icon name="scan" size={14} /> Pasangkan
                    </button>
                  </form>

                  {pair ? (
                    <div style={{ marginTop: 14 }}>
                      <Notice tone="rework">
                        Periksa pasangan sebelum simpan — label <b className="mono">{pair.label}</b> menjadi serial{' '}
                        <b className="mono">{pair.serial}</b> pada WO{' '}
                        <b className="mono">{production?.activeWorkOrderNumber ?? '—'}</b>.
                      </Notice>
                      <div className="form-actions">
                        <button type="button" className="btn-primary" onClick={() => void savePair()} disabled={busy}>
                          <Icon name="check" size={14} /> Simpan OK akhir
                        </button>
                        <button type="button" onClick={() => setPair(null)} disabled={busy}>
                          <Icon name="close" size={14} /> Batal
                        </button>
                      </div>
                    </div>
                  ) : (
                    <p className="helper" style={{ marginTop: 12 }}>
                      Pasangan ditampilkan dulu untuk diperiksa. Instruksi melepas stiker hanya muncul setelah backend
                      mengonfirmasi transaksi berhasil.
                    </p>
                  )}
                </>
              )}
            </Panel>
          ) : null}
        </div>

        <div className="stack">
          {view === 'ng' ? (
            <>
              <UnitQueue
                title="Antrean karantina"
                units={summary.quarantine}
                tone="ng"
                empty="Tidak ada unit di karantina."
                actionLabel="Catat rework"
                onAction={navigateToRework}
              />
              <Panel title="Aturan label NG">
                <p className="helper" style={{ marginTop: 0 }}>
                  Hanya QR internal hasil cetak Fase 2 yang diterima pada Scan NG. Label terikat permanen ke unit dan
                  tidak berubah saat cetak ulang; serial baru dipasangkan pada OK akhir.
                </p>
              </Panel>
            </>
          ) : null}

          {view === 'rework' ? (
            <>
              <UnitQueue
                title="Antrean karantina"
                units={summary.quarantine}
                tone="ng"
                empty="Tidak ada unit menunggu rework."
                actionLabel="Isi form"
                onAction={fillReworkForm}
              />
              <UnitQueue
                title="Menunggu uji ulang"
                units={summary.retest}
                tone="rework"
                empty="Tidak ada unit di uji ulang."
              />
            </>
          ) : null}

          {view === 'ok' ? (
            <>
              <UnitQueue
                title="Siap OK akhir"
                units={summary.retest}
                tone="rework"
                empty="Tidak ada unit selesai rework."
                actionLabel="Pasangkan"
                onAction={startPairFor}
              />
              <UnitQueue
                title="Tahan QC"
                units={summary.qcHold}
                tone="ng"
                empty="Tidak ada unit tertahan QC."
              />
            </>
          ) : null}
        </div>
      </section>
    </div>
  );
}
