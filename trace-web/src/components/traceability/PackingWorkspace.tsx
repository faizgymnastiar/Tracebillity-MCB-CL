'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import { cn } from '@/lib/cn';
import { formatNumber } from '@/lib/formatters';
import { scanInputProps } from '@/lib/scanInput';
import { Icon } from '@/components/ui/Icon';
import { EmptyState, KpiCard, PageHeader, Panel, StatusBadge } from '@/components/ui/SharedUi';
import type { Tone } from '@/components/ui/SharedUi';
import type { ProductionContext } from '@/types';
import { ScanCodePreview } from './ScanCodePreview';

export type PackingKind = 'inner' | 'outer';

interface BoxState {
  box: { qr: string; closedAt: string | null };
  members: string[];
  count: number;
  capacity: number;
  reused: boolean;
  canClose?: boolean;
  nextExpectedMember?: string | null;
}

interface WorkOrderSummary {
  workOrder: string;
  targetQty: number;
  ok: number;
  inner: number;
  outer: number;
  innerCapacity?: number;
  outerCapacity?: number;
  expectedInnerBoxes?: number;
  expectedOuterBoxes?: number;
  nextInnerQr?: string | null;
  nextOuterQr?: string | null;
  openInnerQr?: string | null;
  openOuterQr?: string | null;
  nextExpectedUnitSerial?: string | null;
  nextExpectedInnerForOuter?: string | null;
  innerStockAvailable?: number;
  innerStockBound?: number;
  outerStockAvailable?: number;
  outerStockBound?: number;
}

interface PackingViewMeta {
  eyebrow: string;
  description: string;
  panelTitle: string;
  hint: string;
  boxLabel: string;
  boxPlaceholder: string;
  openButtonLabel: string;
  memberLabel: string;
  memberPlaceholder: string;
  addButtonLabel: string;
  closeButtonLabel: string;
  membersTitle: string;
  emptyMembers: string;
}

const PACKING_META: Record<PackingKind, PackingViewMeta> = {
  inner: {
    eyebrow: 'Traceability • Kemasan Inner',
    description: 'Buka QR inner box lalu pindai serial unit OK akhir hingga kapasitas box terpenuhi.',
    panelTitle: 'Scan Inner Box',
    hint: 'Hanya unit berstatus OK akhir pada WO aktif yang dapat masuk inner box.',
    boxLabel: 'QR Inner Box',
    boxPlaceholder: 'SCAN INNER:000001',
    openButtonLabel: 'Buka inner box',
    memberLabel: 'Serial unit OK akhir',
    memberPlaceholder: 'SCAN SERIAL UNIT OK',
    addButtonLabel: 'Catat unit',
    closeButtonLabel: 'Tutup inner box',
    membersTitle: 'Isi Inner Box',
    emptyMembers: 'Belum ada serial unit di dalam inner box ini.',
  },
  outer: {
    eyebrow: 'Traceability • Kemasan Outer',
    description: 'Buka QR outer box hasil Generate ID lalu pindai QR inner box tertutup hingga kapasitas terpenuhi.',
    panelTitle: 'Scan Outer Box',
    hint: 'Hanya QR stok Generate ID (OUTER:) dan inner box tertutup pada WO aktif yang diterima.',
    boxLabel: 'QR Outer Box',
    boxPlaceholder: 'SCAN OUTER:000001',
    openButtonLabel: 'Buka outer box',
    memberLabel: 'QR inner box tertutup',
    memberPlaceholder: 'SCAN QR INNER TERTUTUP',
    addButtonLabel: 'Catat inner box',
    closeButtonLabel: 'Tutup outer box',
    membersTitle: 'Isi Outer Box',
    emptyMembers: 'Belum ada inner box di dalam outer box ini.',
  },
};

async function packingRequest<T>(route: string, options?: RequestInit): Promise<T> {
  const response = await fetch(`/api/v1/packing/${route}`, options);
  const result = await response.json();
  if (!response.ok) throw new Error(result.error ?? 'Permintaan gagal.');
  return result as T;
}

