'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import type {
  DailySummaryResponse,
  ExportTemplate,
  TraceabilityRecord,
  TraceRecordListResponse,
  TraceStatusFilter,
} from '@/types';
import { ALL_EXPORT_COLUMNS } from '@/lib/config';
import { cn } from '@/lib/cn';
import { getFullTimestamp } from '@/lib/datetime';
import { formatDateDisplay, formatNumber, formatPercent } from '@/lib/formatters';
import { PageHeader, Panel, StatusBadge } from '@/components/ui/SharedUi';

interface ExportStudioWorkspaceProps {
  initialData: TraceRecordListResponse;
  initialDate: string;
  initialSummary: DailySummaryResponse;
  title: string;
  companyName: string;
  templates: ExportTemplate[];
}

const STATUS_OPTIONS: Array<{ value: TraceStatusFilter; label: string }> = [
  { value: 'ALL', label: 'Semua status' },
  { value: 'OK', label: 'OK / Lulus' },
  { value: 'NG', label: 'NG / Karantina' },
  { value: 'REWORK', label: 'After rework' },
];

const PREVIEW_LIMIT = 120;

function cellText(record: TraceabilityRecord, key: string): string {
  const value = (record as unknown as Record<string, unknown>)[key];
  if (value === null || value === undefined) return '—';
  const text = String(value).trim();
  return text === '' ? '—' : text;
}

