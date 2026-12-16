'use client';

import { useEffect, useState } from 'react';
import { createPortal } from 'react-dom';

interface Calibration {
  /** Lebar kertas yang dipilih di driver ARGOX (mm); halaman cetak dibuat selebar ini. */
  paperWidth: number;
  /** Jarak tepi kiri kepala cetak ke tepi kiri stiker pertama, mm (dibaca dari penggaris). */
  offsetX: number;
  /** Geser seluruh baris ke bawah (+) / atas (-), mm. */
  offsetY: number;
  /** Tambahan jarak antar kolom, mm (bisa negatif). */
  gapAdjust: number;
  /** Skala desain di dalam stiker, persen. */
  scale: number;
}

// Kepala cetak ARGOX X-3200 = 104 mm dan mencetak mulai tepi kirinya, sedangkan gulungan ditahan di
// tengah. Gulungan Inner (75 mm) karenanya berada ±15 mm dari tepi kiri (diukur dengan penggaris): halaman dibuat 104 mm dan
// stiker digeser ke sana. Outer (2 x 50 + 5 = 105 mm) sudah selebar kepala cetak.
const defaultsFor = (namespace: string, rowWidth: number): Calibration =>
  namespace === 'INNER'
    ? { paperWidth: 104, offsetX: 15, offsetY: 1, gapAdjust: 0, scale: 100 }
    : { paperWidth: rowWidth, offsetX: 0, offsetY: 0, gapAdjust: 0, scale: 100 };

function apply(calibration: Calibration): void {
  const root = document.documentElement.style;
  root.setProperty('--box-offset-x', `${calibration.offsetX}mm`);
  root.setProperty('--box-offset-y', `${calibration.offsetY}mm`);
  root.setProperty('--box-gap-adjust', `${calibration.gapAdjust}mm`);
  root.setProperty('--box-scale', String(calibration.scale / 100));
}

/** Penggaris selebar halaman: angka setiap 5 mm diukur dari tepi kiri kepala cetak. */
function Ruler({ width, height }: { width: number; height: number }) {
  const ticks = Array.from({ length: Math.floor(width) + 1 }, (_, mm) => mm);
  const fives = ticks.filter((mm) => mm % 5 === 0);
  const numberRows = [8, height / 2 - 2, height - 14];
  return (
    <div className="box-ruler" style={{ width: `${width}mm`, height: `${height}mm` }}>
      {ticks.map((mm) => (
        <span
          key={`t${mm}`}
          className="box-ruler-tick"
          style={{ left: `${mm}mm`, height: mm % 10 === 0 ? '7mm' : mm % 5 === 0 ? '5mm' : '2.5mm' }}
        />
      ))}
      {fives.map((mm) => <span key={`l${mm}`} className="box-ruler-line" style={{ left: `${mm}mm` }} />)}
      {numberRows.flatMap((top) => fives.map((mm) => (
        <b key={`n${top}-${mm}`} className="box-ruler-number" style={{ left: `${mm}mm`, top: `${top}mm` }}>{mm}</b>
      )))}
    </div>
  );
}

/** Kalibrasi posisi cetak stiker box di browser; disimpan per jenis label di browser ini. */
export function BoxPrintCalibration({ namespace, rowWidth, stickerHeight }: {
  namespace: string;
  /** Lebar baris stiker (mm) dan tinggi stiker (mm) menurut template. */
  rowWidth: number;
  stickerHeight: number;
}) {
  // v3: nilai bawaan Inner baru (kertas 104 mm, geser 14,5 mm).
  const storageKey = `trace.boxPrintCalibration.v3.${namespace}`;
  const defaults = defaultsFor(namespace, rowWidth);
  const [value, setValue] = useState<Calibration>(defaults);
  const [mounted, setMounted] = useState(false);

  useEffect(() => {
    setMounted(true);
    try {
      // Hanya Inner yang sengaja di-reset (v3). Jenis lain tetap memakai setelan lama yang
      // sudah dikalibrasi operator (v2, lalu kunci tanpa versi).
      const saved = window.localStorage.getItem(storageKey)
        ?? (namespace === 'INNER' ? null
          : window.localStorage.getItem(`trace.boxPrintCalibration.v2.${namespace}`)
            ?? window.localStorage.getItem(`trace.boxPrintCalibration.${namespace}`));
      if (saved) setValue({ ...defaultsFor(namespace, rowWidth), ...(JSON.parse(saved) as Partial<Calibration>) });
    } catch {
      // Nilai tersimpan rusak: pakai bawaan.
    }
  }, [namespace, rowWidth, storageKey]);

  useEffect(() => {
    apply(value);
    window.localStorage.setItem(storageKey, JSON.stringify(value));
  }, [storageKey, value]);

  const printRuler = (): void => {
    const root = document.documentElement;
    root.classList.add('box-ruler-print');
    window.addEventListener('afterprint', () => root.classList.remove('box-ruler-print'), { once: true });
    window.print();
  };

  const field = (key: keyof Calibration, label: string, step: number, unit: string) => (
    <label className="box-calibration-field">
      {label}
      <span>
        <input
          type="number"
          step={step}
          value={value[key]}
          onChange={(event) => {
            const parsed = Number.parseFloat(event.target.value);
            setValue((current) => ({ ...current, [key]: Number.isFinite(parsed) ? parsed : 0 }));
          }}
        />
        {unit}
      </span>
    </label>
  );

  // Halaman cetak = lebar kertas driver x tinggi stiker. Aturan ini muncul setelah @page bawaan
  // halaman sehingga menggantikannya.
  const paperWidth = Math.max(rowWidth, value.paperWidth);
  const printCss = `@media print { @page { size: ${paperWidth}mm ${stickerHeight}mm; margin: 0; }`
    + ` html, body { width: ${paperWidth}mm !important; }`
    // Lebar baris mengikuti isinya: label tidak boleh dipotong oleh baris, hanya oleh tepi kertas.
    + ` .box-label-print .box-label-row { width: max-content !important; } }`;

  return (
    <fieldset className="box-calibration">
      <style>{printCss}</style>
      <legend>Kalibrasi cetak {namespace} (tersimpan di browser ini)</legend>
      {field('paperWidth', `Lebar kertas driver (min. ${rowWidth})`, 1, 'mm')}
      {field('offsetX', 'Geser kanan (+) / kiri (−)', 0.5, 'mm')}
      {field('offsetY', 'Geser bawah (+) / atas (−)', 0.5, 'mm')}
      {field('gapAdjust', 'Tambah jarak antar kolom', 0.5, 'mm')}
      {field('scale', 'Skala desain', 1, '%')}
      <button type="button" onClick={() => setValue(defaults)}>Reset</button>
      <button type="button" onClick={printRuler}>Cetak penggaris</button>
      <p className="helper" style={{ flexBasis: '100%', margin: 0 }}>
        Stok driver ARGOX harus <b>{paperWidth} × {stickerHeight} mm</b> (Exposed Liner 0). Cetak 1 penggaris, lihat angka
        tepat di tepi kiri stiker, lalu isi angka itu ke <b>Geser kanan</b>.
      </p>
      {mounted && createPortal(<Ruler width={paperWidth} height={stickerHeight - 0.5} />, document.body)}
    </fieldset>
  );
}
