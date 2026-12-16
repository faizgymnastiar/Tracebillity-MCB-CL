// Stiker box INNER/OUTER: seluruh gambar template dicetak di kertas polos, lalu QR ditempel di kotak
// kosong template. Nilai (mm) harus sama dengan $boxTemplates di deployment/windows/Print-NgLabel.ps1.
export interface BoxLabelTemplate {
  /** Ukuran desain (mm), sebelum diputar. */
  width: number;
  height: number;
  qrLeft: number;
  qrTop: number;
  qrSize: number;
  /** Desain diputar 90° searah jarum jam agar pas di stiker berdiri. */
  rotate: boolean;
  /** Jumlah stiker berdampingan per baris gulungan, dan celah antar kolom (mm). */
  columns: number;
  columnGap: number;
}

export const BOX_LABEL_TEMPLATES: Record<'INNER' | 'OUTER', BoxLabelTemplate> = {
  // Gulungan Inner: 1 stiker 75 x 75 mm per baris.
  INNER: { width: 75, height: 75, qrLeft: 6, qrTop: 61.5, qrSize: 12, rotate: false, columns: 1, columnGap: 0 },
  // Gulungan Outer: 2 stiker berdiri 50 x 130 mm per baris, celah 5 mm.
  OUTER: { width: 130, height: 50, qrLeft: 67.8, qrTop: 37.5, qrSize: 10, rotate: true, columns: 2, columnGap: 5 },
};

/** Ukuran fisik satu stiker di gulungan (mm). */
export function stickerSize(t: BoxLabelTemplate): { width: number; height: number } {
  return t.rotate ? { width: t.height, height: t.width } : { width: t.width, height: t.height };
}

/** Lebar satu baris gulungan (mm). */
export function rowWidth(t: BoxLabelTemplate): number {
  return t.columns * stickerSize(t).width + (t.columns - 1) * t.columnGap;
}

/** Pole yang tertanam di payload (INNER:3P:000001 → "3P"); kosong untuk label lama/NG. */
export function poleOfPayload(payload: string): string {
  const match = /^(?:INNER|OUTER)[:-]([1-9][0-9]?P)[:-]\d{6,}$/i.exec(payload.trim());
  return match ? match[1].toUpperCase() : '';
}

export function boxTemplateImage(namespace: string, pole: string): string {
  return `/label-templates/${namespace.toLowerCase()}-${pole.toLowerCase()}.png`;
}
