'use client';

import Link from 'next/link';
import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import type {
  NgStationInfo,
  NgUnitInfo,
  NgWorkspaceSummary,
  ProductionContext,
  RecordStationOkResult,
} from '@/types';
import { beep } from '@/lib/beep';
import { cn } from '@/lib/cn';
import { formatWibDateTime } from '@/lib/datetime';
import { formatNumber } from '@/lib/formatters';
import { scanInputProps } from '@/lib/scanInput';
import { Icon } from '@/components/ui/Icon';
import { EmptyState, KpiCard, Notice, PageHeader, Panel, StatusBadge } from '@/components/ui/SharedUi';
import { ScanCodePreview } from './ScanCodePreview';

interface StationScanWorkspaceProps {
  stationCode: string;
  initialSummary: NgWorkspaceSummary;
  initialStations: NgStationInfo[];
  contextVersion: number | null;
  production: ProductionContext | null;
  permissions: string[];
}

interface AlertState {
  tone: 'ok' | 'error' | 'rework';
  text: string;
  stale?: boolean;
  chip?: string;
}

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

async function postJson<T>(
  path: string,
  body: Record<string, string>,
  contextVersion: number | null,
): Promise<{ ok: true; data: T } | { ok: false; error: string; code?: string }> {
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
      return { ok: false, error: 'Respons server tidak dapat dibaca.' };
    }
  }
  try {
    const payload = (await response.json()) as { error?: string; code?: string };
    return { ok: false, error: payload.error ?? 'Transaksi ditolak backend.', code: payload.code };
  } catch {
    return { ok: false, error: `Transaksi ditolak backend (HTTP ${response.status}).` };
  }
}

