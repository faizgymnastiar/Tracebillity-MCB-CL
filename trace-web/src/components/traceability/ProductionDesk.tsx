'use client';

import Link from 'next/link';
import { useCallback, useEffect, useMemo, useState } from 'react';
import type { MasterCatalog, ProductionContext, ProductionOverview, WorkOrderInfo } from '@/types';
import { cn } from '@/lib/cn';
import { getIsoDate } from '@/lib/datetime';
import { formatNumber } from '@/lib/formatters';
import { plnBatch } from '@/lib/plnBatch';
import { Icon } from '@/components/ui/Icon';
import { EmptyState, Panel, StatusBadge } from '@/components/ui/SharedUi';

interface WoDraft {
  key: number;
  number: string;
  client: string;
  shippingReference: string;
  targetQty: string;
  productionDate: string;
  /** Kosong = otomatis melanjutkan nomor terakhir. */
  startSeqText: string;
}

const SEQ_DIGITS = 4;

interface UsbQueueJob {
  jobId: string;
  batchId: string;
  roll: 'INT' | 'INNER' | 'OUTER';
  pole: string;
  quantity: number;
  workOrderNumber: string;
  productionDate: string;
  batchCode: string;
  requestedByName: string;
  requestedAtUtc: string;
}

interface UsbQueueResponse {
  pendingCounts: Record<string, number>;
  jobs: UsbQueueJob[];
}

function emptyDraft(key: number, targetQty = '1950', productionDate = getIsoDate()): WoDraft {
  return {
    key,
    number: '',
    client: '',
    shippingReference: '',
    targetQty,
    productionDate,
    startSeqText: '',
  };
}

function buildPlnPrefixPreview(plnCode: string | null | undefined, productionDate: string): string {
  const batch = plnBatch(productionDate);
  return plnCode && batch ? `PLN${plnCode}06220${productionDate.slice(2, 4)}${batch}` : '';
}

function toInput(draft: WoDraft) {
  return {
    number: draft.number.trim().toUpperCase(),
    client: draft.client.trim(),
    shippingReference: draft.shippingReference.trim(),
    targetQty: Number.parseInt(draft.targetQty, 10) || 0,
    productionDate: draft.productionDate.trim(),
    startSeqText: draft.startSeqText.trim(),
  };
}

const FLOOR_HAK = [
  'production.manage',
  'admin.master',
  'admin.accounts',
  'station.all',
  'repair.record',
  'ng.record',
  'scan.unit',
  'scan.inner',
  'scan.outer',
];

function formatSeqPreview(seq: number, digits: number): string {
  const num = String(seq);
  return num.length >= digits ? num : num.padStart(digits, '0');
}

function formatStart(seq: number | null): string {
  return seq === null ? 'otomatis' : `${formatSeqPreview(seq, SEQ_DIGITS)} (otomatis)`;
}

function formatSnPreview(prefix: string, seq: number, digits: number): string {
  return `${prefix.trim().toUpperCase()}${formatSeqPreview(seq, digits)}`;
}

async function readError(response: Response, fallback: string): Promise<string> {
  try {
    const payload = (await response.json()) as { error?: string };
    return payload.error ?? fallback;
  } catch {
    return fallback;
  }
}

/**
 * Beranda operator Fase 1: konteks produksi aktif, modal "Mulai produksi"
 * (shift/line/SKU + multi-WO + pilih WO aktif), ganti WO aktif, dan akhiri sesi.
 */