export function ExportStudioWorkspace({
  initialData,
  initialDate,
  initialSummary,
  title,
  companyName,
  templates,
}: ExportStudioWorkspaceProps) {
  const [data, setData] = useState(initialData);
  const [summary, setSummary] = useState(initialSummary);
  const [date, setDate] = useState(initialDate);
  const [status, setStatus] = useState<TraceStatusFilter>('ALL');
  const [applied, setApplied] = useState<{ date: string; status: TraceStatusFilter }>({ date: initialDate, status: 'ALL' });
  const [columns, setColumns] = useState<string[]>(ALL_EXPORT_COLUMNS.filter((column) => column.defaultOn).map((column) => column.key));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [printedAt, setPrintedAt] = useState('');
  const [previewOpen, setPreviewOpen] = useState(false);

  useEffect(() => {
    setPrintedAt(getFullTimestamp());
  }, []);

  const activeColumns = useMemo(
    () => ALL_EXPORT_COLUMNS.filter((column) => column.key !== 'no' && columns.includes(column.key)),
    [columns],
  );

  const load = useCallback(
    async (next: { date: string; status: TraceStatusFilter }): Promise<void> => {
      setBusy(true);
      setError('');
      try {
        const query = new URLSearchParams({
          search: '',
          date: next.date,
          status: next.status,
          page: '1',
          pageSize: '250',
        });
        const [recordsResponse, summaryResponse] = await Promise.all([
          fetch(`/api/v1/traceability/records?${query.toString()}`, { cache: 'no-store' }),
          fetch(`/api/v1/traceability/daily-summary?${new URLSearchParams({ date: next.date })}`, { cache: 'no-store' }),
        ]);
        if (!recordsResponse.ok || !summaryResponse.ok) throw new Error('Laporan gagal dimuat');
        const [records, daily] = await Promise.all([recordsResponse.json(), summaryResponse.json()]);
        setData(records as TraceRecordListResponse);
        setSummary(daily as DailySummaryResponse);
        setApplied(next);
      } catch {
        setError('Data laporan gagal dimuat. Periksa koneksi API lalu ulangi.');
      } finally {
        setBusy(false);
      }
    },
    [],
  );

  const toggleColumn = (key: string): void => {
    setColumns((current) => (current.includes(key) ? current.filter((item) => item !== key) : [...current, key]));
  };

  const selectAll = (): void => setColumns(ALL_EXPORT_COLUMNS.map((column) => column.key));
  const selectDefault = (): void =>
    setColumns(ALL_EXPORT_COLUMNS.filter((column) => column.defaultOn).map((column) => column.key));

  const exportHref = `/api/v1/traceability/export?${new URLSearchParams({
    search: '',
    date: applied.date,
    status: applied.status,
    columns: activeColumns.map((column) => column.key).join(','),
  }).toString()}`;

  const totals = {
    total: data.total,
    directOk: applied.status === 'ALL' || applied.status === 'OK' ? data.counts.ok : 0,
    afterRework: applied.status === 'ALL' || applied.status === 'REWORK' ? data.counts.rework : 0,
    ng: applied.status === 'ALL' || applied.status === 'NG' ? data.counts.ng : 0,
  };

  const statusLabel = STATUS_OPTIONS.find((option) => option.value === applied.status)?.label ?? applied.status;
  const periodLabel = applied.date ? formatDateDisplay(applied.date) : 'Semua tanggal';
  const companyPrefix = companyName.trim() || 'LELCO';
  const printStamp = printedAt ? ` • Dicetak: ${printedAt}` : '';

  const handlePrint = (): void => {
    setPrintedAt(getFullTimestamp());
    window.setTimeout(() => window.print(), 40);
  };

  return (
    <>
      <style>{'@media print { @page { size: A4 landscape; margin: 10mm; } }'}</style>
      <PageHeader
        eyebrow="TRACEABILITY • EXPORT STUDIO"
        title={title}
        description={`Pratinjau dan unduh laporan untuk ${formatNumber(data.total)} baris traceability.`}
        actions={
          <div className="panel-actions no-print">
            <StatusBadge tone="neutral">{activeColumns.length} kolom aktif</StatusBadge>
            <StatusBadge tone="ok">Siap audit</StatusBadge>
          </div>
        }
      />

      <section className="filters no-print">
        <div className="report-toolbar">
          <label>
            Tanggal produksi
            <input type="date" value={date} onChange={(event) => setDate(event.target.value)} />
          </label>
          <label>
            Status QC
            <select value={status} onChange={(event) => setStatus(event.target.value as TraceStatusFilter)}>
              {STATUS_OPTIONS.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
          </label>
          <button type="button" className="btn-primary" onClick={() => void load({ date, status })} disabled={busy}>
            Terapkan filter
          </button>
          <div className="report-actions">
            <button type="button" aria-expanded={previewOpen} aria-controls="daily-report-preview"
              onClick={() => setPreviewOpen((open) => !open)}>
              {previewOpen ? 'Tutup pratinjau' : 'Pratinjau laporan'}
            </button>
            <a href={`${exportHref}&format=xlsx`}>Unduh Excel</a>
            <a href={exportHref}>Unduh CSV</a>
            <button type="button" onClick={handlePrint}>Cetak laporan</button>
          </div>
        </div>
        {error ? <p className="helper" style={{ color: '#a30f2d', marginTop: 8 }}>{error}</p> : null}
      </section>

      <div id="daily-report-preview" className={cn('report-paper excel-report', !previewOpen && 'report-preview-closed')}>
        <section className="excel-sheet" aria-labelledby="report-summary-heading">
          <div className="report-table-scroll" role="region" tabIndex={0} aria-labelledby="report-summary-heading">
            <table className="excel-table report-summary-table">
              <thead>
                <tr className="excel-title-row">
                  <th colSpan={9} id="report-summary-heading">{companyPrefix} | Rekap Harian</th>
                </tr>
                <tr className="excel-subtitle-row">
                  <th colSpan={9}>
                    Periode WIB: {periodLabel} • Semua status • Sinkronisasi {summary.lastSyncAt.slice(11, 19)} UTC
                    {printStamp}
                  </th>
                </tr>
                <tr className="excel-spacer-row" aria-hidden="true">
                  <td colSpan={9} />
                </tr>
                <tr className="excel-header-row">
                  <th>Tanggal</th>
                  <th>Hari</th>
                  <th className="num">Total scan</th>
                  <th className="num">Direct OK</th>
                  <th className="num">OK setelah rework</th>
                  <th className="num">NG</th>
                  <th className="num">Inner ditutup</th>
                  <th className="num">Outer ditutup</th>
                  <th className="num">Porsi Direct OK</th>
                </tr>
              </thead>
              <tbody>
                {summary.items.length === 0 ? (
                  <tr className="excel-empty-row">
                    <td colSpan={9}>Tidak ada data pada periode atau filter ini.</td>
                  </tr>
                ) : (
                  summary.items.map((row) => (
                    <tr key={row.isoDate}>
                      <td>{formatDateDisplay(row.isoDate)}</td>
                      <td>{row.dayName}</td>
                      <td className="num">{formatNumber(row.total)}</td>
                      <td className="num">{formatNumber(row.directOk)}</td>
                      <td className="num">{formatNumber(row.afterRework)}</td>
                      <td className="num">{formatNumber(row.ngCount)}</td>
                      <td className="num">{formatNumber(row.innerBoxes)}</td>
                      <td className="num">{formatNumber(row.outerBoxes)}</td>
                      <td className="num">{formatPercent(row.directOk, row.total)}</td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>

        <section className="excel-sheet excel-sheet-break" aria-labelledby="report-details-heading">
          <div className="report-table-scroll" role="region" tabIndex={0} aria-labelledby="report-details-heading">
            <table className="excel-table report-detail-table">
              <thead>
                <tr className="excel-title-row">
                  <th colSpan={activeColumns.length + 1} id="report-details-heading">
                    {companyPrefix} | Detail Traceability
                  </th>
                </tr>
                <tr className="excel-subtitle-row">
                  <th colSpan={activeColumns.length + 1}>
                    Periode WIB: {periodLabel} • Status: {statusLabel} • {formatNumber(data.total)} baris
                    {' '}(Direct OK: {formatNumber(totals.directOk)} | After Rework: {formatNumber(totals.afterRework)}
                    {' '}| NG: {formatNumber(totals.ng)}){printStamp}
                  </th>
                </tr>
                <tr className="excel-spacer-row" aria-hidden="true">
                  <td colSpan={activeColumns.length + 1} />
                </tr>
                <tr className="excel-header-row">
                  <th className="col-no">No</th>
                  {activeColumns.map((column) => (
                    <th key={column.key}>{column.label}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {data.items.length === 0 ? (
                  <tr className="excel-empty-row">
                    <td colSpan={activeColumns.length + 1}>Tidak ada data pada periode atau filter ini.</td>
                  </tr>
                ) : (
                  data.items.slice(0, PREVIEW_LIMIT).map((record, index) => (
                    <tr key={record.id}>
                      <td className="num">{index + 1}</td>
                      {activeColumns.map((column) => (
                        <td key={column.key} className={column.key === 'no' ? 'num' : undefined}>
                          {column.key === 'isoDate' ? formatDateDisplay(record.isoDate) : cellText(record, column.key)}
                        </td>
                      ))}
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </section>

        {data.total > PREVIEW_LIMIT ? (
          <p className="helper no-print" style={{ marginTop: 10 }}>
            Pratinjau dibatasi {PREVIEW_LIMIT} baris. Unduh Excel atau CSV untuk mendapatkan seluruh{' '}
            {formatNumber(data.total)} baris.
          </p>
        ) : null}
      </div>

      <Panel
        className="no-print"
        title="Pemilih kolom export"
        actions={
          <>
            <button type="button" onClick={selectAll}>
              Pilih semua
            </button>
            <button type="button" onClick={selectDefault}>
              Default
            </button>
          </>
        }
      >
        <div className="chip-row">
          {ALL_EXPORT_COLUMNS.map((column) => {
            const active = columns.includes(column.key);
            return (
              <button
                key={column.key}
                type="button"
                className={cn('chip', active ? 'ok' : '')}
                onClick={() => toggleColumn(column.key)}
                aria-pressed={active}
              >
                {active ? '✓ ' : ''}
                {column.label}
              </button>
            );
          })}
        </div>
        <p className="helper" style={{ marginTop: 12, marginBottom: 0 }}>
          Pilihan kolom berlaku untuk pratinjau dan detail unduhan.
        </p>
      </Panel>

      {templates.length > 0 ? (
        <Panel className="no-print" title="Template laporan tersimpan">
          <div className="chip-row">
            {templates.map((template) => (
              <button
                key={template.name}
                type="button"
                className="chip"
                onClick={() => setColumns(template.columns.filter((key) => ALL_EXPORT_COLUMNS.some((column) => column.key === key)))}
              >
                {template.name}
                <b>{template.columns.length} kolom</b>
              </button>
            ))}
          </div>
        </Panel>
      ) : null}
    </>
  );
}
