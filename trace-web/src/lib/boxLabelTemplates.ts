// Stiker box INNER/OUTER: seluruh gambar template dicetak di kertas polos, lalu QR ditempel di kotak
// kosong template. Nilai (mm) harus sama dengan $boxTemplates di deployment/windows/Print-NgLabel.ps1.
export interface BoxLabelTemplate {
  /** Ukuran desain (mm), sebelum diputar. */
  width: number;
  height: number;
  qrLeft: number;
  qrTop: number;
  qrSize: number;
  /** Desain dikecilkan di tengah stiker agar tidak mepet tepi (1 = penuh). Ukuran QR tidak ikut mengecil. */
  designScale: number;
  /** Desain diputar 90° searah jarum jam agar pas di stiker berdiri. */
  rotate: boolean;
  /** Jumlah stiker berdampingan per baris gulungan, dan celah antar kolom (mm). */
  columns: number;
  columnGap: number;
}

export const BOX_LABEL_TEMPLATES: Record<'INNER' | 'OUTER', BoxLabelTemplate> = {
  // Gulungan Inner: 1 stiker 75 x 75 mm per baris. QR + caption batch tepat di bawah QR.
  INNER: { width: 75, height: 75, qrLeft: 6, qrTop: 58.6, qrSize: 11.8, designScale: 1, rotate: false, columns: 1, columnGap: 0 },
  // Gulungan Outer: 2 stiker berdiri 50 x 130 mm per baris, celah 5 mm. QR + caption batch tepat di bawah QR.
  // Skala 0.92 = nilai bawaan "Skala Outer" di Argox Auto-Print.
  OUTER: {
    width: 130, height: 50, qrLeft: 66, qrTop: 37.5, qrSize: 8.6, designScale: 0.92,
    rotate: true, columns: 2, columnGap: 5,
  },
};

/** Posisi QR (mm) setelah desain dikecilkan; rumus sama dengan ScaledQrLeft/ScaledQrTop di ArgoxPplb.cs. */
export function qrPosition(t: BoxLabelTemplate): { left: number; top: number } {
  const half = t.qrSize / 2;
  return {
    left: (t.width * (1 - t.designScale)) / 2 + (t.qrLeft + half) * t.designScale - half,
    top: (t.height * (1 - t.designScale)) / 2 + t.qrTop * t.designScale,
  };
}

/** Ukuran fisik satu stiker di gulungan (mm). */
export function stickerSize(t: BoxLabelTemplate): { width: number; height: number } {
  return t.rotate ? { width: t.height, height: t.width } : { width: t.width, height: t.height };
}

/** Lebar satu baris gulungan (mm). */
export function rowWidth(t: BoxLabelTemplate): number {
  return t.columns * stickerSize(t).width + (t.columns - 1) * t.columnGap;
}

/** Pole yang tertanam di payload (INNER:3P:000001 / INNER:3P:26M30:0001 → "3P"). */
export function poleOfPayload(payload: string): string {
  const match = /^(?:INNER|OUTER)[:-]([1-9][0-9]?P)[:-]/i.exec(payload.trim());
  return match ? match[1].toUpperCase() : '';
}

/** Teks ringkas batch & nomor urut di bawah QR (mis. "26M30 • 0001"). */
export function formatLabelQrCaption(payload: string, fallbackId: string): string {
  const trimmed = payload.trim().toUpperCase();
  const box = /^(?:INNER|OUTER):[1-9][0-9]?P:(\d{2}[A-HJ-M]\d{2}|\d{6}:B\d{2,3}):(\d{4,})$/.exec(trimmed);
  if (box) return `${box[1].replace(':', '-')} • ${box[2]}`;
  const unit = /^(?:INT|NG):(\d{2}[A-HJ-M]\d{2}|\d{6}:B\d{2,3}):(\d{4,})$/.exec(trimmed);
  if (unit) return `${unit[1].replace(':', '-')} • ${unit[2]}`;
  return fallbackId;
}

export function boxTemplateImage(namespace: string, pole: string): string {
  return `/label-templates/${namespace.toLowerCase()}-${pole.toLowerCase()}.png`;
}