export function PackingWorkspace({
  production,
  kind,
  configuredCapacity,
  title,
}: {
  production: ProductionContext | null;
  kind: PackingKind;
  configuredCapacity?: number;
  title?: string;
}) {
  const [qr, setQr] = useState('');
  const [member, setMember] = useState('');
  const [preview, setPreview] = useState('');
  const [state, setState] = useState<BoxState | null>(null);
  const [summary, setSummary] = useState<WorkOrderSummary | null>(null);
  const [notice, setNotice] = useState<{ tone: 'ok' | 'error' | 'rework'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const memberInput = useRef<HTMLInputElement>(null);
  const boxInput = useRef<HTMLInputElement>(null);
  const inFlight = useRef(false);

  const meta = PACKING_META[kind];
  const resolvedTitle = title ?? (kind === 'inner' ? 'Packing Inner' : 'Packing Outer');
  const openBox = Boolean(state?.box.qr && !state.box.closedAt);
  const liveCapacity =
    state?.capacity
    ?? (kind === 'inner' ? summary?.innerCapacity : summary?.outerCapacity)
    ?? configuredCapacity;

  useEffect(() => {
    setState(null);
    setQr('');
    setMember('');
    setPreview('');
    setNotice(null);
  }, [kind]);

  useEffect(() => {
    if (!production?.activeWorkOrderNumber) {
      setSummary(null);
      return;
    }
    let cancelled = false;
    packingRequest<WorkOrderSummary>('work-order')
      .then((totals) => {
        if (!cancelled) setSummary(totals);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [kind, production?.activeWorkOrderNumber]);

  useEffect(() => {
    if (!busy && production?.activeWorkOrderNumber) {
      (openBox ? memberInput : boxInput).current?.focus();
    }
  }, [busy, kind, openBox, production?.activeWorkOrderNumber]);

  async function update(action: 'open' | 'add' | 'close', event?: FormEvent) {
    event?.preventDefault();
    if (!production || inFlight.current) return;
    inFlight.current = true;
    setBusy(true);
    setNotice(null);
    try {
      const next = await packingRequest<BoxState>(`${kind}/${action}`, {
        method: 'POST',
        headers: {
          'content-type': 'application/json',
          'x-trace-context-version': String(production.contextVersion),
        },
        body: JSON.stringify({ qr: action === 'open' ? qr : state?.box.qr, member }),
      });
      setState(next);
      setMember('');
      if (action === 'close') {
        setQr('');
        setPreview('');
        setNotice({ tone: 'ok', text: `Box ${next.box.qr} berhasil ditutup.` });
      } else if (next.reused) {
        setNotice({ tone: 'rework', text: 'Anggota sudah tercatat di box ini.' });
      }
      const totals = await packingRequest<WorkOrderSummary>('work-order');
      setSummary(totals);
    } catch (error) {
      setNotice({
        tone: 'error',
        text: error instanceof Error ? error.message : 'Packing gagal.',
      });
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  return (
    <div className="stack">
      <PageHeader
        title={resolvedTitle}
        eyebrow={meta.eyebrow}
        description={meta.description}
        actions={
          <div className="panel-actions">
            {typeof liveCapacity === 'number' && liveCapacity > 0 ? (
              <StatusBadge tone="neutral">
                Kapasitas {formatNumber(liveCapacity)} {kind === 'inner' ? 'pcs / inner' : 'inner / outer'}
              </StatusBadge>
            ) : null}
            {state ? (
              <StatusBadge tone={state.box.closedAt ? 'ok' : 'rework'}>
                {state.box.qr} • {state.count}/{state.capacity} ({state.box.closedAt ? 'Ditutup' : 'Terbuka'})
              </StatusBadge>
            ) : null}
          </div>
        }
      />

      {!production?.activeWorkOrderNumber ? (
        <div className="scan-alert error" role="status">
          Belum ada sesi produksi atau WO aktif. Mulai produksi dan pilih WO aktif di Control Room terlebih dahulu.
        </div>
      ) : (
        <>
          <section className="context-strip" aria-label="Konteks produksi">
            <div className="context-item">
              <small>WO aktif</small>
              <b className="mono">{production.activeWorkOrderNumber}</b>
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
              <b>{production.shiftName}</b>
            </div>
            <div className="context-item">
              <small>Model / SKU</small>
              <b>{production.skuName}</b>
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

          {summary ? (
            <div className="kpis">
              <KpiCard label="Target WO" value={`${formatNumber(summary.targetQty)} pcs`} meta={`WO ${summary.workOrder}`} />
              <KpiCard label="OK akhir" value={formatNumber(summary.ok)} meta="Unit siap dikemas" tone="ok" />
              <KpiCard
                label="Masuk Inner"
                value={formatNumber(summary.inner)}
                meta="Unit tercatat di inner box"
                tone="ok"
                highlight={kind === 'inner'}
              />
              <KpiCard
                label="Masuk Outer"
                value={formatNumber(summary.outer)}
                meta="Unit tercatat di outer box"
                tone="ok"
                highlight={kind === 'outer'}
              />
              {kind === 'inner' && typeof summary.innerStockAvailable === 'number' ? (
                <KpiCard
                  label="Stok ID Inner"
                  value={formatNumber(summary.innerStockAvailable)}
                  meta={`${formatNumber(summary.innerStockBound ?? 0)} terpakai • sinkron Generate ID`}
                  tone={summary.innerStockAvailable > 0 ? 'ok' : 'ng'}
                />
              ) : null}
              {kind === 'outer' && typeof summary.outerStockAvailable === 'number' ? (
                <KpiCard
                  label="Stok ID Outer"
                  value={formatNumber(summary.outerStockAvailable)}
                  meta={`${formatNumber(summary.outerStockBound ?? 0)} terpakai • sinkron Generate ID`}
                  tone={summary.outerStockAvailable > 0 ? 'ok' : 'ng'}
                />
              ) : null}
            </div>
          ) : null}

          {notice ? (
            <div className={cn('scan-alert', notice.tone)} role="status">
              {notice.text}
            </div>
          ) : null}

          <section className="split-grid">
            <div className="stack">
              <Panel title={meta.panelTitle} actions={<span className="helper">{meta.hint}</span>}>
                <form onSubmit={(event) => void update('open', event)} className="scan-form">
                  {!openBox ? <ScanCodePreview value={preview} /> : null}
                  <label className="grow">
                    {meta.boxLabel}
                    <input
                      {...scanInputProps}
                      ref={boxInput}
                      className="scan-input mono"
                      autoComplete="off"
                      placeholder={meta.boxPlaceholder}
                      required
                      value={qr}
                      onChange={(event) => {
                        setQr(event.target.value);
                        setPreview(event.target.value);
                        setState(null);
                      }}
                      disabled={busy}
                    />
                  </label>
                  <button type="submit" className="btn-primary" disabled={busy || !qr.trim()}>
                    <Icon name="scan" size={14} /> {meta.openButtonLabel}
                  </button>
                </form>

                {state && !state.box.closedAt ? (
                  <div style={{ marginTop: 16 }}>
                    <form onSubmit={(event) => void update('add', event)} className="scan-form">
                      <ScanCodePreview value={preview} />
                      <label className="grow">
                        {meta.memberLabel}
                        <input
                          {...scanInputProps}
                          ref={memberInput}
                          className="scan-input mono"
                          autoComplete="off"
                          placeholder={meta.memberPlaceholder}
                          value={member}
                          onChange={(event) => {
                            setMember(event.target.value);
                            setPreview(event.target.value);
                          }}
                          required
                          disabled={busy}
                        />
                      </label>
                      <button type="submit" className="btn-primary" disabled={busy || !member.trim()}>
                        <Icon name="check" size={14} /> {meta.addButtonLabel}
                      </button>
                    </form>

                    <div className="form-actions" style={{ marginTop: 14 }}>
                      <button
                        type="button"
                        className="btn-primary"
                        disabled={busy || !(state.canClose ?? state.count >= state.capacity)}
                        onClick={() => void update('close')}
                      >
                        <Icon name="check" size={14} /> {meta.closeButtonLabel}
                      </button>
                      <span className="helper">
                        Sisa kapasitas: <b>{formatNumber(Math.max(0, state.capacity - state.count))}</b> dari{' '}
                        <b>{formatNumber(state.capacity)}</b>
                      </span>
                    </div>
                  </div>
                ) : null}
              </Panel>
            </div>

            <div className="stack">
              <Panel
                title={state ? `${meta.membersTitle} (${state.box.qr})` : meta.membersTitle}
                actions={
                  state ? (
                    <StatusBadge tone={state.box.closedAt ? 'ok' : 'rework'}>
                      {state.count}/{state.capacity} • {state.box.closedAt ? 'Ditutup' : 'Terbuka'}
                    </StatusBadge>
                  ) : null
                }
              >
                {!state ? (
                  <EmptyState>Pindai {meta.boxLabel} terlebih dahulu untuk memuat daftar isi kemasan.</EmptyState>
                ) : state.members.length === 0 ? (
                  <EmptyState>{meta.emptyMembers}</EmptyState>
                ) : (
                  <div className="list">
                    {state.members.map((item, index) => (
                      <div key={item} className="list-row">
                        <div>
                          <b className="mono">{item}</b>
                        </div>
                        <div className="list-tail">
                          <span className="badge ok">#{index + 1}</span>
                        </div>
                      </div>
                    ))}
                  </div>
                )}
              </Panel>
            </div>
          </section>
        </>
      )}
    </div>
  );
}

interface HistoryRow {
  serial: string | null;
  label: string | null;
  sku: string;
  status: string;
  workOrder: string | null;
  originWorkOrder: string | null;
  client: string | null;
  inner: string | null;
  outer: string | null;
  time: string;
}

interface HistoryDetail {
  history: {
    unit: { serial: string | null; labelId: string | null };
    stationScans?: {
      id: string;
      stageCode: string;
      stageName: string;
      actorName: string;
      occurredAtUtc: string;
    }[];
    ngEvents: { id: string; stageCode: string; defectName: string; actorName: string; occurredAtUtc: string }[];
    reworkEvents: { id: string; attemptNo: number; action: string; actorName: string; performedAtUtc: string }[];
    okScan: { workOrderTargetNumber: string; occurredAtUtc: string } | null;
  };
  chain: { inner: string; outer: string | null } | null;
  destination: { workOrder: string | null; client: string | null; shippingReference: string | null } | null;
}

const timeFormat = new Intl.DateTimeFormat('id-ID', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Jakarta' });
const historyStatuses: Record<string, { label: string; tone: Tone }> = {
  IN_PROGRESS: { label: 'Proses Station', tone: 'info' },
  READY_PAIRING: { label: 'Siap Pairing SN', tone: 'ok' },
  OK_FINAL: { label: 'OK akhir', tone: 'ok' },
  NG_QUARANTINE: { label: 'Menunggu Repair', tone: 'ng' },
  REWORK_RETEST: { label: 'Uji ulang', tone: 'rework' },
  QC_HOLD: { label: 'Tahan QC', tone: 'ng' },
};

export function PackingHistory({
  initialSearch,
  title = 'Riwayat Unit',
}: {
  initialSearch: string;
  title?: string;
}) {
  const searchInput = useRef<HTMLInputElement>(null);
  const [search, setSearch] = useState(initialSearch);
  const [status, setStatus] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(1);
  const [hasNext, setHasNext] = useState(false);
  const [rows, setRows] = useState<HistoryRow[] | null>(null);
  const [detail, setDetail] = useState<HistoryDetail | null>(null);
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => { searchInput.current?.focus(); }, []);

  const load = useCallback(async (nextPage: number, filters: string) => {
    setBusy(true);
    setNotice('');
    setDetail(null);
    try {
      const params = new URLSearchParams(filters);
      params.set('page', String(nextPage));
      const result = await packingRequest<{ items: HistoryRow[]; hasNext: boolean }>(`history?${params}`);
      setRows(result.items);
      setHasNext(result.hasNext);
      setQuery(filters);
      setPage(nextPage);
    } catch (error) {
      setNotice(error instanceof Error ? error.message : 'Riwayat gagal dimuat.');
    } finally {
      setBusy(false);
    }
  }, []);

  useEffect(() => {
    if (initialSearch.trim()) void load(1, new URLSearchParams({ search: initialSearch }).toString());
  }, [initialSearch, load]);

  async function openDetail(reference: string) {
    setNotice('');
    setDetail(null);
    setBusy(true);
    try {
      setDetail(await packingRequest<HistoryDetail>(`history/unit?reference=${encodeURIComponent(reference)}`));
    } catch (error) {
      setNotice(error instanceof Error ? error.message : 'Riwayat unit gagal dimuat.');
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="unit-history">
      <PageHeader title={title} eyebrow="Traceability" description="Telusuri status unit, riwayat rework, dan kemasannya." />
      <Panel title="Cari unit">
        <form className="unit-history-filters" onSubmit={(event) => {
          event.preventDefault();
          if (busy) return;
          void load(1, new URLSearchParams({ search, status, from, to }).toString());
          searchInput.current?.select();
        }}>
          <ScanCodePreview value={search} />
          <label>
            Serial, ID Internal, box, atau WO
            <input
              {...scanInputProps}
              ref={searchInput}
              autoComplete="off"
              placeholder="Ketik atau pindai kode"
              value={search}
              onChange={(event) => setSearch(event.target.value)}
            />
          </label>
          <label>Status<select value={status} onChange={(event) => setStatus(event.target.value)}>
            <option value="">Semua status</option>
            {Object.entries(historyStatuses).map(([value, item]) => <option key={value} value={value}>{item.label}</option>)}
          </select></label>
          <label>Dari tanggal<input type="date" value={from} onChange={(event) => setFrom(event.target.value)} /></label>
          <label>Sampai tanggal<input type="date" value={to} onChange={(event) => setTo(event.target.value)} /></label>
          <button className="btn-primary" disabled={busy}>{busy && !rows ? 'Memuat…' : 'Cari'}</button>
          <button type="button" disabled={busy} onClick={() => {
            setSearch(''); setStatus(''); setFrom(''); setTo('');
            void load(1, '');
          }}>Reset</button>
        </form>
      </Panel>
      {notice && <p className="scan-alert error" role="alert">{notice}</p>}
      <Panel title="Hasil pencarian" actions={rows ? <span className="helper">{rows.length} unit di halaman ini</span> : null}>
        {!rows?.length && (
          <p className="unit-history-empty" role="status">
            {busy ? 'Memuat riwayat…' : rows ? 'Tidak ada unit yang cocok dengan filter.' : 'Pindai kode atau klik Cari untuk melihat riwayat.'}
          </p>
        )}
        {rows && rows.length > 0 && <>
          <div className="unit-history-scroll" tabIndex={0} aria-label="Tabel riwayat unit">
            <table>
              <thead>
                <tr>
                  <th>Serial / ID Internal</th><th>Status</th><th>SKU</th><th>WO asal</th>
                  <th>WO tujuan</th><th>Klien tujuan</th><th>Inner</th><th>Outer</th><th>Waktu (WIB)</th>
                </tr>
              </thead>
              <tbody>{rows.map((row) => {
                const reference = row.serial ?? row.label ?? '';
                const rowStatus = historyStatuses[row.status];
                const selected = Boolean(reference && (detail?.history.unit.serial === reference || detail?.history.unit.labelId === reference));
                return <tr key={reference} data-selected={selected}>
                  <td>
                    <button className="unit-history-reference" aria-pressed={selected} disabled={busy || !reference} onClick={() => void openDetail(reference)}>
                      {reference || '—'}
                    </button>
                    {row.serial && row.label && <small>{row.label}</small>}
                  </td>
                  <td><StatusBadge tone={rowStatus?.tone ?? 'neutral'}>{rowStatus?.label ?? row.status}</StatusBadge></td>
                  <td>{row.sku}</td><td>{row.originWorkOrder ?? '—'}</td>
                  <td>{row.workOrder ?? '—'}</td><td>{row.client ?? '—'}</td><td>{row.inner ?? '—'}</td><td>{row.outer ?? '—'}</td>
                  <td>{timeFormat.format(new Date(row.time))}</td>
                </tr>;
              })}</tbody>
            </table>
          </div>
          <nav className="unit-history-pages" aria-label="Halaman riwayat">
            <button disabled={busy || page === 1} onClick={() => void load(page - 1, query)}>Sebelumnya</button>
            <span>Halaman {page}</span>
            <button disabled={busy || !hasNext} onClick={() => void load(page + 1, query)}>Berikutnya</button>
          </nav>
        </>}
      </Panel>
      {detail && <Panel title={`Jejak ${detail.history.unit.serial ?? detail.history.unit.labelId}`}
        actions={<button type="button" onClick={() => setDetail(null)}>Tutup detail</button>}>
        <dl className="unit-history-boxes">
          <div><dt>ID Internal</dt><dd>{detail.history.unit.labelId ?? '—'}</dd></div>
          <div><dt>Inner</dt><dd>{detail.chain?.inner ?? '—'}</dd></div>
          <div><dt>Outer</dt><dd>{detail.chain?.outer ?? '—'}</dd></div>
          <div><dt>WO tujuan</dt><dd>{detail.destination?.workOrder ?? '—'}</dd></div>
          <div><dt>Klien tujuan</dt><dd>{detail.destination?.client ?? '—'}</dd></div>
          <div><dt>Referensi pengiriman</dt><dd>{detail.destination?.shippingReference ?? '—'}</dd></div>
        </dl>
        <ol className="unit-history-timeline">{[
          ...(detail.history.stationScans ?? []).map((item) => ({
            id: item.id, time: item.occurredAtUtc,
            message: `OK Station ${item.stageCode} (${item.stageName}) · ${item.actorName}`
          })),
          ...detail.history.ngEvents.map((item) => ({
            id: item.id, time: item.occurredAtUtc,
            message: `NG ${item.stageCode} · ${item.defectName} · ${item.actorName}`
          })),
          ...detail.history.reworkEvents.map((item) => ({
            id: item.id, time: item.performedAtUtc,
            message: `Repair ${item.attemptNo} · ${item.action} · ${item.actorName}`
          })),
          ...(detail.history.okScan ? [{
            id: 'ok', time: detail.history.okScan.occurredAtUtc,
            message: `Pairing SN · WO ${detail.history.okScan.workOrderTargetNumber}`
          }] : []),
        ].sort((a, b) => a.time.localeCompare(b.time)).map((item) =>
          <li key={item.id}><time dateTime={item.time}>{timeFormat.format(new Date(item.time))} WIB</time><strong>{item.message}</strong></li>)}</ol>
      </Panel>}
    </div>
  );
}
