import Link from 'next/link';
import { notFound, redirect } from 'next/navigation';
import { callTraceApi } from '@/server/trace-backend';
import { getTraceSession } from '@/server/session';
import {
  BOX_LABEL_TEMPLATES,
  boxTemplateImage,
  formatLabelQrCaption,
  poleOfPayload,
  qrPosition,
  rowWidth,
  stickerSize,
} from '@/lib/boxLabelTemplates';
import { BoxPrintCalibration } from './BoxPrintCalibration';
import { PrintLabelButton } from './PrintLabelButton';
import type { LabelBatchDetail, NgLabelInfo } from '@/types';

export const dynamic = 'force-dynamic';

const pageSize = 24;

export default async function LabelPreviewPage({
  searchParams,
}: {
  searchParams: Promise<{
    batch?: string; label?: string; page?: string; print?: string; selected?: string | string[]; embed?: string;
  }>;
}) {
  const [{ batch, label, page, print, selected, embed }, session] = await Promise.all([searchParams, getTraceSession()]);
  const sessionToken = session.token;
  if (!sessionToken) redirect('/login');
  const printMode = Boolean(batch && print === '1');
  const embedded = embed === '1';
  if (printMode && !session.remote?.permissions.includes('print.manage')) {
    return <main className="ng-label-preview"><h1>Akses cetak ditolak</h1></main>;
  }
  if (!batch && !label) notFound();

  const response = batch
    ? await callTraceApi(`/api/v1/labels/batches/${encodeURIComponent(batch)}`, {
      sessionToken, query: { labelLimit: 0 },
    })
    : await callTraceApi('/api/v1/labels/resolve', { sessionToken, query: { value: label } });
  if (response.status === 401) redirect('/login');
  if (response.status === 403) return <main className="ng-label-preview"><h1>Akses pratinjau ditolak</h1></main>;
  if (response.status === 404) notFound();
  if (!response.ok) return <main className="ng-label-preview"><h1>Pratinjau gagal dimuat</h1></main>;

  const labels = batch
    ? ((await response.json()) as LabelBatchDetail).labels
    : [(await response.json()) as NgLabelInfo];
  const selectedIds = printMode && selected !== undefined
    ? new Set(typeof selected === 'string' ? selected.split(',') : [])
    : null;
  const printLabels = selectedIds ? labels.filter((item) => selectedIds.has(item.id)) : labels;
  if (selectedIds && (!printLabels.length || printLabels.length !== selectedIds.size)) {
    return <main className="ng-label-preview"><h1>Pilihan label tidak valid</h1>
      <p>Kembali ke rincian batch dan pilih ulang label yang ingin dicetak.</p></main>;
  }
  const totalPages = Math.max(1, Math.ceil(labels.length / pageSize));
  const currentPage = Math.min(totalPages, Math.max(1, Number.parseInt(page ?? '', 10) || 1));
  const pageLink = (number: number) =>
    `/labels/preview?batch=${encodeURIComponent(batch ?? '')}&page=${number}${embedded ? '&embed=1' : ''}`;
  const visibleLabels = printMode ? printLabels : labels.slice((currentPage - 1) * pageSize, currentPage * pageSize);
  const namespace = labels[0]?.namespace ?? 'NG';
  const box = namespace === 'INNER' || namespace === 'OUTER' ? BOX_LABEL_TEMPLATES[namespace] : null;
  const qrSrc = (item: NgLabelInfo) => `/api/v1/labels/qr?value=${encodeURIComponent(item.payload)}`;

  const backLink = embedded ? null : (
    <Link href={`/modules/traceability/labels?ns=${encodeURIComponent(namespace)}`}>
      Generate ID ({namespace})
    </Link>
  );
  const pager = !printMode && totalPages > 1 && <nav aria-label="Halaman label">
    {currentPage > 1 && <Link href={pageLink(currentPage - 1)}>Sebelumnya</Link>}
    <span>Halaman {currentPage} dari {totalPages}</span>
    {currentPage < totalPages && <Link href={pageLink(currentPage + 1)}>Berikutnya</Link>}
  </nav>;

  if (box) {
    const missingPole = visibleLabels.filter((item) => !poleOfPayload(item.payload));
    const sticker = stickerSize(box);
    const qr = qrPosition(box);
    const pageWidth = rowWidth(box);
    const paperName = namespace === 'INNER' ? 'Trace Inner 75x75' : `Trace Outer ${pageWidth}x${sticker.height}`;
    const boxRows = Array.from({ length: Math.ceil(visibleLabels.length / box.columns) }, (_, index) =>
      visibleLabels.slice(index * box.columns, index * box.columns + box.columns));
    // Putar 90° searah jarum jam di sudut kiri atas, lalu geser selebar stiker.
    const designStyle = {
      width: `${box.width}mm`,
      height: `${box.height}mm`,
      transform: box.rotate ? `translateX(${sticker.width}mm) rotate(90deg)` : undefined,
    };
    return (
      <main className={printMode ? 'ng-label-preview box-label-print' : 'ng-label-preview'}>
        {printMode && <style>{`@media print { @page { size: ${pageWidth}mm ${sticker.height}mm; margin: 0; }`
          + ` html, body { width: ${pageWidth}mm; }`
          // Baris 0,5 mm lebih pendek dari stiker: pembulatan mm→px tidak boleh melebihi 1 halaman
          // (bila melebihi, Chrome menambah halaman kosong dan printer membuang 1 stiker).
          + ` .box-label-row, .box-label { height: ${sticker.height - 0.5}mm !important; } }`}</style>}
        <header>
          {backLink}
          <h1>{batch ? `Pratinjau batch ${batch}` : `Pratinjau ${labels[0].id}`}</h1>
          <p>
            Stiker {namespace} {sticker.width} × {sticker.height} mm · {box.columns} stiker per baris
            {box.columns > 1 ? ` (celah ${box.columnGap} mm)` : ''}{box.rotate ? ' · desain diputar 90°' : ''} · template + QR
          </p>
          {missingPole.length > 0 && <p role="alert">
            {missingPole.length} label dibuat sebelum ada pilihan pole (mis. {missingPole[0].payload}) sehingga
            tidak punya template 1P/3P. Generate ulang batch dengan memilih 1 Pole atau 3 Pole.
          </p>}
          {printMode && <>
            <p>
              Di dialog cetak: printer ARGOX → More settings → Paper size <b>{paperName}</b>
              {' '}({pageWidth} × {sticker.height} mm), Margins <b>None</b>, Scale <b>Custom 100</b> (bukan Default/Fit), matikan Headers and footers.
              {' '}Bila ukuran itu belum ada, buat dulu stoknya di Printing Preferences driver ARGOX.
            </p>
            {printLabels.length > 0 && missingPole.length === 0 && <PrintLabelButton expectedCount={printLabels.length} />}
            <BoxPrintCalibration namespace={namespace} rowWidth={pageWidth} stickerHeight={sticker.height} />
          </>}
        </header>
        <div className="box-label-list">
          {boxRows.map((row) => (
            <div
              key={row[0].id}
              className="box-label-row"
              style={{
                width: `${pageWidth}mm`,
                height: `${sticker.height}mm`,
                gap: `calc(${box.columnGap}mm + var(--box-gap-adjust, 0mm))`,
              }}
            >
              {row.map((item) => {
                const pole = poleOfPayload(item.payload);
                return (
                  <figure
                    key={item.id}
                    className="box-label"
                    style={{ width: `${sticker.width}mm`, height: `${sticker.height}mm` }}
                    title={item.payload}
                  >
                    <div className="box-label-fit">
                      <div className="box-label-design" style={designStyle}>
                        {pole && (
                          // eslint-disable-next-line @next/next/no-img-element
                          <img
                            className="box-label-template"
                            src={boxTemplateImage(namespace, pole)}
                            alt={`Template ${namespace} ${pole}`}
                            style={{ transform: `scale(${box.designScale})` }}
                          />
                        )}
                        {/* eslint-disable-next-line @next/next/no-img-element */}
                        <img
                          className="label-qr box-label-qr"
                          src={qrSrc(item)}
                          alt={`QR ${item.payload}`}
                          style={{
                            left: `${qr.left}mm`, top: `${qr.top}mm`, width: `${box.qrSize}mm`, height: `${box.qrSize}mm`,
                          }}
                        />
                        <span
                          className="box-label-caption"
                          style={{
                            left: `${qr.left + box.qrSize / 2}mm`,
                            top: `${qr.top + box.qrSize + 0.3}mm`,
                          }}
                        >
                          {formatLabelQrCaption(item.payload, item.id)}
                        </span>
                      </div>
                    </div>
                    {!printMode && <figcaption>{item.payload}</figcaption>}
                  </figure>
                );
              })}
            </div>
          ))}
        </div>
        {pager}
      </main>
    );
  }

  const rows = Array.from({ length: Math.ceil(visibleLabels.length / 4) }, (_, index) =>
    visibleLabels.slice(index * 4, index * 4 + 4));

  return (
    <main className={printMode ? 'ng-label-preview ng-label-print' : 'ng-label-preview'}>
      {printMode && <style>{'@media print { @page { size: 95mm 13mm; margin: 0; } }'}</style>}
      <header>
        {backLink}
        <h1>{batch ? `Pratinjau batch ${batch}` : `Pratinjau ${labels[0].id}`}</h1>
        <p>Media 95 mm · Label 20 × 10 mm · 4 kolom · Celah 3 mm horizontal dan vertikal</p>
        {printMode && <>
          <p>
            {printLabels.length} label. Layout browser memakai 95 × 13 mm per baris (10 mm stiker + 3 mm celah).
            {' '}Pilih antrean ARGOX, skala 100%, dan matikan header serta footer.
          </p>
          {printLabels.length > 0 && <PrintLabelButton expectedCount={printLabels.length} />}
        </>}
      </header>
      <label className="ng-label-scale-control">
        <input type="checkbox" id="ng-label-scale" /> Ukuran asli (100%)
      </label>
      <div className="ng-label-preview-scroll">
        {rows.map((row) => <ol className="ng-label-preview-sheet" key={row[0].id}>
          {row.map((item) => (
            <li key={item.id}>
              {/* eslint-disable-next-line @next/next/no-img-element */}
              <img className="label-qr" src={`/api/v1/labels/qr?value=${encodeURIComponent(item.id)}`} alt={`QR ${item.payload}`} />
              <strong>{formatLabelQrCaption(item.payload, item.id)}</strong>
            </li>
          ))}
        </ol>)}
      </div>
      {pager}
    </main>
  );
}
