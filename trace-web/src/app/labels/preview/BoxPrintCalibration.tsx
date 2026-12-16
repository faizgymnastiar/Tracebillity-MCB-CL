'use client';

import { useEffect, useState } from 'react';

interface Calibration {
  /** Geser seluruh baris ke kanan (+) / kiri (-), mm. */
  offsetX: number;
  /** Geser seluruh baris ke bawah (+) / atas (-), mm. */
  offsetY: number;
  /** Tambahan jarak antar kolom, mm (bisa negatif). */
  gapAdjust: number;
  /** Skala desain di dalam stiker, persen. */
  scale: number;
}

// Outer: 1 baris = 105 mm, sedikit di atas lebar cetak ARGOX X-3200 (104 mm), jadi desain dikecilkan sedikit.
const defaultsFor = (namespace: string): Calibration =>
  namespace === 'OUTER'
    ? { offsetX: 0, offsetY: 0, gapAdjust: 0, scale: 96 }
    // Inner: desain sedikit lebih ke bawah & diberi tepi agar tidak terlalu ke atas.
    : { offsetX: 0, offsetY: 1, gapAdjust: 0, scale: namespace === 'INNER' ? 96 : 100 };

function apply(calibration: Calibration): void {
  const root = document.documentElement.style;
  root.setProperty('--box-offset-x', `${calibration.offsetX}mm`);
  root.setProperty('--box-offset-y', `${calibration.offsetY}mm`);
  root.setProperty('--box-gap-adjust', `${calibration.gapAdjust}mm`);
  root.setProperty('--box-scale', String(calibration.scale / 100));
}

/** Kalibrasi posisi cetak stiker box di browser; disimpan per jenis label di browser ini. */
export function BoxPrintCalibration({ namespace }: { namespace: string }) {
  // v2: buang nilai lama dari percobaan "lebar kertas driver" (geser +20 mm).
  const storageKey = `trace.boxPrintCalibration.v2.${namespace}`;
  const defaults = defaultsFor(namespace);
  const [value, setValue] = useState<Calibration>(defaults);

  useEffect(() => {
    try {
      const saved = window.localStorage.getItem(storageKey);
      if (saved) setValue({ ...defaultsFor(namespace), ...(JSON.parse(saved) as Partial<Calibration>) });
    } catch {
      // Nilai tersimpan rusak: pakai bawaan.
    }
  }, [namespace, storageKey]);

  useEffect(() => {
    apply(value);
    window.localStorage.setItem(storageKey, JSON.stringify(value));
  }, [storageKey, value]);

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

  return (
    <fieldset className="box-calibration">
      <legend>Kalibrasi cetak {namespace} (tersimpan di browser ini)</legend>
      {field('offsetX', 'Geser kanan (+) / kiri (−)', 0.5, 'mm')}
      {field('offsetY', 'Geser bawah (+) / atas (−)', 0.5, 'mm')}
      {field('gapAdjust', 'Tambah jarak antar kolom', 0.5, 'mm')}
      {field('scale', 'Skala desain', 1, '%')}
      <button type="button" onClick={() => setValue(defaults)}>Reset</button>
    </fieldset>
  );
}
