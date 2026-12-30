'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import type {
  DataTableColumn,
  GenerateBatchResult,
  LabelBatchDetail,
  LabelBatchInfo,
  LabelNamespace,
  LabelNamespaceStock,
  LabelSequenceState,
  LabelStockSummary,
  NgLabelInfo,
  PagedResponse,
  PrintJobInfo,
  PrintJobResult,
} from '@/types';
import type { Tone } from '@/components/ui/SharedUi';
import { cn } from '@/lib/cn';
import { formatWibDateTime } from '@/lib/datetime';
import { downloadTextFile } from '@/lib/download';
import { formatNumber } from '@/lib/formatters';
import { scanInputProps } from '@/lib/scanInput';
import { DataTable } from '@/components/ui/DataTable';
import { Icon } from '@/components/ui/Icon';
import { EmptyState, KpiCard, Notice, PageHeader, Panel, StatusBadge } from '@/components/ui/SharedUi';
import { ScanCodePreview } from './ScanCodePreview';

type TabKey = 'generate' | 'batches' | 'print' | 'verify';

interface LabelStockWorkspaceProps {
  initialSummary: LabelStockSummary;
  initialNamespace?: LabelNamespace;
  /** Hak print.manage dari backend; layar tetap memanggil API agar penolakan terjadi di server. */
  canManage: boolean;
  title?: string;
}

interface BatchFilters {
  search: string;
  from: string;
  to: string;
}

interface JobFilters {
  batchId: string;
  status: string;
  from: string;
  to: string;
}

interface NamespaceMeta {
  key: LabelNamespace;
  label: string;
  shortLabel: string;
  eyebrow: string;
  subtitle: string;
  sampleId: string;
  samplePayload: string;
  sampleBatch: string;
  boundColumnLabel: string;
  boundKpiLabel: string;
  boundKpiMeta: string;
  notePlaceholder: string;
  regexHint: string;
}

const NAMESPACE_ORDER: LabelNamespace[] = ['INT', 'INNER', 'OUTER'];

const NAMESPACE_META: Record<LabelNamespace, NamespaceMeta> = {
  INT: {
    key: 'INT',
    label: 'ID Internal',
    shortLabel: 'Internal',
    eyebrow: 'TRACEABILITY • STOK ID INTERNAL UNIT',
    subtitle: 'Stiker QR ID Internal unit (dipakai dari station pertama hingga Pairing ID & SN)',
    sampleId: 'INT-000001',
    samplePayload: 'INT:000001',
    sampleBatch: 'LB-INT-000001',
    boundColumnLabel: 'Terikat serial PLN',
    boundKpiLabel: 'Terikat unit',
    boundKpiMeta: 'Dipakai pada Station / Pairing',
    notePlaceholder: 'mis. stok awal ID Internal, maks. 200 karakter',
    regexHint: '^INT:\\d{6,}$',
  },
  INNER: {
    key: 'INNER',
    label: 'Label Inner Box',
    shortLabel: 'Inner',
    eyebrow: 'TRACEABILITY • STOK LABEL QR INNER BOX',
    subtitle: 'QR kemasan inner box terpisah (sinkron otomatis dengan Packing Inner)',
    sampleId: 'INNER-000001',
    samplePayload: 'INNER:1P:000001',
    sampleBatch: 'LB-INNER-000001',
    boundColumnLabel: 'Terikat WO / Outer',
    boundKpiLabel: 'Terpakai Inner',
    boundKpiMeta: 'Terikat box pada Packing Inner',
    notePlaceholder: 'mis. stok label inner box, maks. 200 karakter',
    regexHint: '^INNER:(1P|3P):\\d{6,}$',
  },
  OUTER: {
    key: 'OUTER',
    label: 'Label Outer Box',
    shortLabel: 'Outer',
    eyebrow: 'TRACEABILITY • STOK LABEL QR OUTER BOX',
    subtitle: 'QR kemasan outer box terpisah (sinkron otomatis dengan Packing Outer)',
    sampleId: 'OUTER-000001',
    samplePayload: 'OUTER:1P:000001',
    sampleBatch: 'LB-OUTER-000001',
    boundColumnLabel: 'Terikat WO',
    boundKpiLabel: 'Terpakai Outer',
    boundKpiMeta: 'Terikat karton pada Packing Outer',
    notePlaceholder: 'mis. stok label outer box, maks. 200 karakter',
    regexHint: '^OUTER:(1P|3P):\\d{6,}$',
  },
};

const TABS: Array<{ key: TabKey; label: string; hint: string }> = [
  { key: 'generate', label: 'Generate ID', hint: 'Alokasi nomor batch dari sequence database per kategori' },
  { key: 'batches', label: 'Batch & stok', hint: 'Daftar batch, rincian ID, dan stok terpisah per kategori' },
  { key: 'print', label: 'Cetak & riwayat', hint: 'Ekspor CSV NiceLabel dan catat hasil cetak fisik' },
  { key: 'verify', label: 'Verifikasi scan', hint: 'Bukti cetak balik: payload hasil scan → record label' },
];

const PAGE_SIZE = 25;

const JOB_STATUS_OPTIONS: Array<{ value: string; label: string }> = [
  { value: '', label: 'Semua status' },
  { value: 'EXPORTED', label: 'Menunggu pencatatan hasil' },
  { value: 'CONFIRMED', label: 'Terkonfirmasi' },
  { value: 'UNKNOWN', label: 'Tidak pasti' },
  { value: 'FAILED', label: 'Gagal' },
];

const CONFIRM_STATUS_OPTIONS: Array<{ value: string; label: string }> = [
  { value: 'CONFIRMED', label: 'CONFIRMED — hasil cetak sah dan terbaca' },
  { value: 'UNKNOWN', label: 'UNKNOWN — tidak pasti, perlu cetak ulang' },
  { value: 'FAILED', label: 'FAILED — cetak gagal, label tidak dipakai' },
];

async function readError(response: Response, fallback: string): Promise<string> {
  try {
    const payload = (await response.json()) as { error?: string };
    return payload.error ?? fallback;
  } catch {
    return fallback;
  }
}