export function StationScanWorkspace({
  stationCode,
  initialSummary,
  initialStations,
  contextVersion,
  production,
  permissions,
}: StationScanWorkspaceProps) {
  const normalizedCode = stationCode.trim().toUpperCase();
  const [summary, setSummary] = useState<NgWorkspaceSummary>(initialSummary);
  const [label, setLabel] = useState('');
  const [note, setNote] = useState('');
  const [alert, setAlert] = useState<AlertState | null>(null);
  const [busy, setBusy] = useState(false);

  const inputRef = useRef<HTMLInputElement | null>(null);
  const okKey = useIdempotencyKey(`STOK-${normalizedCode}`);

  const stations = initialStations.filter((item) => item.code.toUpperCase() !== 'ST-09');
  const currentStation = stations.find((item) => item.code.toUpperCase() === normalizedCode) ?? stations[0];
  const isFirstStation = Boolean(currentStation && stations[0]?.code.toUpperCase() === normalizedCode);

  const allowedStations = stations.filter(
    (item) => permissions.includes('station.all') || permissions.includes(`station:${item.code.toUpperCase()}`),
  );

  useEffect(() => {
    inputRef.current?.focus();
  }, [normalizedCode]);

  const refreshSummary = useCallback(async (): Promise<void> => {
    try {
      const response = await fetch(`/api/v1/ng/summary?stationCode=${encodeURIComponent(normalizedCode)}`, {
        cache: 'no-store',
      });
      if (response.ok) setSummary((await response.json()) as NgWorkspaceSummary);
    } catch {
      // Abaikan kegagalan refresh sementara.
    }
  }, [normalizedCode]);

  const fail = (error: string, code?: string): void => {
    const stale = code === 'CONTEXT_STALE' || code === 'NO_PRODUCTION_SESSION';
    setAlert({
      tone: 'error',
      text: stale ? `${error} Konteks produksi di layar sudah usang.` : error,
      stale,
    });
    beep('error');
  };

  const submitStation = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    const scanned = label.trim();
    if (!scanned || busy) return;

    const key = okKey.take([normalizedCode, scanned, note.trim()].join('|'));
    setBusy(true);
    const outcome = await postJson<RecordStationOkResult>(
      '/api/v1/ng/records/station-ok',
      { label: scanned, stationCode: normalizedCode, note: note.trim(), idempotencyKey: key },
      contextVersion,
    );
    setBusy(false);

    if (!outcome.ok) {
      fail(outcome.error, outcome.code);
      return;
    }

    okKey.reset();
    setLabel('');
    setNote('');
    setAlert({
      tone: 'ok',
      text: outcome.data.message,
      chip: outcome.data.labelPayload,
    });
    beep('ok');
    await refreshSummary();
    inputRef.current?.focus();
  };

  const waiting = summary.stationWaiting ?? [];
  const recent = summary.recentStationScans ?? [];

  return (
    <div className="stack">
      <PageHeader
        eyebrow={`Traceability • Station ${normalizedCode}`}
        title={currentStation ? `${currentStation.code} — ${currentStation.name}` : `Station ${normalizedCode}`}
        description="Pindai ID Internal (INT:) untuk mencatat unit OK pada station ini."
        actions={
          <div className="panel-actions">
            <StatusBadge tone="ok">{formatNumber(summary.counts.stationOkToday ?? 0)} OK hari ini</StatusBadge>
            <StatusBadge tone="ng">{formatNumber(summary.counts.stationNgToday ?? 0)} NG hari ini</StatusBadge>
          </div>
        }
      />

      {(allowedStations.length + (permissions.includes('scan.unit') ? 1 : 0)) > 1 ? (
        <div className="seg-tabs" aria-label="Pindah station">
          {allowedStations.map((st) => (
            <Link
              key={st.id}
              href={`/modules/traceability/station/${encodeURIComponent(st.code.toUpperCase())}`}
              className={cn('seg-tab', st.code.toUpperCase() === normalizedCode && 'active')}
            >
              {st.code}
            </Link>
          ))}
          {permissions.includes('scan.unit') ? (
            <Link href="/modules/traceability/final-inspection" className="seg-tab">
              Final Inspection
            </Link>
          ) : null}
        </div>
      ) : null}

      {production ? (
        <section className="context-strip" aria-label="Konteks produksi Line">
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
              <b>{production.poleName}</b>
            </div>
          ) : null}
          <div className="context-item">
            <small>Leader Sesi</small>
            <b>{production.operatorName}</b>
          </div>
        </section>
      ) : (
        <div className="scan-alert error" role="status">
          Belum ada sesi produksi aktif pada Line ini. Leader Produksi harus memulai sesi di Control Room terlebih dahulu.
        </div>
      )}

      <div className="kpis">
        <KpiCard
          label="Menunggu Station Ini"
          value={formatNumber(summary.counts.stationWaiting ?? waiting.length)}
          meta={isFirstStation ? 'Termasuk uji ulang pasca-repair' : 'Antrean dari station sebelumnya'}
          highlight
        />
        <KpiCard
          label="OK Station Ini"
          value={formatNumber(summary.counts.stationOkToday ?? 0)}
          meta="Lulus hari ini (WIB)"
          tone="ok"
        />
        <KpiCard
          label="NG Station Ini"
          value={formatNumber(summary.counts.stationNgToday ?? 0)}
          meta="Masuk Repair hari ini"
          tone="ng"
        />
        <KpiCard
          label="Sedang di Repair"
          value={formatNumber(summary.counts.quarantine)}
          meta="Menunggu perbaikan"
          tone="rework"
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

      <section className="split-grid">
        <div className="stack">
          <Panel
            title={`Scan OK — ${normalizedCode}`}
            actions={
              <span className="helper">
                {isFirstStation
                  ? 'Unit NG fisik disisihkan ke keranjang NG tanpa memblokir nomor berikutnya.'
                  : 'Pindai ID Internal yang sudah lulus station sebelumnya.'}
              </span>
            }
          >
            <Notice tone="rework">
              Layar station ini khusus <b>Scan OK</b>. Unit yang ditemukan NG disisihkan ke Pos Scan NG terpisah.
            </Notice>

            {!currentStation ? (
              <Notice tone="rework">
                Station {normalizedCode} belum terdaftar/aktif di Master Produksi untuk keluarga produk ini.
              </Notice>
            ) : (
              <form className="scan-form" onSubmit={submitStation} style={{ marginTop: 12 }}>
                <ScanCodePreview value={label} />
                <label className="grow">
                  ID Internal (INT:)
                  <input
                    {...scanInputProps}
                    ref={inputRef}
                    className="scan-input mono"
                    value={label}
                    onChange={(event) => setLabel(event.target.value.toUpperCase())}
                    placeholder="SCAN QR INT:261224:B01:0001"
                    autoComplete="off"
                    autoFocus
                    disabled={busy || !production}
                  />
                </label>

                <label style={{ flex: '1 1 190px' }}>
                  Catatan (opsional)
                  <input
                    value={note}
                    maxLength={300}
                    onChange={(event) => setNote(event.target.value)}
                    placeholder="≤300 karakter"
                    autoComplete="off"
                    disabled={busy || !production}
                  />
                </label>

                <button
                  type="submit"
                  className="btn-primary"
                  disabled={busy || !production || !label.trim()}
                >
                  <Icon name="check" size={14} />
                  Simpan OK {normalizedCode}
                </button>
              </form>
            )}
          </Panel>

          <Panel
            title={`Aktivitas Terbaru ${normalizedCode}`}
            actions={<StatusBadge tone="neutral">{formatNumber(recent.length)}</StatusBadge>}
          >
            {recent.length === 0 ? (
              <EmptyState>Belum ada scan di station {normalizedCode} hari ini.</EmptyState>
            ) : (
              <div className="list">
                {recent.map((item) => (
                  <div key={item.id} className="list-row">
                    <div>
                      <b className="mono">{item.labelPayload}</b>
                      <p>
                        {item.result === 'NG' ? `NG • ${item.defectName}` : 'OK'} • {item.actorName} •{' '}
                        {formatWibDateTime(item.occurredAtUtc)}
                      </p>
                    </div>
                    <div className="list-tail">
                      <StatusBadge tone={item.result === 'OK' ? 'ok' : 'ng'}>{item.result}</StatusBadge>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </Panel>
        </div>

        <div className="stack">
          <Panel
            title={`Antrean Unit di ${normalizedCode}`}
            actions={<StatusBadge tone="rework">{formatNumber(waiting.length)}</StatusBadge>}
          >
            {waiting.length === 0 ? (
              <EmptyState>
                {isFirstStation
                  ? 'Tidak ada unit uji ulang pasca-repair yang menunggu di station awal.'
                  : `Belum ada unit yang menunggu di station ${normalizedCode}.`}
              </EmptyState>
            ) : (
              <div className="list">
                {waiting.map((unit: NgUnitInfo) => (
                  <div key={unit.id} className="list-row">
                    <div>
                      <b className="mono">{unit.labelPayload ?? unit.id}</b>
                      <p>
                        {unit.status === 'REWORK_RETEST' ? 'Uji Ulang (Pasca-Repair)' : 'Dari station sebelumnya'} •{' '}
                        {formatWibDateTime(unit.lastEventAtUtc)}
                      </p>
                    </div>
                    <div className="list-tail">
                      <StatusBadge tone={unit.status === 'REWORK_RETEST' ? 'rework' : 'info'}>
                        {unit.status === 'REWORK_RETEST' ? `Repair #${unit.attempts}` : unit.stageCode || 'Siap'}
                      </StatusBadge>
                      <div style={{ marginTop: 6 }}>
                        <button
                          type="button"
                          className="link"
                          onClick={() => {
                            setLabel(unit.labelPayload ?? '');
                            inputRef.current?.focus();
                          }}
                        >
                          Pilih
                        </button>
                      </div>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </Panel>
        </div>
      </section>
    </div>
  );
}