export function ProductionDesk() {
  const [production, setProduction] = useState<ProductionContext | null>(null);
  const [activeSessions, setActiveSessions] = useState<ProductionContext[]>([]);
  const [canManage, setCanManage] = useState(false);
  const [lockedLineId, setLockedLineId] = useState<string | null>(null);
  const [catalog, setCatalog] = useState<MasterCatalog | null>(null);
  const [hak, setHak] = useState<string[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const [modalOpen, setModalOpen] = useState(false);
  const [shiftId, setShiftId] = useState('');
  const [lineId, setLineId] = useState('');
  const [poleId, setPoleId] = useState('');
  const [skuId, setSkuId] = useState('');
  const [drafts, setDrafts] = useState<WoDraft[]>([emptyDraft(0)]);
  const [activeKey, setActiveKey] = useState(0);
  const [addWoOpen, setAddWoOpen] = useState(false);
  const [addDraft, setAddDraft] = useState<WoDraft>(emptyDraft(0));
  const [usbQueue, setUsbQueue] = useState<UsbQueueResponse | null>(null);

  const loadUsbQueue = useCallback(async (): Promise<void> => {
    try {
      const response = await fetch('/api/v1/labels/usb-queue', { cache: 'no-store' });
      if (response.ok) setUsbQueue((await response.json()) as UsbQueueResponse);
    } catch {
      // Abaikan kegagalan polling antrean cetak.
    }
  }, []);

  const reload = useCallback(async (): Promise<void> => {
    try {
      const [meResponse, currentResponse] = await Promise.all([
        fetch('/api/v1/auth/me', { cache: 'no-store' }),
        fetch('/api/v1/production/current', { cache: 'no-store' }),
      ]);
      if (meResponse.ok) {
        const me = (await meResponse.json()) as { hak?: string[]; production?: ProductionContext | null };
        setHak(me.hak ?? []);
        if (me.production) setProduction(me.production);
      }
      if (currentResponse.ok) {
        const current = (await currentResponse.json()) as ProductionOverview;
        setProduction(current.production);
        setCanManage(Boolean(current.canManage));
        setLockedLineId(current.lockedLineId ?? null);
        setActiveSessions(current.activeSessions ?? []);
      }
      await loadUsbQueue();
    } catch {
      setError('Gagal memuat konteks produksi.');
    } finally {
      setLoading(false);
    }
  }, [loadUsbQueue]);

  useEffect(() => {
    void reload();
    fetch('/api/v1/master/catalog/active', { cache: 'no-store' })
      .then(async (response) => {
        if (response.ok) setCatalog((await response.json()) as MasterCatalog);
      })
      .catch(() => undefined);
  }, [reload]);

  const canOperate = useMemo(
    () => hak.some((item) => FLOOR_HAK.includes(item) || item.startsWith('station:')),
    [hak],
  );
  const shiftChoices = catalog?.shifts ?? [];
  const lineChoices = catalog?.lines ?? [];
  const poleChoices = catalog?.poles ?? [];
  const selectedPole = useMemo(
    () => poleChoices.find((p) => p.id === poleId) ?? poleChoices[0],
    [poleChoices, poleId],
  );
  const modalInnerCap = selectedPole?.innerCapacity ?? 12;
  const modalOuterCap = selectedPole?.outerCapacity ?? 10;
  const skuChoices = useMemo(() => {
    const all = catalog?.skus ?? [];
    if (!poleId) return all;
    return all.filter((s) => s.poleId === poleId);
  }, [catalog?.skus, poleId]);

  const selectedSku = useMemo(
    () => skuChoices.find((s) => s.id === skuId) ?? skuChoices[0],
    [skuChoices, skuId],
  );

  const [nextSeqs, setNextSeqs] = useState<Record<string, number>>({});
  const formSkuId = modalOpen ? selectedSku?.id ?? '' : catalog?.skus.find((item) => item.code === production?.skuCode)?.id ?? '';
  const formDates = (modalOpen ? drafts.map((item) => item.productionDate) : [addDraft.productionDate]).join(',');
  const formOpen = modalOpen || addWoOpen;

  // Ambil nomor urut serial berikutnya dari server untuk setiap tanggal produksi di formulir.
  useEffect(() => {
    if (!formOpen || !formSkuId) return undefined;
    let active = true;
    const dates = [...new Set(formDates.split(','))].filter((date) => plnBatch(date));
    void Promise.all(dates.map(async (date) => {
      const query = new URLSearchParams({ skuId: formSkuId, date });
      const response = await fetch(`/api/v1/production/next-serial?${query}`, { cache: 'no-store' });
      if (!response.ok) return null;
      const data = (await response.json()) as { nextSeq?: number };
      return [`${formSkuId}|${date}`, data.nextSeq ?? 1] as const;
    })).then((entries) => {
      const found = entries.filter((entry) => entry !== null);
      if (active) setNextSeqs((current) => ({ ...current, ...Object.fromEntries(found) }));
    }).catch(() => undefined);
    return () => {
      active = false;
    };
  }, [formOpen, formSkuId, formDates]);

  /** Nomor urut awal tiap baris WO; baris kosong melanjutkan nomor tertinggi pada tanggal yang sama. Null = belum diketahui. */
  const startNumbers = (rows: WoDraft[]): Array<number | null> => {
    const lastByDate = new Map<string, number>();
    return rows.map((row) => {
      const fromServer = nextSeqs[`${formSkuId}|${row.productionDate}`];
      const last = lastByDate.get(row.productionDate) ?? (fromServer === undefined ? null : fromServer - 1);
      const typed = Number.parseInt(row.startSeqText, 10);
      const start = row.startSeqText.trim() ? (typed > 0 ? typed : null) : last === null ? null : last + 1;
      if (start !== null) {
        const end = start + (Number.parseInt(row.targetQty, 10) || 0) - 1;
        lastByDate.set(row.productionDate, Math.max(last ?? 0, end));
      }
      return start;
    });
  };

  const openModal = (): void => {
    setError('');
    setNotice('');
    const defaultPole = poleChoices.find((p) => p.code === '3P') ?? poleChoices[0];
    setShiftId(shiftChoices[0]?.id ?? '');
    setLineId(lockedLineId ?? lineChoices[0]?.id ?? '');
    setPoleId(defaultPole?.id ?? '');
    const matchingSkus = defaultPole
      ? (catalog?.skus ?? []).filter((s) => s.poleId === defaultPole.id)
      : (catalog?.skus ?? []);
    setSkuId(matchingSkus[0]?.id ?? '');
    const defaultTarget = defaultPole?.code === '3P' ? '1950' : String((defaultPole?.innerCapacity ?? 12) * 10);
    setNextSeqs({});
    setDrafts([emptyDraft(0, defaultTarget)]);
    setActiveKey(0);
    setModalOpen(true);
  };

  const updateDraft = (key: number, patch: Partial<WoDraft>): void => {
    setDrafts((items) => items.map((item) => (item.key === key ? { ...item, ...patch } : item)));
  };

  const startProduction = async (): Promise<void> => {
    const workOrders = drafts.map(toInput).filter((item) => item.number && item.client);
    if (workOrders.length === 0) {
      setError('Isi minimal satu WO lengkap (nomor & klien).');
      return;
    }
    if (workOrders.some((item) => item.targetQty < 1 || item.targetQty > 9999)) {
      setError('Target pcs setiap WO harus antara 1 sampai 9.999.');
      return;
    }
    if (workOrders.some((item) => item.startSeqText !== '' && !/^(?!0+$)\d{1,4}$/.test(item.startSeqText))) {
      setError('Nomor urut awal harus 0001 sampai 9999, atau kosongkan agar otomatis.');
      return;
    }
    const activeNumber = toInput(drafts.find((item) => item.key === activeKey) ?? drafts[0]);
    const effectiveShiftId = shiftId || shiftChoices[0]?.id || '';
    const effectiveLineId = lineId || lockedLineId || lineChoices[0]?.id || '';
    const effectiveSkuId = selectedSku?.id || skuId || '';
    if (!effectiveShiftId || !effectiveLineId || !effectiveSkuId) {
      setError('Shift, Line, dan Model/SKU wajib dipilih sebelum memulai produksi.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      const response = await fetch('/api/v1/production/start', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          shiftId: effectiveShiftId,
          lineId: effectiveLineId,
          poleId: selectedPole?.id || poleId || undefined,
          skuId: effectiveSkuId,
          workOrders,
          activeWorkOrderNumber: activeNumber.number || workOrders[0].number,
        }),
      });
      if (!response.ok) {
        setError(await readError(response, 'Sesi produksi gagal dimulai.'));
        return;
      }
      setProduction((await response.json()) as ProductionContext);
      setModalOpen(false);
      setNotice('Sesi produksi Line aktif & label ID Internal, Inner, dan Outer otomatis di-generate.');
      await reload();
    } catch {
      setError('Tidak dapat menghubungi server.');
    } finally {
      setBusy(false);
    }
  };

  const selectLine = async (targetLineId: string): Promise<void> => {
    setBusy(true);
    setError('');
    try {
      const response = await fetch('/api/v1/production/select-line', {
        method: 'PUT',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ lineId: targetLineId }),
      });
      if (!response.ok) {
        setError(await readError(response, 'Gagal memilih Line aktif.'));
        return;
      }
      setProduction((await response.json()) as ProductionContext);
      setNotice('Line aktif diperbarui untuk sesi Anda.');
    } finally {
      setBusy(false);
    }
  };

  const switchWorkOrder = async (number: string): Promise<void> => {
    setBusy(true);
    setError('');
    try {
      const response = await fetch('/api/v1/production/active-work-order', {
        method: 'PUT',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ number }),
      });
      if (!response.ok) {
        setError(await readError(response, 'Ganti WO gagal.'));
        return;
      }
      setProduction((await response.json()) as ProductionContext);
      setNotice(`WO aktif sekarang ${number}. Layar scan yang masih membuka konteks lama harus dimuat ulang.`);
    } finally {
      setBusy(false);
    }
  };

  const addWorkOrder = async (): Promise<void> => {
    const input = toInput(addDraft);
    if (!input.number || !input.client || input.targetQty < 1 || input.targetQty > 9999) {
      setError('WO baru butuh nomor, klien, dan target pcs antara 1–9.999.');
      return;
    }
    if (input.startSeqText !== '' && !/^(?!0+$)\d{1,4}$/.test(input.startSeqText)) {
      setError('Nomor urut awal harus 0001 sampai 9999, atau kosongkan agar otomatis.');
      return;
    }
    setBusy(true);
    setError('');
    try {
      const lineQuery = production?.lineId ? `?lineId=${encodeURIComponent(production.lineId)}` : '';
      const response = await fetch(`/api/v1/production/work-orders${lineQuery}`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify(input),
      });
      if (!response.ok) {
        setError(await readError(response, 'Penambahan WO gagal.'));
        return;
      }
      setProduction((await response.json()) as ProductionContext);
      setAddDraft(emptyDraft(0, String(production?.targetQty ?? 1950)));
      setAddWoOpen(false);
      setNotice(`WO ${input.number} ditambahkan & label ID Internal, Inner, Outer otomatis di-generate.`);
    } finally {
      setBusy(false);
    }
  };

  const endSession = async (): Promise<void> => {
    setBusy(true);
    setError('');
    try {
      const lineQuery = production?.lineId ? `?lineId=${encodeURIComponent(production.lineId)}` : '';
      const response = await fetch(`/api/v1/production/end${lineQuery}`, { method: 'DELETE' });
      if (!response.ok) {
        setError(await readError(response, 'Mengakhiri sesi gagal.'));
        return;
      }
      setProduction(null);
      setNotice('Sesi produksi Line diakhiri. Mulai sesi baru untuk melanjutkan produksi.');
      await reload();
    } finally {
      setBusy(false);
    }
  };

  const queueArgoxPrint = async (batches: Array<{ id: string; label: string }>, woNumber: string): Promise<void> => {
    if (batches.length === 0) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      let queued = 0;
      let reused = 0;
      for (const batch of batches) {
        const key = (globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random()}`).slice(0, 64);
        const response = await fetch('/api/v1/labels/print-jobs', {
          method: 'POST',
          headers: { 'content-type': 'application/json' },
          body: JSON.stringify({
            batchId: batch.id,
            labelIds: [],
            channel: 'DIRECT_PRINTER',
            note: `Auto-print ${batch.label} ${woNumber}`,
            idempotencyKey: `AUTO-${key}`,
          }),
        });
        if (!response.ok) {
          setError(await readError(response, `Gagal mengirim cetak ${batch.label} ke antrean Argox.`));
          return;
        }
        const data = (await response.json()) as { reused?: boolean };
        if (data.reused) reused += 1;
        else queued += 1;
      }
      await loadUsbQueue();
      const labelsText = batches.map((b) => b.label).join(', ');
      setNotice(
        queued > 0
          ? `Job cetak (${labelsText}) untuk ${woNumber} dikirim ke antrean Argox. ` +
            'Printer akan mencetak otomatis sesuai gulungan yang sedang aktif.'
          : `Batch ${labelsText} untuk ${woNumber} sudah ada di antrean tunggu Argox (${reused} job).`,
      );
    } catch {
      setError('Gagal mengirim job cetak ke antrean Argox.');
    } finally {
      setBusy(false);
    }
  };

  const cancelUsbJob = async (jobId: string): Promise<void> => {
    setBusy(true);
    setError('');
    try {
      const response = await fetch(`/api/v1/labels/print-jobs/${encodeURIComponent(jobId)}/usb/cancel`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: '{}',
      });
      if (!response.ok) {
        setError(await readError(response, 'Gagal membatalkan antrean cetak.'));
        return;
      }
      await loadUsbQueue();
      setNotice('Job cetak dibatalkan dari antrean Argox.');
    } finally {
      setBusy(false);
    }
  };

  if (loading) {
    return (
      <section className="public-card control-room-session">
        <p className="helper">Memuat konteks produksi…</p>
      </section>
    );
  }

  return (
    <section className="public-card control-room-session">
      <div style={{ display: 'flex', justifyContent: 'space-between', gap: 16, flexWrap: 'wrap', alignItems: 'center' }}>
        <div>
          <div className="eyebrow">SESI PRODUKSI</div>
          <h2 style={{ margin: '6px 0 2px', fontSize: 18 }}>
            {production ? `Aktif — ${production.activeWorkOrderNumber ?? 'tanpa WO'}` : 'Belum ada sesi produksi'}
          </h2>
          <p className="lead" style={{ marginBottom: 0 }}>
            {production
              ? `${production.skuName} (${production.familyCode}) • Line ${production.lineName} • Shift ${production.shiftName}`
              : canManage
                ? 'Klik "Mulai produksi" untuk memilih shift, line, SKU, dan work order Line hari ini.'
                : canOperate
                  ? 'Menunggu Leader Produksi memulai sesi & WO pada Line Anda.'
                  : 'Akun ini tidak memiliki hak operasi lantai produksi.'}
            {production ? ` • konteks v${production.contextVersion}` : ''}
          </p>
        </div>
        <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
          {canManage ? (
            <button type="button" className="hero-button primary" onClick={openModal} disabled={busy}>
              <Icon name="check" size={14} /> {production ? 'Mulai sesi Line baru' : 'Mulai produksi'}
            </button>
          ) : null}
          {production && canManage ? (
            <button type="button" className="hero-button ghost" style={{ borderColor: '#a30f2d', color: '#a30f2d' }}
              onClick={() => void endSession()} disabled={busy}>
              Akhiri sesi
            </button>
          ) : null}
          {!canManage && canOperate ? (
            <button type="button" className="hero-button ghost" style={{ borderColor: '#cbd5e1', color: '#161b41' }}
              onClick={() => void reload()} disabled={busy}>
              <Icon name="refresh" size={14} /> Muat ulang sesi Line
            </button>
          ) : null}
        </div>
      </div>

      {!lockedLineId && activeSessions.length > 1 ? (
        <div className="seg-tabs" style={{ marginTop: 12 }} aria-label="Pilih Line aktif">
          {activeSessions.map((item) => (
            <button
              key={item.productionSessionId}
              type="button"
              className={cn('seg-tab', item.lineId === production?.lineId && 'active')}
              onClick={() => void selectLine(item.lineId ?? '')}
              disabled={busy}
            >
              {item.lineCode} — {item.activeWorkOrderNumber ?? item.skuCode}
            </button>
          ))}
        </div>
      ) : null}

      {error ? <div className="scan-alert error" style={{ marginTop: 14 }}>{error}</div> : null}
      {notice && !error ? <div className="scan-alert ok" style={{ marginTop: 14 }}>{notice}</div> : null}

      {production ? (
        <div style={{ marginTop: 16 }}>
          <Panel
            title={`Work order dalam sesi (${production.workOrders.length})`}
            actions={
              canManage ? (
                <button
                  type="button"
                  onClick={() => {
                    setAddWoOpen((open) => !open);
                    setError('');
                  }}
                >
                  <b aria-hidden="true">+</b> Tambah WO
                </button>
              ) : null
            }
          >
            {addWoOpen ? (
              <div className="login-grid-2" style={{ marginBottom: 14 }}>
                <label className="login-field">
                  <span className="login-label">Nomor WO</span>
                  <input className="login-input mono" value={addDraft.number}
                    onChange={(event) => setAddDraft({ ...addDraft, number: event.target.value.toUpperCase() })}
                    placeholder="WO-2026-05" />
                </label>
                <label className="login-field">
                  <span className="login-label">Klien</span>
                  <input className="login-input" value={addDraft.client}
                    onChange={(event) => setAddDraft({ ...addDraft, client: event.target.value })} />
                </label>
                <label className="login-field">
                  <span className="login-label">Tanggal Produksi</span>
                  <input className="login-input" type="date" value={addDraft.productionDate}
                    onChange={(event) => setAddDraft({ ...addDraft, productionDate: event.target.value })} />
                </label>
                <label className="login-field">
                  <span className="login-label">Batch PLN (otomatis)</span>
                  <input className="login-input mono" value={plnBatch(addDraft.productionDate)} readOnly tabIndex={-1} />
                </label>
                <label className="login-field">
                  <span className="login-label">Target Pcs</span>
                  <input
                    className="login-input"
                    type="number"
                    min={1}
                    max={9999}
                    value={addDraft.targetQty}
                    onChange={(event) => setAddDraft({ ...addDraft, targetQty: event.target.value })}
                  />
                </label>
                <label className="login-field">
                  <span className="login-label">Nomor Urut Awal</span>
                  <input
                    className="login-input mono"
                    value={addDraft.startSeqText}
                    onChange={(event) => setAddDraft({ ...addDraft, startSeqText: event.target.value })}
                    placeholder={formatStart(startNumbers([addDraft])[0])}
                  />
                </label>
                <div style={{ gridColumn: '1 / -1' }}>
                  <button type="button" className="btn-primary" onClick={() => void addWorkOrder()} disabled={busy}>
                    Simpan WO &amp; Generate Label
                  </button>
                </div>
              </div>
            ) : null}

            <div className="list">
              {production.workOrders.map((wo: WorkOrderInfo) => {
                const isActive = wo.number === production.activeWorkOrderNumber;
                const snRange =
                  wo.startSeq && wo.seqDigits
                    ? wo.serialPrefix
                      ? ` • SN ${formatSnPreview(wo.serialPrefix, wo.startSeq, wo.seqDigits)} s/d ` +
                        `${formatSnPreview(wo.serialPrefix, wo.startSeq + wo.targetQty - 1, wo.seqDigits)}`
                      : ` • Running #${formatSeqPreview(wo.startSeq, wo.seqDigits)} s/d ` +
                        `#${formatSeqPreview(wo.startSeq + wo.targetQty - 1, wo.seqDigits)}`
                    : '';
                return (
                  <div key={wo.id} className={cn('list-row', isActive && 'is-active')}>
                    <div>
                      <b className="mono">{wo.number}</b>
                      {wo.batchCode ? (
                        <> <StatusBadge tone="info">{wo.productionDate} • {wo.batchCode}</StatusBadge></>
                      ) : null}
                      <p>
                        {wo.client} • Ref kirim: {wo.shippingReference || '—'} • Target {formatNumber(wo.targetQty)} pcs
                        {snRange}
                      </p>
                      {wo.intBatchId || wo.innerBatchId || wo.outerBatchId ? (
                        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', marginTop: 6, fontSize: 12, alignItems: 'center' }}>
                          {canManage ? (
                            <button
                              type="button"
                              className="hero-button primary"
                              style={{ padding: '4px 10px', fontSize: 12 }}
                              disabled={busy}
                              onClick={() => {
                                const list = [
                                  wo.intBatchId ? { id: wo.intBatchId, label: 'INT' } : null,
                                  wo.innerBatchId ? { id: wo.innerBatchId, label: 'INNER' } : null,
                                  wo.outerBatchId ? { id: wo.outerBatchId, label: 'OUTER' } : null,
                                ].filter((x): x is { id: string; label: string } => x !== null);
                                void queueArgoxPrint(list, wo.number);
                              }}
                            >
                              <Icon name="print" size={12} /> Kirim Cetak Argox (Semua)
                            </button>
                          ) : null}
                          {wo.intBatchId ? (
                            <>
                              {canManage ? (
                                <button
                                  type="button"
                                  className="link"
                                  disabled={busy}
                                  onClick={() => void queueArgoxPrint([{ id: wo.intBatchId!, label: 'INT' }], wo.number)}
                                >
                                  Cetak INT
                                </button>
                              ) : null}
                              <Link className="link" href={`/labels/preview?batch=${encodeURIComponent(wo.intBatchId)}&print=1`}>
                                (Pratinjau INT)
                              </Link>
                            </>
                          ) : null}
                          {wo.innerBatchId ? (
                            <>
                              {canManage ? (
                                <button
                                  type="button"
                                  className="link"
                                  disabled={busy}
                                  onClick={() => void queueArgoxPrint([{ id: wo.innerBatchId!, label: 'INNER' }], wo.number)}
                                >
                                  Cetak Inner
                                </button>
                              ) : null}
                              <Link className="link" href={`/labels/preview?batch=${encodeURIComponent(wo.innerBatchId)}&print=1`}>
                                (Pratinjau Inner)
                              </Link>
                            </>
                          ) : null}
                          {wo.outerBatchId ? (
                            <>
                              {canManage ? (
                                <button
                                  type="button"
                                  className="link"
                                  disabled={busy}
                                  onClick={() => void queueArgoxPrint([{ id: wo.outerBatchId!, label: 'OUTER' }], wo.number)}
                                >
                                  Cetak Outer
                                </button>
                              ) : null}
                              <Link className="link" href={`/labels/preview?batch=${encodeURIComponent(wo.outerBatchId)}&print=1`}>
                                (Pratinjau Outer)
                              </Link>
                            </>
                          ) : null}
                        </div>
                      ) : null}
                    </div>
                    <div className="list-tail">
                      {isActive ? (
                        <StatusBadge tone="ok">AKTIF</StatusBadge>
                      ) : (
                        canManage ? (
                          <button type="button" className="link" onClick={() => void switchWorkOrder(wo.number)} disabled={busy}>
                            Jadikan aktif
                          </button>
                        ) : null
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
            <p className="helper" style={{ margin: '10px 0 0' }}>
              Mengganti WO menaikkan versi konteks; layar scan yang masih memakai konteks lama akan
              ditolak backend sampai konteks dimuat ulang.
            </p>
          </Panel>

          {usbQueue && usbQueue.jobs.length > 0 ? (
            <div style={{ marginTop: 12 }}>
              <Panel
                title={`Antrean Argox Otomatis (${usbQueue.jobs.length})`}
                actions={
                  <button type="button" onClick={() => void loadUsbQueue()} disabled={busy}>
                    <Icon name="refresh" size={12} /> Muat ulang
                  </button>
                }
              >
                <p className="helper" style={{ marginTop: 0 }}>
                  INT: {usbQueue.pendingCounts.INT ?? 0} • INNER: {usbQueue.pendingCounts.INNER ?? 0} •{' '}
                  OUTER: {usbQueue.pendingCounts.OUTER ?? 0}. Aplikasi Argox Auto-Print di PC printer otomatis
                  mencetak sesuai gulungan yang dipilih.
                </p>
                <div className="list">
                  {usbQueue.jobs.map((job) => (
                    <div key={job.jobId} className="list-row">
                      <div>
                        <StatusBadge tone="info">{job.roll}</StatusBadge>{' '}
                        <b className="mono">{job.batchId}</b>
                        <p>
                          {job.workOrderNumber ? `WO ${job.workOrderNumber} • ` : ''}
                          {formatNumber(job.quantity)} label • {job.pole || 'Unit'}
                        </p>
                      </div>
                      <div className="list-tail">
                        {canManage ? (
                          <button type="button" className="link" disabled={busy} onClick={() => void cancelUsbJob(job.jobId)}>
                            Batalkan
                          </button>
                        ) : null}
                      </div>
                    </div>
                  ))}
                </div>
              </Panel>
            </div>
          ) : null}
        </div>
      ) : null}

      {modalOpen ? (
        <div className="ltn-modal-backdrop" role="dialog" aria-modal="true" aria-label="Mulai produksi">
          <div className="ltn-modal-card">
            <div className="dialog-head">
              <h2>Mulai produksi</h2>
              <button type="button" className="topbar-icon" onClick={() => setModalOpen(false)} aria-label="Tutup">
                <Icon name="close" size={14} />
              </button>
            </div>
            {error ? <div className="scan-alert error" style={{ marginBottom: 12 }}>{error}</div> : null}

            {!catalog ? (
              <EmptyState>Master produksi belum tersedia. Pastikan backend berjalan dan migrasi sudah diterapkan.</EmptyState>
            ) : (
              <>
                <div className="login-grid-2">
                  <label className="login-field">
                    <span className="login-label">Shift Kerja</span>
                    <select className="login-input" value={shiftId} onChange={(event) => setShiftId(event.target.value)}>
                      {shiftChoices.map((item) => (
                        <option key={item.id} value={item.id}>{item.code} — {item.name}</option>
                      ))}
                    </select>
                  </label>
                  <label className="login-field">
                    <span className="login-label">Line / Mesin</span>
                    <select
                      className="login-input"
                      value={lineId}
                      disabled={Boolean(lockedLineId)}
                      onChange={(event) => setLineId(event.target.value)}
                    >
                      {lineChoices.map((item) => (
                        <option key={item.id} value={item.id}>{item.code} — {item.name}</option>
                      ))}
                    </select>
                  </label>
                  <label className="login-field">
                    <span className="login-label">Series / Pole MCB</span>
                    <select
                      className="login-input"
                      value={poleId}
                      onChange={(event) => {
                        const nextPole = event.target.value;
                        setPoleId(nextPole);
                        const nextSkus = (catalog?.skus ?? []).filter((s) => !nextPole || s.poleId === nextPole);
                        setSkuId(nextSkus[0]?.id ?? '');
                      }}
                    >
                      {poleChoices.map((p) => (
                        <option key={p.id} value={p.id}>
                          {p.name} ({p.innerCapacity}/inner, {p.outerCapacity}/outer)
                        </option>
                      ))}
                    </select>
                  </label>
                  <label className="login-field">
                    <span className="login-label">Model / SKU</span>
                    <select className="login-input" value={skuId} onChange={(event) => setSkuId(event.target.value)}>
                      {skuChoices.map((item) => (
                        <option key={item.id} value={item.id}>{item.name}</option>
                      ))}
                    </select>
                  </label>
                </div>

                <div className="eyebrow" style={{ marginTop: 14 }}>WORK ORDER HARI INI</div>
                <p className="helper" style={{ margin: '4px 0 8px' }}>
                  Web 1 tidak bisa mengecek serial Web 2. Jika material dan tanggalnya sama tetapi produknya berbeda,
                  isi Nomor Urut Awal yang berbeda agar serial PLN tidak kembar.
                </p>
                {drafts.map((draft, index) => {
                  const qtyNum = Number.parseInt(draft.targetQty, 10) || 0;
                  const startNum = startNumbers(drafts)[index];
                  const lastNum = startNum === null ? 0 : startNum + qtyNum - 1;
                  const innerBoxes = qtyNum > 0 ? Math.ceil(qtyNum / modalInnerCap) : 0;
                  const outerBoxes = innerBoxes > 0 ? Math.ceil(innerBoxes / modalOuterCap) : 0;
                  const remInner = qtyNum % modalInnerCap;
                  const remOuter = innerBoxes % modalOuterCap;
                  const prefixPreview = buildPlnPrefixPreview(selectedSku?.plnCode, draft.productionDate);
                  return (
                  <div className="login-grid-2 wo-row" key={draft.key}>
                    <label className="login-field">
                      <span className="login-label">Nomor WO</span>
                      <input className="login-input mono" value={draft.number}
                        onChange={(event) => updateDraft(draft.key, { number: event.target.value.toUpperCase() })}
                        placeholder="WO-2026-05" />
                    </label>
                    <label className="login-field">
                      <span className="login-label">Klien</span>
                      <input className="login-input" value={draft.client}
                        onChange={(event) => updateDraft(draft.key, { client: event.target.value })} />
                    </label>
                    <label className="login-field">
                      <span className="login-label">Tanggal Produksi</span>
                      <input className="login-input" type="date" value={draft.productionDate}
                        onChange={(event) => updateDraft(draft.key, { productionDate: event.target.value })} />
                    </label>
                    <label className="login-field">
                      <span className="login-label">Batch PLN (otomatis)</span>
                      <input className="login-input mono" value={plnBatch(draft.productionDate)} readOnly tabIndex={-1} />
                    </label>
                    <label className="login-field">
                      <span className="login-label">Target Pcs</span>
                      <input className="login-input" type="number" min={1} max={9999} value={draft.targetQty}
                        onChange={(event) => updateDraft(draft.key, { targetQty: event.target.value })} />
                    </label>
                    <label className="login-field">
                      <span className="login-label">Nomor Urut Awal</span>
                      <input className="login-input mono" value={draft.startSeqText}
                        onChange={(event) => updateDraft(draft.key, { startSeqText: event.target.value })}
                        placeholder={formatStart(startNum)} />
                    </label>
                    {innerBoxes > 0 ? (
                      <div className="helper" style={{ gridColumn: '1 / -1' }}>
                        Otomatis generate: <b>{formatNumber(qtyNum)}</b> ID Internal •{' '}
                        <b>{formatNumber(innerBoxes)}</b> Inner Box ({modalInnerCap}/box{remInner > 0 ? `, box akhir ${remInner} pcs` : ''}) •{' '}
                        <b>{formatNumber(outerBoxes)}</b> Outer Box ({modalOuterCap}/outer{remOuter > 0 ? `, outer akhir ${remOuter} inner` : ''}).
                        {prefixPreview && startNum !== null ? (
                          <>
                            <br />
                            SN PLN: <span className="mono">{formatSnPreview(prefixPreview, startNum, SEQ_DIGITS)}</span> s/d{' '}
                            <span className="mono">{formatSnPreview(prefixPreview, lastNum, SEQ_DIGITS)}</span>
                            {lastNum > 9999 ? <b> Nomor urut melewati 9999. Kurangi target atau ganti tanggal produksi.</b> : null}
                          </>
                        ) : null}
                        {!prefixPreview ? <><br /><b>SKU ini belum punya kode material PLN, jadi serial PLN tidak bisa dibuat otomatis.</b></> : null}
                      </div>
                    ) : null}
                    <div style={{ gridColumn: '1 / -1', display: 'flex', gap: 12, alignItems: 'center' }}>
                      <label className="login-remember" style={{ margin: 0 }}>
                        <input type="radio" name="active-wo" checked={activeKey === draft.key}
                          onChange={() => setActiveKey(draft.key)} />
                        Jadikan WO aktif
                      </label>
                      {drafts.length > 1 ? (
                        <button type="button" className="link"
                          onClick={() => setDrafts((items) => items.filter((item) => item.key !== draft.key))}>
                          Hapus baris
                        </button>
                      ) : null}
                    </div>
                  </div>
                  );
                })}

                <button type="button" className="hero-button ghost"
                  style={{ borderColor: '#cbd5e1', color: '#161b41', marginTop: 4 }}
                  onClick={() => {
                    const key = Math.max(...drafts.map((item) => item.key)) + 1;
                    const last = drafts[drafts.length - 1];
                    setDrafts((items) => [...items, emptyDraft(key, last?.targetQty, last?.productionDate)]);
                  }}>
                  <b aria-hidden="true" style={{ marginRight: 6 }}>+</b> Tambah WO
                </button>

                <div className="form-actions" style={{ marginTop: 16 }}>
                  <button type="button" className="btn-primary" onClick={() => void startProduction()} disabled={busy}>
                    {busy ? 'MEMULAI…' : 'Mulai sesi produksi'}
                  </button>
                  <button type="button" className="hero-button ghost" style={{ borderColor: '#cbd5e1', color: '#161b41' }}
                    onClick={() => setModalOpen(false)} disabled={busy}>
                    Batal
                  </button>
                </div>
              </>
            )}
          </div>
        </div>
      ) : null}
    </section>
  );
}