function makeIdempotencyKey(prefix: string): string {
  const random =
    globalThis.crypto?.randomUUID?.() ?? `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  return `${prefix}-${random}`.toUpperCase().slice(0, 120);
}

function jobTone(status: string): Tone {
  if (status === 'CONFIRMED') return 'ok';
  if (status === 'FAILED') return 'ng';
  if (status === 'UNKNOWN') return 'rework';
  return 'neutral';
}

function labelTone(status: string): Tone {
  if (status === 'AVAILABLE') return 'ok';
  if (status === 'BOUND') return 'info';
  return 'ng';
}

function countChip(label: string, count: number): string {
  return `${label} ${formatNumber(count)}`;
}

/**
 * Layar "Generate ID" — sistem generate, batch, dan stok terpisah untuk:
 * 1) Label NG (NG:000001)
 * 2) Label Inner Box (INNER:000001) — sinkron dengan Packing Inner
 * 3) Label Outer Box (OUTER:000001) — sinkron dengan Packing Outer
 */
export function LabelStockWorkspace({
  initialSummary,
  initialNamespace = 'INT',
  canManage,
  title = 'Generate ID',
}: LabelStockWorkspaceProps) {
  const [activeNs, setActiveNs] = useState<LabelNamespace>(initialNamespace);
  const [tab, setTab] = useState<TabKey>(canManage ? 'generate' : 'batches');
  const [summary, setSummary] = useState<LabelStockSummary>(initialSummary);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState(false);

  const [quantity, setQuantity] = useState('50');
  const [productionDate, setProductionDate] = useState('');
  const [batchCode, setBatchCode] = useState('');
  const [note, setNote] = useState('');
  const [pole, setPole] = useState<'1P' | '3P'>('1P');
  const [idempotencyKey, setIdempotencyKey] = useState(() => makeIdempotencyKey(`GEN-${initialNamespace}`));
  const pendingPrint = useRef<{ signature: string; key: string } | null>(null);
  const [generated, setGenerated] = useState<GenerateBatchResult | null>(null);

  const [batchFilters, setBatchFilters] = useState<BatchFilters>({ search: '', from: '', to: '' });
  const [batches, setBatches] = useState<PagedResponse<LabelBatchInfo> | null>(null);
  const [batchPage, setBatchPage] = useState(1);
  const [batchBusy, setBatchBusy] = useState(false);
  const [detail, setDetail] = useState<LabelBatchDetail | null>(null);
  const [detailBusy, setDetailBusy] = useState(false);
  const [selected, setSelected] = useState<string[]>([]);

  const [jobFilters, setJobFilters] = useState<JobFilters>({ batchId: '', status: '', from: '', to: '' });
  const [jobs, setJobs] = useState<PagedResponse<PrintJobInfo> | null>(null);
  const [jobPage, setJobPage] = useState(1);
  const [jobBusy, setJobBusy] = useState(false);
  const [activeJob, setActiveJob] = useState<PrintJobInfo | null>(null);
  const [confirmStatus, setConfirmStatus] = useState('CONFIRMED');
  const [confirmCount, setConfirmCount] = useState('');
  const [confirmNote, setConfirmNote] = useState('');

  const [reconcileSeq, setReconcileSeq] = useState('');
  const [reconcileNote, setReconcileNote] = useState('');

  const [scanValue, setScanValue] = useState('');
  const verifyInput = useRef<HTMLInputElement>(null);
  const [resolved, setResolved] = useState<NgLabelInfo | null>(null);
  const [scanError, setScanError] = useState('');
  const [previewUrl, setPreviewUrl] = useState<string | null>(null);

  const nsMeta = NAMESPACE_META[activeNs];

  useEffect(() => {
    if (tab === 'verify') verifyInput.current?.focus();
  }, [tab, activeNs]);

  const refreshSummary = useCallback(async (ns: LabelNamespace): Promise<void> => {
    try {
      const query = new URLSearchParams({ namespace: ns });
      const response = await fetch(`/api/v1/labels?${query.toString()}`, { cache: 'no-store' });
      if (response.ok) setSummary((await response.json()) as LabelStockSummary);
    } catch {
      // Server label sedang mati: ringkasan terakhir tetap ditampilkan.
    }
  }, []);

  const loadBatches = useCallback(async (ns: LabelNamespace, page: number, filters: BatchFilters): Promise<void> => {
    setBatchBusy(true);
    try {
      const query = new URLSearchParams({
        namespace: ns,
        search: filters.search,
        from: filters.from,
        to: filters.to,
        page: String(page),
        pageSize: String(PAGE_SIZE),
      });
      const response = await fetch(`/api/v1/labels/batches?${query.toString()}`, { cache: 'no-store' });
      if (!response.ok) {
        setError(await readError(response, 'Daftar batch gagal dimuat.'));
        return;
      }
      setBatches((await response.json()) as PagedResponse<LabelBatchInfo>);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setBatchBusy(false);
    }
  }, []);

  const loadJobs = useCallback(async (ns: LabelNamespace, page: number, filters: JobFilters): Promise<void> => {
    setJobBusy(true);
    try {
      const query = new URLSearchParams({
        namespace: ns,
        batchId: filters.batchId,
        status: filters.status,
        from: filters.from,
        to: filters.to,
        page: String(page),
        pageSize: String(PAGE_SIZE),
      });
      const response = await fetch(`/api/v1/labels/print-jobs?${query.toString()}`, { cache: 'no-store' });
      if (!response.ok) {
        setError(await readError(response, 'Riwayat cetak gagal dimuat.'));
        return;
      }
      setJobs((await response.json()) as PagedResponse<PrintJobInfo>);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setJobBusy(false);
    }
  }, []);

  const openBatch = useCallback(async (batchId: string): Promise<void> => {
    setDetailBusy(true);
    try {
      const response = await fetch(`/api/v1/labels/batches/${encodeURIComponent(batchId)}`, { cache: 'no-store' });
      if (!response.ok) {
        setError(await readError(response, `Rincian batch ${batchId} gagal dimuat.`));
        return;
      }
      const payload = (await response.json()) as LabelBatchDetail;
      setDetail(payload);
      // Muat ulang batch yang sama tidak boleh menghapus centang: centang kosong berarti seluruh batch.
      const known = new Set(payload.labels.map((label) => label.id));
      setSelected((current) => current.filter((id) => known.has(id)));
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setDetailBusy(false);
    }
  }, []);

  useEffect(() => {
    if (!detail) return undefined;
    const handleKeyDown = (event: KeyboardEvent): void => {
      if (event.key !== 'Escape') return;
      setDetail(null);
      setSelected([]);
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [detail]);

  useEffect(() => {
    const emptyBatch = { search: '', from: '', to: '' };
    const emptyJob = { batchId: '', status: '', from: '', to: '' };
    setBatchFilters(emptyBatch);
    setJobFilters(emptyJob);
    setBatchPage(1);
    setJobPage(1);
    void refreshSummary(activeNs);
    void loadBatches(activeNs, 1, emptyBatch);
    void loadJobs(activeNs, 1, emptyJob);
  }, [activeNs, loadBatches, loadJobs, refreshSummary]);

  const switchNamespace = (nextNs: LabelNamespace): void => {
    if (nextNs === activeNs) return;
    setActiveNs(nextNs);
    setError('');
    setNotice('');
    setNote('');
    setIdempotencyKey(makeIdempotencyKey(`GEN-${nextNs}`));
    setGenerated(null);
    setDetail(null);
    setSelected([]);
    setActiveJob(null);
    setScanValue('');
    setResolved(null);
    setScanError('');
    setReconcileSeq('');
    setReconcileNote('');
  };

  // -------------------------------------------------------------------------
  // Tindakan
  // -------------------------------------------------------------------------

  const submitGenerate = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const response = await fetch('/api/v1/labels/batches', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          namespace: activeNs,
          quantity: Number.parseInt(quantity, 10),
          ...(activeNs === 'INT' ? {} : { pole }),
          ...(productionDate ? { productionDate } : {}),
          ...(batchCode.trim() ? { batchCode: batchCode.trim().toUpperCase() } : {}),
          note,
          idempotencyKey,
        }),
      });
      if (!response.ok) {
        setError(await readError(response, `Generate batch ${nsMeta.label} ditolak.`));
        return;
      }
      const result = (await response.json()) as GenerateBatchResult;
      setGenerated(result);
      setSummary((current) => ({ ...current, sequence: result.sequence }));
      const first = result.labels[0]?.id ?? result.batch.id;
      const last = result.labels[result.labels.length - 1]?.id ?? result.batch.id;
      setNotice(
        result.reused
          ? `Permintaan ulang dengan kunci sama mengembalikan batch ${result.batch.id} — tanpa batch tambahan.`
          : `Batch ${nsMeta.label} ${result.batch.id} diterbitkan: ${formatNumber(result.batch.quantity)} ID (${first} … ${last}).`,
      );
      if (!result.reused) setIdempotencyKey(makeIdempotencyKey(`GEN-${activeNs}`));
      await Promise.all([refreshSummary(activeNs), loadBatches(activeNs, batchPage, batchFilters)]);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setBusy(false);
    }
  };

  const submitReconcile = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const response = await fetch('/api/v1/labels/sequence/reconcile', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          namespace: activeNs,
          observedMaxSeq: reconcileSeq.trim() === '' ? null : Number.parseInt(reconcileSeq, 10),
          note: reconcileNote,
        }),
      });
      if (!response.ok) {
        setError(await readError(response, 'Rekonsiliasi sequence ditolak.'));
        return;
      }
      const state = (await response.json()) as LabelSequenceState;
      setSummary((current) => ({ ...current, sequence: state }));
      setNotice(
        state.consistent
          ? `Sequence ${activeNs} aman: nilai berikutnya ${formatNumber(state.nextValue)} (batas tertinggi ${formatNumber(state.highWaterSeq)}).`
          : `Rekonsiliasi ${activeNs} dicatat, tetapi sequence belum konsisten.`,
      );
      setReconcileSeq('');
      await refreshSummary(activeNs);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setBusy(false);
    }
  };

  const closeDetail = (): void => {
    setDetail(null);
    setSelected([]);
    setError('');
    setNotice('');
  };

  const toggleLabel = (labelId: string): void => {
    setSelected((current) =>
      current.includes(labelId) ? current.filter((item) => item !== labelId) : [...current, labelId],
    );
  };

  const createJob = async (batchId: string, labelIds: string[], channel = 'NICELABEL_CSV'): Promise<void> => {
    const signature = JSON.stringify([batchId, channel, [...labelIds].sort()]);
    if (pendingPrint.current?.signature !== signature) {
      pendingPrint.current = { signature, key: makeIdempotencyKey('PRT') };
    }
    const requestKey = pendingPrint.current.key;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const response = await fetch('/api/v1/labels/print-jobs', {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({
          batchId,
          labelIds,
          channel,
          note: labelIds.length === 0 ? 'Seluruh batch' : `Subset ${labelIds.length} label`,
          idempotencyKey: requestKey,
        }),
      });
      if (!response.ok) {
        setError(await readError(response, 'Job cetak gagal dibuat.'));
        return;
      }
      const result = (await response.json()) as PrintJobResult;
      pendingPrint.current = null;
      if (result.exportCsv && result.exportFilename) {
        downloadTextFile(result.exportFilename, result.exportCsv, 'text/csv;charset=utf-8');
      }
      setActiveJob(result.job);
      setConfirmStatus('CONFIRMED');
      setConfirmCount('');
      setConfirmNote('');
      setNotice(
        channel === 'DIRECT_PRINTER'
          ? result.reused
            ? `Batch ini sudah ada di antrean Argox (Job ${result.job.id.slice(0, 8)}). ` +
              'Akan otomatis dicetak saat gulungan yang sesuai aktif.'
            : `${formatNumber(result.job.quantity)} label masuk antrean Argox (Job ${result.job.id.slice(0, 8)}). ` +
              'Printer di PC operator akan mencetak otomatis sesuai gulungan aktif.'
          : `Job ${result.job.kind === 'REPRINT' ? 'cetak ulang' : 'cetak pertama'} ${result.job.quantity} label dibuat`
            + `${result.exportFilename ? ` dan ${result.exportFilename} diunduh` : ''}. `
            + 'Catat hasil cetak fisik setelah keluar dari NiceLabel.',
      );
      await Promise.all([
        refreshSummary(activeNs),
        loadJobs(activeNs, jobPage, jobFilters),
        openBatch(batchId),
      ]);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setBusy(false);
    }
  };

  /** Kirim label tercentang (atau seluruh batch bila tanpa centang) ke antrean aplikasi Argox. */
  const sendToArgox = async (batch: LabelBatchInfo, labelIds: string[]): Promise<void> => {
    const wholeBatch = labelIds.length === 0 || labelIds.length === batch.quantity;
    if (wholeBatch && !window.confirm(
      `Cetak SELURUH batch ${batch.id} (${formatNumber(batch.quantity)} label)?\n\n`
      + 'Untuk mencetak sebagian, pilih Batal lalu centang label yang diinginkan.',
    )) return;

    if (!wholeBatch) {
      // Job satu batch penuh yang masih menunggu akan ikut tercetak; tawarkan pembatalan lebih dulu.
      setBusy(true);
      setError('');
      setNotice('');
      try {
        const response = await fetch('/api/v1/labels/usb-queue', { cache: 'no-store' });
        if (!response.ok) {
          setError(await readError(response, 'Antrean Argox gagal diperiksa. Label belum dikirim.'));
          return;
        }
        const queue = (await response.json()) as { jobs: Array<{ jobId: string; batchId: string; quantity: number }> };
        const waiting = queue.jobs.filter((job) => job.batchId === batch.id && job.quantity === batch.quantity);
        if (waiting.length > 0) {
          const total = waiting.reduce((sum, job) => sum + job.quantity, 0);
          if (!window.confirm(
            `Cetak SELURUH batch ini (${formatNumber(total)} label) masih menunggu di antrean Argox.\n\n`
            + `OK: batalkan antrean itu, lalu cetak hanya ${labelIds.length} label terpilih.\n`
            + 'Batal: tidak ada yang dikirim atau diubah.',
          )) return;
          for (const job of waiting) {
            const cancelled = await fetch(`/api/v1/labels/print-jobs/${encodeURIComponent(job.jobId)}/usb/cancel`, {
              method: 'POST',
              headers: { 'content-type': 'application/json' },
              body: '{}',
            });
            if (!cancelled.ok) {
              setError(`${await readError(cancelled, 'Job lama gagal dibatalkan.')} Label terpilih belum dikirim.`);
              return;
            }
          }
        }
      } catch {
        setError('Tidak dapat menghubungi server label. Label belum dikirim.');
        return;
      } finally {
        setBusy(false);
      }
    }
    await createJob(batch.id, wholeBatch ? [] : labelIds, 'DIRECT_PRINTER');
  };

  const submitConfirm = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    if (!activeJob) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const response = await fetch(
        `/api/v1/labels/print-jobs/${encodeURIComponent(activeJob.id)}/confirm`,
        {
          method: 'POST',
          headers: { 'content-type': 'application/json' },
          body: JSON.stringify({
            status: confirmStatus,
            printedCount: confirmCount.trim() === '' ? null : Number.parseInt(confirmCount, 10),
            note: confirmNote,
            results: [],
          }),
        },
      );
      if (!response.ok) {
        setError(await readError(response, 'Pencatatan hasil cetak ditolak.'));
        return;
      }
      const job = (await response.json()) as PrintJobInfo;
      setActiveJob(job);
      setNotice(
        job.status === 'CONFIRMED'
          ? `Hasil cetak dicatat: ${formatNumber(job.confirmedCount ?? job.quantity)} label terhitung tercetak.`
          : `Job ditandai ${job.status}; jumlah tercetak tidak bertambah. Buat job cetak ulang bila perlu.`,
      );
      await Promise.all([
        refreshSummary(activeNs),
        loadJobs(activeNs, jobPage, jobFilters),
        detail ? openBatch(detail.batch.id) : Promise.resolve(),
      ]);
    } catch {
      setError('Tidak dapat menghubungi server label.');
    } finally {
      setBusy(false);
    }
  };

  const readUsbStatus = async (jobId: string): Promise<void> => {
    try {
      const response = await fetch(`/api/v1/labels/print-jobs/${encodeURIComponent(jobId)}/usb`);
      if (!response.ok) throw new Error(await readError(response, 'Status USB gagal dimuat.'));
      const { state } = (await response.json()) as { state: string };
      const messages: Record<string, string> = {
        PENDING: 'Job belum dikirim. Jalankan komponen cetak Windows menggunakan ID job.',
        CLAIMED: 'Job sudah diambil. Periksa antrean Windows sebelum membuat job cetak ulang.',
        SPOOLED: 'Job diterima spooler. Cocokkan hasil cetak fisik sebelum konfirmasi.',
        FAILED: 'Job gagal. Periksa antrean dan driver printer.',
        UNKNOWN: 'Hasil belum pasti. Periksa antrean dan label fisik sebelum cetak ulang.',
      };
      setNotice(messages[state] ?? state);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Status USB gagal dimuat.');
    }
  };

  const submitVerify = async (event: FormEvent<HTMLFormElement>): Promise<void> => {
    event.preventDefault();
    if (busy) return;
    verifyInput.current?.select();
    setBusy(true);
    setScanError('');
    setResolved(null);
    try {
      const query = new URLSearchParams({ value: scanValue, namespace: activeNs });
      const response = await fetch(`/api/v1/labels/resolve?${query.toString()}`, { cache: 'no-store' });
      if (!response.ok) {
        setScanError(await readError(response, `Payload bukan ${nsMeta.label} atau belum diterbitkan.`));
        return;
      }
      setResolved((await response.json()) as NgLabelInfo);
    } catch {
      setScanError('Tidak dapat menghubungi server label.');
    } finally {
      setBusy(false);
    }
  };

  const pickJob = (job: PrintJobInfo): void => {
    setDetail(null);
    setActiveJob(job);
    setConfirmStatus('CONFIRMED');
    setConfirmCount('');
    setConfirmNote('');
    setError('');
    setNotice('');
    setTab('print');
  };

  // -------------------------------------------------------------------------
  // Kolom tabel
  // -------------------------------------------------------------------------

  const batchColumns: DataTableColumn<LabelBatchInfo>[] = [
    {
      key: 'id',
      label: 'Batch',
      defaultWidth: 152,
      render: (row) => (
        <button
          type="button"
          className="mono"
          style={{ fontWeight: 600 }}
          onClick={(event) => {
            event.stopPropagation();
            void openBatch(row.id);
          }}
        >
          {row.id}
        </button>
      ),
    },
    {
      key: 'namespace',
      label: 'Kategori',
      defaultWidth: 92,
      render: (row) => <StatusBadge tone="neutral">{row.namespace}</StatusBadge>,
    },
    {
      key: 'quantity',
      label: 'Jumlah',
      align: 'right',
      defaultWidth: 82,
      render: (row) => formatNumber(row.quantity),
    },
    {
      key: 'firstSeq',
      label: 'Batch & Rentang ID',
      defaultWidth: 260,
      render: (row) => (
        <span className="mono">
          {row.productionDate && row.batchCode
            ? `${row.productionDate} • ${row.batchCode} (${formatNumber(row.quantity)} ID)`
            : `${row.namespace}-${String(row.firstSeq).padStart(6, '0')} … ${row.namespace}-${String(row.lastSeq).padStart(6, '0')}`}
          {row.poleCode ? <> <StatusBadge tone="info">{row.poleCode}</StatusBadge></> : null}
          {row.workOrderNumber ? <> <StatusBadge tone="neutral">{row.workOrderNumber}</StatusBadge></> : null}
        </span>
      ),
    },
    {
      key: 'availableCount',
      label: 'Stok',
      align: 'right',
      defaultWidth: 76,
      render: (row) => formatNumber(row.availableCount),
    },
    { key: 'boundCount', label: 'Terpakai', align: 'right', defaultWidth: 88 },
    { key: 'printJobCount', label: 'Job', align: 'right', defaultWidth: 68 },
    { key: 'confirmedPrintCount', label: 'Tercetak', align: 'right', defaultWidth: 92 },
    { key: 'createdByName', label: 'Dibuat oleh', defaultWidth: 150 },
    {
      key: 'createdAtUtc',
      label: 'Waktu (WIB)',
      defaultWidth: 150,
      render: (row) => formatWibDateTime(row.createdAtUtc),
    },
    { key: 'note', label: 'Catatan', defaultWidth: 190 },
  ];

  const labelColumns: DataTableColumn<NgLabelInfo>[] = [
    {
      key: 'pick',
      label: '',
      align: 'center',
      defaultWidth: 44,
      render: (row) => (
        <input
          type="checkbox"
          checked={selected.includes(row.id)}
          onChange={() => toggleLabel(row.id)}
          aria-label={`Pilih ${row.id}`}
          disabled={!canManage}
        />
      ),
    },
    { key: 'id', label: 'ID label', defaultWidth: 142 },
    {
      key: 'payload',
      label: 'Payload QR',
      defaultWidth: 185,
      render: (row) => (
        <button
          type="button"
          className="link-button"
          onClick={() => setPreviewUrl(`/labels/preview?label=${encodeURIComponent(row.id)}&embed=1`)}
          aria-label={`Lihat QR ${row.id}`}
        >
          {row.payload} · Lihat QR
        </button>
      ),
    },
    {
      key: 'status',
      label: 'Status',
      defaultWidth: 110,
      render: (row) => <StatusBadge tone={labelTone(row.status)}>{row.status}</StatusBadge>,
    },
    {
      key: 'boundSerial',
      label: nsMeta.boundColumnLabel,
      defaultWidth: 195,
      render: (row) => row.boundSerial ?? '—',
    },
    { key: 'printedCount', label: 'Kali tercetak', align: 'right', defaultWidth: 118 },
    {
      key: 'lastPrintedAtUtc',
      label: 'Cetak terakhir (WIB)',
      defaultWidth: 165,
      render: (row) => formatWibDateTime(row.lastPrintedAtUtc),
    },
  ];

  const jobColumns: DataTableColumn<PrintJobInfo>[] = [
    {
      key: 'requestedAtUtc',
      label: 'Waktu (WIB)',
      defaultWidth: 150,
      render: (row) => formatWibDateTime(row.requestedAtUtc),
    },
    {
      key: 'batchId',
      label: 'Batch',
      defaultWidth: 148,
      render: (row) => (
        <button type="button" className="mono" onClick={() => void openBatch(row.batchId)}>
          {row.batchId}
        </button>
      ),
    },
    {
      key: 'kind',
      label: 'Jenis',
      defaultWidth: 104,
      render: (row) => (
        <StatusBadge tone={row.kind === 'REPRINT' ? 'rework' : 'info'}>{row.kind}</StatusBadge>
      ),
    },
    { key: 'quantity', label: 'Label', align: 'right', defaultWidth: 76 },
    {
      key: 'status',
      label: 'Status',
      defaultWidth: 128,
      render: (row) => <StatusBadge tone={jobTone(row.status)}>{row.status}</StatusBadge>,
    },
    {
      key: 'confirmedCount',
      label: 'Tercatat',
      align: 'right',
      defaultWidth: 90,
      render: (row) => row.confirmedCount ?? '—',
    },
    { key: 'channel', label: 'Saluran', defaultWidth: 140, optional: true },
    { key: 'requestedByName', label: 'Operator', defaultWidth: 150 },
    {
      key: 'exportFilename',
      label: 'Berkas CSV',
      defaultWidth: 300,
      render: (row) => <span className="mono">{row.exportFilename ?? '—'}</span>,
    },
    {
      key: 'actions',
      label: 'Aksi',
      defaultWidth: 190,
      render: (row) => (
        <div className="panel-actions">
          <a
            href={`/api/v1/labels/print-jobs/${encodeURIComponent(row.id)}/export`}
            className="hero-button ghost"
            style={{ padding: '4px 10px', borderColor: '#cbd5e1', color: '#161b41' }}
          >
            <Icon name="download" size={13} /> CSV
          </a>
          <button type="button" onClick={() => pickJob(row)}>
            {row.status === 'CONFIRMED' ? 'Buka rincian' : 'Catat hasil'}
          </button>
        </div>
      ),
    },
  ];

  // -------------------------------------------------------------------------
  // Render
  // -------------------------------------------------------------------------

  const sequence = summary.sequence;
  const batchTotalPages = batches?.totalPages ?? 1;
  const jobTotalPages = jobs?.totalPages ?? 1;

  const nsLookup = new Map<LabelNamespace, LabelNamespaceStock>();
  for (const item of summary.namespaces ?? []) {
    nsLookup.set(item.namespace, item);
  }

  return (
    <>
      <PageHeader
        eyebrow={nsMeta.eyebrow}
        title={title}
        description={
          `${nsMeta.subtitle} — ${formatNumber(summary.availableStock)} stok tersedia dari `
          + `${formatNumber(summary.totalLabels)} ID ${activeNs} terbit.`
        }
        actions={
          <div className="panel-actions">
            <StatusBadge tone={sequence.consistent ? 'ok' : 'ng'}>
              Sequence {activeNs} {sequence.consistent ? 'AMAN' : 'PERLU REKONSILIASI'}
            </StatusBadge>
            <button
              type="button"
              onClick={() => void Promise.all([
                refreshSummary(activeNs),
                loadBatches(activeNs, batchPage, batchFilters),
                loadJobs(activeNs, jobPage, jobFilters),
              ])}
              disabled={batchBusy || jobBusy}
            >
              <Icon name="refresh" size={14} /> Muat ulang
            </button>
          </div>
        }
      />

      {/* Pemilih kategori terpisah: NG, INNER, dan OUTER dengan ringkasan stok masing-masing */}
      <div className="label-ns-grid" role="tablist" aria-label="Kategori stok dan generate ID">
        {NAMESPACE_ORDER.map((nsKey) => {
          const itemMeta = NAMESPACE_META[nsKey];
          const snap = nsLookup.get(nsKey);
          const isCurrent = activeNs === nsKey;
          const avail = isCurrent ? summary.availableStock : (snap?.availableStock ?? 0);
          const bound = isCurrent ? summary.boundStock : (snap?.boundStock ?? 0);
          const totalBatch = isCurrent ? summary.totalBatches : (snap?.totalBatches ?? 0);
          return (
            <button
              key={nsKey}
              type="button"
              role="tab"
              aria-selected={isCurrent}
              className={cn('label-ns-card', isCurrent && 'active')}
              onClick={() => switchNamespace(nsKey)}
            >
              <div className="label-ns-card-head">
                <strong>{itemMeta.label}</strong>
                <StatusBadge tone={isCurrent ? 'ok' : 'neutral'}>{nsKey}:</StatusBadge>
              </div>
              <span className="helper" style={{ margin: 0 }}>{itemMeta.subtitle}</span>
              <div className="label-ns-card-stats">
                <span>Stok: <b className="mono">{formatNumber(avail)}</b></span>
                <span>Terpakai: <b className="mono">{formatNumber(bound)}</b></span>
                <span>Batch: <b className="mono">{formatNumber(totalBatch)}</b></span>
              </div>
            </button>
          );
        })}
      </div>

      {error ? <div className="scan-alert error" role="alert">{error}</div> : null}
      {notice ? <div className="scan-alert ok" role="status">{notice}</div> : null}
      {!canManage ? (
        <Notice tone="rework">
          Akun login ini tidak memiliki hak <b>print.manage</b>, jadi generate batch, ekspor CSV, dan pencatatan
          hasil cetak ditolak server. Layar ini hanya menampilkan riwayat.
        </Notice>
      ) : null}
      {!sequence.consistent ? (
        <Notice tone="error">
          Catatan penerbitan {activeNs} mengenal ID lebih tinggi daripada sequence basis data
          (batas tertinggi {formatNumber(sequence.highWaterSeq)}, nilai berikutnya {formatNumber(sequence.nextValue)}).
          Generate ditolak sampai rekonsiliasi selesai — lihat tab Generate ID.
        </Notice>
      ) : null}

      <div className="seg-tabs" role="tablist" aria-label={`Bagian stok ${nsMeta.label}`}>
        {TABS.filter((item) => canManage || item.key !== 'generate').map((item) => (
          <button
            key={item.key}
            type="button"
            role="tab"
            aria-selected={tab === item.key}
            className={cn('seg-tab', tab === item.key && 'active')}
            title={item.hint}
            onClick={() => setTab(item.key)}
          >
            {item.label} ({nsMeta.shortLabel})
          </button>
        ))}
      </div>

      <div className="kpis" style={{ marginBottom: 18 }}>
        <KpiCard
          label={`Stok ${nsMeta.shortLabel} tersedia`}
          value={formatNumber(summary.availableStock)}
          meta={`ID ${activeNs} siap dipakai`}
          tone="ok"
          highlight
        />
        <KpiCard
          label={nsMeta.boundKpiLabel}
          value={formatNumber(summary.boundStock)}
          meta={nsMeta.boundKpiMeta}
          tone="info"
        />
        <KpiCard
          label={`Batch ${nsMeta.shortLabel} terbit`}
          value={formatNumber(summary.totalBatches)}
          meta={`${formatNumber(summary.totalLabels)} ID ${activeNs} total`}
        />
        <KpiCard
          label="Menunggu dicatat"
          value={formatNumber(summary.pendingConfirmationJobs)}
          meta={`Job cetak ${nsMeta.shortLabel} belum dikonfirmasi`}
          tone={summary.pendingConfirmationJobs > 0 ? 'rework' : 'neutral'}
        />
      </div>

      {tab === 'generate' ? (
        <section className="split-grid">
          <div className="stack">
            <Panel
              title={`Generate batch ID — ${nsMeta.label}`}
              actions={<StatusBadge tone="ok">namespace {activeNs}</StatusBadge>}
            >
              <p className="helper" style={{ marginTop: 0 }}>
                Sequence <b>{activeNs}</b> terpisah dari kategori lain (contoh ID: <code className="mono">{nsMeta.sampleId}</code>,
                payload QR: <code className="mono">{nsMeta.samplePayload}</code>, batch: <code className="mono">{nsMeta.sampleBatch}</code>).
                {activeNs !== 'INT'
                  ? ` Setiap ID ${activeNs} yang dipindai di halaman Packing ${nsMeta.shortLabel} otomatis berubah dari AVAILABLE menjadi BOUND.`
                  : ' Setiap ID Internal yang dipindai di station pertama otomatis berubah dari AVAILABLE menjadi BOUND.'}
              </p>
              <form onSubmit={submitGenerate} className="form-grid">
                {activeNs !== 'INT' ? (
                  <label style={{ gridColumn: '1 / -1' }}>
                    Jenis QR (pole)
                    <select
                      value={pole}
                      onChange={(event) => {
                        setPole(event.target.value as '1P' | '3P');
                        setIdempotencyKey(makeIdempotencyKey(`GEN-${activeNs}`));
                      }}
                    >
                      <option value="1P">1 Pole — {activeNs}:1P:000001</option>
                      <option value="3P">3 Pole — {activeNs}:3P:000001</option>
                    </select>
                    <span className="helper">
                      Pole tertanam di isi QR; Packing menolak QR pole yang tidak sesuai sesi produksi.
                      Dicetak penuh (template + QR) ke stiker{' '}
                      {activeNs === 'INNER'
                        ? 'Inner 75 × 75 mm, 1 per baris'
                        : 'Outer 50 × 130 mm berdiri, 2 per baris (desain diputar 90°)'}.
                    </span>
                  </label>
                ) : null}
                <label>
                  Jumlah label ({nsMeta.shortLabel})
                  <input
                    type="number"
                    min={1}
                    className="mono"
                    value={quantity}
                    onChange={(event) => setQuantity(event.target.value)}
                    required
                  />
                  <span className="helper">
                    Wajib lebih dari 0; batas per permintaan mengikuti Trace:Labels:MaxPerRequest.
                  </span>
                </label>
                <label>
                  Tanggal Produksi (opsional)
                  <input
                    type="date"
                    value={productionDate}
                    onChange={(event) => {
                      setProductionDate(event.target.value);
                      setIdempotencyKey(makeIdempotencyKey(`GEN-${activeNs}`));
                    }}
                  />
                </label>
                <label>
                  Kode Batch (opsional)
                  <input
                    className="mono"
                    value={batchCode}
                    onChange={(event) => {
                      setBatchCode(event.target.value.toUpperCase());
                      setIdempotencyKey(makeIdempotencyKey(`GEN-${activeNs}`));
                    }}
                    placeholder="B01 (otomatis jika kosong)"
                  />
                </label>
                <label>
                  Catatan batch
                  <input
                    value={note}
                    onChange={(event) => setNote(event.target.value)}
                    placeholder={nsMeta.notePlaceholder}
                  />
                </label>
                <label style={{ gridColumn: '1 / -1' }}>
                  Kunci idempotensi
                  <input
                    className="mono"
                    value={idempotencyKey}
                    onChange={(event) => setIdempotencyKey(event.target.value)}
                    required
                  />
                  <span className="helper">
                    Kunci yang sama + isi yang sama mengembalikan batch yang sama tanpa menerbitkan batch ganda.
                  </span>
                </label>
                <div className="form-actions" style={{ gridColumn: '1 / -1' }}>
                  <button type="submit" className="btn-primary" disabled={busy || !canManage}>
                    <Icon name="check" size={14} /> Generate batch {nsMeta.shortLabel}
                  </button>
                  <button
                    type="button"
                    onClick={() => setIdempotencyKey(makeIdempotencyKey(`GEN-${activeNs}`))}
                    disabled={busy}
                  >
                    Kunci baru
                  </button>
                </div>
              </form>
            </Panel>

            {generated ? (
              <Panel
                title={`Hasil permintaan — batch ${generated.batch.id}`}
                actions={
                  <div className="panel-actions">
                    <StatusBadge tone={generated.reused ? 'rework' : 'ok'}>
                      {generated.reused ? 'BATCH LAMA DIPAKAI KEMBALI' : 'BATCH BARU'}
                    </StatusBadge>
                    <button
                      type="button"
                      onClick={() => void openBatch(generated.batch.id)}
                    >
                      Lihat daftar ID (popup)
                    </button>
                  </div>
                }
              >
                <div className="table-wrap" style={{ maxHeight: 'none' }}>
                  <table className="erp-adjustable-grid">
                    <tbody>
                      <tr>
                        <th>Kategori</th>
                        <td><StatusBadge tone="neutral">{generated.batch.namespace}</StatusBadge></td>
                      </tr>
                      <tr>
                        <th>Rentang ID</th>
                        <td className="mono">
                          {generated.batch.namespace}-{String(generated.batch.firstSeq).padStart(6, '0')} …{' '}
                          {generated.batch.namespace}-{String(generated.batch.lastSeq).padStart(6, '0')}
                        </td>
                      </tr>
                      <tr>
                        <th>Payload pertama / terakhir</th>
                        <td className="mono">
                          {generated.labels[0]?.payload ?? '—'} / {generated.labels[generated.labels.length - 1]?.payload ?? '—'}
                        </td>
                      </tr>
                      <tr>
                        <th>Diterbitkan oleh</th>
                        <td>
                          {generated.batch.createdByName} • {formatWibDateTime(generated.batch.createdAtUtc)}
                        </td>
                      </tr>
                      <tr>
                        <th>Sequence {activeNs} berikutnya</th>
                        <td className="mono">{formatNumber(generated.sequence.nextValue)}</td>
                      </tr>
                    </tbody>
                  </table>
                </div>
              </Panel>
            ) : null}
          </div>

          <div className="stack">
            <Panel
              title={`Proteksi sequence ${activeNs} saat pemulihan backup`}
              actions={
                <StatusBadge tone={sequence.consistent ? 'ok' : 'ng'}>
                  {sequence.consistent ? 'KONSISTEN' : 'TERTINGGAL'}
                </StatusBadge>
              }
            >
              <div className="table-wrap" style={{ maxHeight: 'none' }}>
                <table className="erp-adjustable-grid">
                  <tbody>
                    <tr>
                      <th>Namespace aktif</th>
                      <td className="mono">{sequence.name}</td>
                    </tr>
                    <tr>
                      <th>Nilai berikutnya (DB)</th>
                      <td className="mono">{formatNumber(sequence.nextValue)}</td>
                    </tr>
                    <tr>
                      <th>ID tertinggi di stok {activeNs}</th>
                      <td className="mono">{formatNumber(sequence.maxLabelSeq)}</td>
                    </tr>
                    <tr>
                      <th>Batas di catatan penerbitan {activeNs}</th>
                      <td className="mono">{formatNumber(sequence.ledgerMaxSeq)}</td>
                    </tr>
                    <tr>
                      <th>Titik aman tertinggi</th>
                      <td className="mono">{formatNumber(sequence.highWaterSeq)}</td>
                    </tr>
                    <tr>
                      <th>Lokasi catatan penerbitan</th>
                      <td className="mono" style={{ wordBreak: 'break-all' }}>{sequence.ledgerPath}</td>
                    </tr>
                    {sequence.ledgerError ? (
                      <tr>
                        <th>Catatan penerbitan</th>
                        <td style={{ color: '#a30f2d' }}>{sequence.ledgerError}</td>
                      </tr>
                    ) : null}
                  </tbody>
                </table>
              </div>
              <form onSubmit={submitReconcile} className="form-grid" style={{ marginTop: 12 }}>
                <label>
                  ID {activeNs} tertinggi yang masih beredar (opsional)
                  <input
                    type="number"
                    min={1}
                    className="mono"
                    value={reconcileSeq}
                    onChange={(event) => setReconcileSeq(event.target.value)}
                    placeholder="kosongkan untuk memakai catatan penerbitan"
                  />
                </label>
                <label>
                  Dasar rekonsiliasi
                  <input
                    value={reconcileNote}
                    onChange={(event) => setReconcileNote(event.target.value)}
                    placeholder="mis. sinkronisasi stok fisik lantai produksi"
                  />
                </label>
                <div className="form-actions" style={{ gridColumn: '1 / -1' }}>
                  <button type="submit" className="btn-primary" disabled={busy || !canManage}>
                    <Icon name="shield" size={14} /> Rekonsiliasi sequence {activeNs}
                  </button>
                </div>
              </form>
            </Panel>
          </div>
        </section>
      ) : null}

      {tab === 'batches' ? (
        <div className="stack">
          <section className="filters">
            <form
              onSubmit={(event) => {
                event.preventDefault();
                setBatchPage(1);
                void loadBatches(activeNs, 1, batchFilters);
              }}
              style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'flex-end' }}
            >
              <label style={{ flex: '1 1 260px' }}>
                Cari batch / catatan ({nsMeta.shortLabel})
                <input
                  value={batchFilters.search}
                  onChange={(event) => setBatchFilters((current) => ({ ...current, search: event.target.value }))}
                  placeholder={`${nsMeta.sampleBatch} atau isi catatan`}
                  autoComplete="off"
                />
              </label>
              <label style={{ flex: '0 1 170px' }}>
                Generate dari (WIB)
                <input
                  type="date"
                  value={batchFilters.from}
                  onChange={(event) => setBatchFilters((current) => ({ ...current, from: event.target.value }))}
                />
              </label>
              <label style={{ flex: '0 1 170px' }}>
                Generate sampai (WIB)
                <input
                  type="date"
                  value={batchFilters.to}
                  onChange={(event) => setBatchFilters((current) => ({ ...current, to: event.target.value }))}
                />
              </label>
              <button type="submit" className="btn-primary" disabled={batchBusy}>
                <Icon name="search" size={14} /> Terapkan filter
              </button>
              <button
                type="button"
                disabled={batchBusy}
                onClick={() => {
                  const empty = { search: '', from: '', to: '' };
                  setBatchFilters(empty);
                  setBatchPage(1);
                  void loadBatches(activeNs, 1, empty);
                }}
              >
                Reset
              </button>
            </form>
          </section>

          <DataTable
            columns={batchColumns}
            rows={batches?.items ?? []}
            rowKey={(row) => row.id}
            storageKey={`label-batches-${activeNs}`}
            title={`Daftar batch & stok — ${nsMeta.label}`}
            onRowClick={(row) => void openBatch(row.id)}
            helper={
              detailBusy
                ? 'Memuat rincian batch…'
                : `${formatNumber(batches?.items.length ?? 0)} dari ${formatNumber(batches?.total ?? 0)} `
                  + `batch ${nsMeta.shortLabel} (klik baris untuk membuka popup daftar ID).`
            }
            pageSizeOptions={[25, 50, 100]}
            initialPageSize={25}
            toolbar={
              <div className="panel-actions">
                <span className="helper">
                  {batchBusy ? 'Memuat…' : `Halaman ${formatNumber(batchPage)} / ${formatNumber(batchTotalPages)}`}
                </span>
                <button
                  type="button"
                  disabled={batchBusy || batchPage <= 1}
                  onClick={() => {
                    const next = Math.max(1, batchPage - 1);
                    setBatchPage(next);
                    void loadBatches(activeNs, next, batchFilters);
                  }}
                >
                  Sebelumnya
                </button>
                <button
                  type="button"
                  disabled={batchBusy || batchPage >= batchTotalPages}
                  onClick={() => {
                    const next = Math.min(batchTotalPages, batchPage + 1);
                    setBatchPage(next);
                    void loadBatches(activeNs, next, batchFilters);
                  }}
                >
                  Berikutnya
                </button>
              </div>
            }
          />
          {(batches?.items.length ?? 0) === 0 && !batchBusy ? (
            <EmptyState>
              Belum ada batch untuk {nsMeta.label}. Gunakan tab Generate ID ({nsMeta.shortLabel}) untuk menerbitkan stok pertama.
            </EmptyState>
          ) : null}
        </div>
      ) : null}

      {tab === 'print' ? (
        <div className="stack">
          <section className="filters">
            <form
              onSubmit={(event) => {
                event.preventDefault();
                setJobPage(1);
                void loadJobs(activeNs, 1, jobFilters);
              }}
              style={{ display: 'flex', gap: 10, flexWrap: 'wrap', alignItems: 'flex-end' }}
            >
              <label style={{ flex: '0 1 210px' }}>
                Batch ({nsMeta.shortLabel})
                <input
                  className="mono"
                  value={jobFilters.batchId}
                  onChange={(event) => setJobFilters((current) => ({ ...current, batchId: event.target.value.toUpperCase() }))}
                  placeholder={nsMeta.sampleBatch}
                  autoComplete="off"
                />
              </label>
              <label style={{ flex: '0 1 230px' }}>
                Status job
                <select
                  value={jobFilters.status}
                  onChange={(event) => setJobFilters((current) => ({ ...current, status: event.target.value }))}
                >
                  {JOB_STATUS_OPTIONS.map((option) => (
                    <option key={option.value} value={option.value}>
                      {option.label}
                    </option>
                  ))}
                </select>
              </label>
              <label style={{ flex: '0 1 170px' }}>
                Tanggal dari (WIB)
                <input
                  type="date"
                  value={jobFilters.from}
                  onChange={(event) => setJobFilters((current) => ({ ...current, from: event.target.value }))}
                />
              </label>
              <label style={{ flex: '0 1 170px' }}>
                Tanggal sampai (WIB)
                <input
                  type="date"
                  value={jobFilters.to}
                  onChange={(event) => setJobFilters((current) => ({ ...current, to: event.target.value }))}
                />
              </label>
              <button type="submit" className="btn-primary" disabled={jobBusy}>
                <Icon name="search" size={14} /> Terapkan filter
              </button>
              <button
                type="button"
                disabled={jobBusy}
                onClick={() => {
                  const empty = { batchId: '', status: '', from: '', to: '' };
                  setJobFilters(empty);
                  setJobPage(1);
                  void loadJobs(activeNs, 1, empty);
                }}
              >
                Reset
              </button>
            </form>
            <p className="helper" style={{ marginTop: 8 }}>
              Ekspor CSV ke template NiceLabel tidak langsung menandai label tercetak; catat hasil cetak fisik di bawah.
            </p>
          </section>

          <DataTable
            columns={jobColumns}
            rows={jobs?.items ?? []}
            rowKey={(row) => row.id}
            storageKey={`label-print-jobs-${activeNs}`}
            title={`Riwayat job cetak — ${nsMeta.label}`}
            helper={`${formatNumber(jobs?.items.length ?? 0)} dari ${formatNumber(jobs?.total ?? 0)} job pada halaman ini.`}
            pageSizeOptions={[25, 50, 100]}
            initialPageSize={25}
            toolbar={
              <div className="panel-actions">
                <span className="helper">
                  {jobBusy ? 'Memuat…' : `Halaman ${formatNumber(jobPage)} / ${formatNumber(jobTotalPages)}`}
                </span>
                <button
                  type="button"
                  disabled={jobBusy || jobPage <= 1}
                  onClick={() => {
                    const next = Math.max(1, jobPage - 1);
                    setJobPage(next);
                    void loadJobs(activeNs, next, jobFilters);
                  }}
                >
                  Sebelumnya
                </button>
                <button
                  type="button"
                  disabled={jobBusy || jobPage >= jobTotalPages}
                  onClick={() => {
                    const next = Math.min(jobTotalPages, jobPage + 1);
                    setJobPage(next);
                    void loadJobs(activeNs, next, jobFilters);
                  }}
                >
                  Berikutnya
                </button>
              </div>
            }
          />
          {(jobs?.items.length ?? 0) === 0 && !jobBusy ? (
            <EmptyState>Belum ada job cetak untuk {nsMeta.label}.</EmptyState>
          ) : null}

          {activeJob ? (
            <Panel
              title={`Job ${activeJob.id.slice(0, 12)} — batch ${activeJob.batchId}`}
              actions={
                <div className="panel-actions">
                  <StatusBadge tone={activeJob.kind === 'REPRINT' ? 'rework' : 'info'}>{activeJob.kind}</StatusBadge>
                  <StatusBadge tone={jobTone(activeJob.status)}>{activeJob.status}</StatusBadge>
                  <span className="helper">{activeJob.quantity} label</span>
                </div>
              }
            >
              <p className="helper" style={{ marginTop: 0 }}>
                Diminta oleh {activeJob.requestedByName} • {formatWibDateTime(activeJob.requestedAtUtc)}
                {activeJob.confirmedAtUtc ? ` • dicatat ${formatWibDateTime(activeJob.confirmedAtUtc)}` : ''}
                {activeJob.exportFilename ? ` • berkas ${activeJob.exportFilename}` : ''}
              </p>
              <div className="chip-row" style={{ marginBottom: 12 }}>
                {activeJob.labelIds.slice(0, 12).map((labelId) => (
                  <span key={labelId} className="chip">
                    {labelId}
                  </span>
                ))}
                {activeJob.labelIds.length > 12 ? (
                  <span className="helper">+{activeJob.labelIds.length - 12} label lainnya</span>
                ) : null}
              </div>
              {activeJob.channel === 'DIRECT_PRINTER' ? (
                <p>
                  ID job USB <code>{activeJob.id}</code>{' '}
                  <button type="button" onClick={() => void readUsbStatus(activeJob.id)}>Cek status USB</button>
                </p>
              ) : null}
              {canManage ? (
                <form onSubmit={submitConfirm} className="form-grid">
                  <label>
                    Status hasil cetak
                    <select
                      value={confirmStatus}
                      onChange={(event) => setConfirmStatus(event.target.value)}
                      disabled={busy || !canManage}
                    >
                      {CONFIRM_STATUS_OPTIONS.map((option) => (
                        <option key={option.value} value={option.value}>
                          {option.label}
                        </option>
                      ))}
                    </select>
                    <span className="helper">
                      CONFIRMED tanpa jumlah berarti seluruh {activeJob.quantity} label terhitung tercetak.
                    </span>
                  </label>
                  <label>
                    Jumlah benar tercetak
                    <input
                      type="number"
                      min={0}
                      max={activeJob.quantity}
                      className="mono"
                      value={confirmCount}
                      onChange={(event) => setConfirmCount(event.target.value)}
                      placeholder="kosongkan bila semua sah"
                      disabled={busy || !canManage || confirmStatus !== 'CONFIRMED'}
                    />
                    <span className="helper">Isi hanya bila sebagian label hilang/rusak saat pemeriksaan fisik.</span>
                  </label>
                  <label style={{ gridColumn: '1 / -1' }}>
                    Catatan pemeriksaan
                    <input
                      value={confirmNote}
                      onChange={(event) => setConfirmNote(event.target.value)}
                      placeholder="mis. 2 label tidak terbaca scanner, dicetak ulang"
                      disabled={busy || !canManage}
                    />
                  </label>
                  <div className="form-actions" style={{ gridColumn: '1 / -1' }}>
                    <button
                      type="submit"
                      className="btn-primary"
                      disabled={busy || !canManage || activeJob.status === 'CONFIRMED'}
                    >
                      <Icon name="check" size={14} /> Simpan catatan hasil cetak
                    </button>
                    <a
                      href={`/api/v1/labels/print-jobs/${encodeURIComponent(activeJob.id)}/export`}
                      className="hero-button ghost"
                      style={{ padding: '6px 12px', borderColor: '#cbd5e1', color: '#161b41' }}
                    >
                      <Icon name="download" size={14} /> Unduh ulang CSV
                    </a>
                    <button
                      type="button"
                      disabled={busy || !canManage}
                      onClick={() => void createJob(
                        activeJob.batchId,
                        activeJob.labelIds,
                        summary.usbPrintEnabled ? activeJob.channel : 'NICELABEL_CSV',
                      )}
                    >
                      <Icon name="print" size={14} />{' '}
                      {activeJob.channel === 'DIRECT_PRINTER' && !summary.usbPrintEnabled
                        ? 'Cetak ulang via CSV'
                        : 'Cetak ulang (job baru, ID sama)'}
                    </button>
                  </div>
                </form>
              ) : null}
              {activeJob.note ? <p className="helper">{activeJob.note}</p> : null}
            </Panel>
          ) : null}
        </div>
      ) : null}

      {tab === 'verify' ? (
        <section className="split-grid">
          <Panel
            title={`Verifikasi payload — ${nsMeta.label}`}
            actions={<span className="helper">{`kontrak scanner: ${nsMeta.regexHint}`}</span>}
          >
            <p className="helper" style={{ marginTop: 0 }}>
              Pindai QR yang sudah dicetak untuk memastikan payload sama persis dengan record stok {nsMeta.label}.
            </p>
            <form onSubmit={submitVerify} className="form-grid">
              <ScanCodePreview value={scanValue} />
              <label style={{ gridColumn: '1 / -1' }}>
                Payload atau ID ({nsMeta.shortLabel})
                <input
                  {...scanInputProps}
                  className="mono"
                  ref={verifyInput}
                  value={scanValue}
                  onChange={(event) => setScanValue(event.target.value)}
                  placeholder={`${nsMeta.samplePayload} atau ${nsMeta.sampleId}`}
                  required
                />
              </label>
              <div className="form-actions" style={{ gridColumn: '1 / -1' }}>
                <button type="submit" className="btn-primary" disabled={busy}>
                  <Icon name="scan" size={14} /> Cocokkan dengan basis data
                </button>
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => {
                    setScanValue('');
                    setResolved(null);
                    setScanError('');
                  }}
                >
                  Bersihkan
                </button>
              </div>
            </form>
            {scanError ? <div className="scan-alert error" role="alert">{scanError}</div> : null}
          </Panel>

          <Panel
            title="Hasil pencocokan"
            actions={resolved ? <StatusBadge tone={labelTone(resolved.status)}>{resolved.status}</StatusBadge> : null}
          >
            {!resolved ? (
              <EmptyState>Belum ada payload yang dicocokkan.</EmptyState>
            ) : (
              <div className="table-wrap" style={{ maxHeight: 'none' }}>
                <table className="erp-adjustable-grid">
                  <tbody>
                    <tr>
                      <th>Kategori</th>
                      <td className="mono">{resolved.namespace}</td>
                    </tr>
                    <tr>
                      <th>ID label</th>
                      <td className="mono">{resolved.id}</td>
                    </tr>
                    <tr>
                      <th>Payload tersimpan</th>
                      <td className="mono">{resolved.payload}</td>
                    </tr>
                    <tr>
                      <th>Sama dengan hasil scan</th>
                      <td
                        className="mono"
                        style={{ color: resolved.payload === scanValue.trim().toUpperCase() ? '#0b6b46' : '#a30f2d' }}
                      >
                        {resolved.payload === scanValue.trim().toUpperCase() ? 'YA' : 'BEDA'}
                      </td>
                    </tr>
                    <tr>
                      <th>Batch</th>
                      <td className="mono">{resolved.batchId}</td>
                    </tr>
                    <tr>
                      <th>{nsMeta.boundColumnLabel}</th>
                      <td className="mono">{resolved.boundSerial ?? 'belum terikat'}</td>
                    </tr>
                    <tr>
                      <th>Sudah tercetak</th>
                      <td className="mono">
                        {formatNumber(resolved.printedCount)} × • {formatWibDateTime(resolved.lastPrintedAtUtc)}
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            )}
          </Panel>
        </section>
      ) : null}

      {detail || detailBusy ? (
        <div
          className="ltn-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label={detail ? `Rincian batch ${detail.batch.id}` : 'Memuat rincian batch'}
          onClick={() => {
            if (!detailBusy) closeDetail();
          }}
        >
          <div
            className="ltn-modal-card ltn-modal-wide"
            onClick={(event) => event.stopPropagation()}
          >
            <div className="dialog-head" style={{ flexWrap: 'wrap', gap: 10 }}>
              <div>
                <h2>
                  {detail
                    ? `Rincian batch ${detail.batch.id} (${detail.batch.namespace})`
                    : 'Memuat rincian batch…'}
                </h2>
                {detail ? (
                  <span className="helper">
                    Dibuat oleh {detail.batch.createdByName} • {formatWibDateTime(detail.batch.createdAtUtc)}
                    {detail.batch.poleCode ? ` • Pole ${detail.batch.poleCode}` : ''}
                    {detail.batch.note ? ` • ${detail.batch.note}` : ''}
                  </span>
                ) : null}
              </div>
              <div className="panel-actions">
                {detail ? (
                  <>
                    <StatusBadge tone="ok">{countChip('stok', detail.batch.availableCount)}</StatusBadge>
                    <StatusBadge tone="info">{countChip('terpakai', detail.batch.boundCount)}</StatusBadge>
                    <StatusBadge tone="neutral">{detail.printJobs.length} job cetak</StatusBadge>
                    <button
                      type="button"
                      className="label-preview-action"
                      onClick={() => setPreviewUrl(`/labels/preview?batch=${encodeURIComponent(detail.batch.id)}&embed=1`)}
                    >
                      Pratinjau batch
                    </button>
                    {canManage ? (
                      <button
                        type="button"
                        className="label-preview-action label-preview-action-primary"
                        onClick={() => setPreviewUrl(
                          `/labels/preview?batch=${encodeURIComponent(detail.batch.id)}&print=1&embed=1`
                          + (selected.length > 0 && selected.length !== detail.batch.quantity
                            ? `&selected=${selected.map(encodeURIComponent).join(',')}`
                            : ''),
                        )}
                      >
                        <Icon name="print" size={14} />{' '}
                        {selected.length ? `Cetak USB (${selected.length} label)` : 'Cetak USB (seluruh batch)'}
                      </button>
                    ) : null}
                  </>
                ) : null}
                <button
                  type="button"
                  onClick={closeDetail}
                  disabled={detailBusy}
                  aria-label="Tutup popup rincian batch"
                >
                  <Icon name="close" size={14} /> Tutup
                </button>
              </div>
            </div>

            {detailBusy && !detail ? (
              <EmptyState>Memuat daftar ID & payload pada batch…</EmptyState>
            ) : detail ? (
              <div className="stack">
                {error ? <div className="scan-alert error" role="alert">{error}</div> : null}
                {notice ? <div className="scan-alert ok" role="status">{notice}</div> : null}
                <DataTable
                  columns={labelColumns}
                  rows={detail.labels}
                  rowKey={(row) => row.id}
                  storageKey={`label-detail-${detail.batch.namespace}`}
                  title={`Daftar ID & payload (${detail.batch.namespace})`}
                  helper="Centang label untuk mencetak sebagian; kosongkan seluruh centang untuk mencetak satu batch penuh."
                  pageSizeOptions={[25, 50, 100, 250]}
                  initialPageSize={50}
                  toolbar={
                    <div className="panel-actions">
                      <span className="helper">{selected.length} label terpilih</span>
                      <button
                        type="button"
                        disabled={busy || !canManage}
                        onClick={() => void createJob(detail.batch.id, selected)}
                      >
                        <Icon name="print" size={14} /> Buat job cetak CSV
                      </button>
                      {summary.usbPrintEnabled ? (
                        <button
                          type="button"
                          disabled={busy || !canManage}
                          onClick={() => void sendToArgox(detail.batch, selected)}
                        >
                          <Icon name="print" size={14} />{' '}
                          {selected.length > 0 && selected.length !== detail.batch.quantity
                            ? `Kirim ${formatNumber(selected.length)} label terpilih ke Argox`
                            : `Kirim seluruh batch (${formatNumber(detail.batch.quantity)}) ke Argox`}
                        </button>
                      ) : null}
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => setSelected(detail.labels.map((row) => row.id))}
                      >
                        Pilih semua
                      </button>
                      <button type="button" disabled={busy} onClick={() => setSelected([])}>
                        Kosongkan
                      </button>
                    </div>
                  }
                />

                {detail.printJobs.length === 0 ? (
                  <EmptyState>Batch ini belum pernah dibuat job cetaknya.</EmptyState>
                ) : (
                  <Panel title="Riwayat job cetak batch ini">
                    <div className="list">
                      {detail.printJobs.map((job) => (
                        <div className="list-row" key={job.id}>
                          <div>
                            <b>{job.kind === 'REPRINT' ? 'Cetak ulang' : 'Cetak pertama'} — {job.quantity} label</b>
                            <p className="mono">{job.exportFilename ?? 'tanpa berkas'}</p>
                            <span className="helper">
                              {job.requestedByName} • {formatWibDateTime(job.requestedAtUtc)}
                              {job.confirmedAtUtc ? ` • dicatat ${formatWibDateTime(job.confirmedAtUtc)}` : ''}
                            </span>
                          </div>
                          <div className="list-tail">
                            <StatusBadge tone={jobTone(job.status)}>{job.status}</StatusBadge>
                            <a
                              href={`/api/v1/labels/print-jobs/${encodeURIComponent(job.id)}/export`}
                              className="hero-button ghost"
                              style={{ padding: '4px 10px', borderColor: '#cbd5e1', color: '#161b41' }}
                            >
                              <Icon name="download" size={13} /> CSV
                            </a>
                            <button type="button" onClick={() => pickJob(job)}>
                              {job.status === 'CONFIRMED' ? 'Buka rincian' : 'Catat hasil'}
                            </button>
                          </div>
                        </div>
                      ))}
                    </div>
                  </Panel>
                )}
              </div>
            ) : null}
          </div>
        </div>
      ) : null}
      {previewUrl ? (
        <div
          className="ltn-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label="Pratinjau label"
          onClick={() => setPreviewUrl(null)}
        >
          <div className="ltn-modal-card ltn-modal-wide" onClick={(event) => event.stopPropagation()}>
            <div className="dialog-head">
              <h2>Pratinjau label</h2>
              <button type="button" onClick={() => setPreviewUrl(null)} aria-label="Tutup pratinjau">
                <Icon name="close" size={14} /> Tutup
              </button>
            </div>
            <iframe className="label-preview-frame" src={previewUrl} title="Pratinjau label" />
          </div>
        </div>
      ) : null}
    </>
  );
}
