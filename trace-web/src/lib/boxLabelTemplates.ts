// Stiker box INNER/OUTER: seluruh gambar template dicetak di kertas polos, lalu QR ditempel di kotak
// kosong template. Nilai (mm) harus sama dengan $boxTemplates di deployment/windows/Print-NgLabel.ps1.
export interface BoxLabelTemplate {
  width: number;
  height: number;
  qrLeft: number;
  qrTop: number;
  qrSize: number;
}

export const BOX_LABEL_TEMPLATES: Record<'INNER' | 'OUTER', BoxLabelTemplate> = {
  INNER: { width: 75, height: 75, qrLeft: 6, qrTop: 61.5, qrSize: 12 },
  OUTER: { width: 130, height: 50, qrLeft: 67.8, qrTop: 37.5, qrSize: 10 },
};

/** Pole yang tertanam di payload (INNER:3P:000001 → "3P"); kosong untuk label lama/NG. */
export function poleOfPayload(payload: string): string {
  const match = /^(?:INNER|OUTER)[:-]([1-9][0-9]?P)[:-]\d{6,}$/i.exec(payload.trim());
  return match ? match[1].toUpperCase() : '';
}

export function boxTemplateImage(namespace: string, pole: string): string {
  return `/label-templates/${namespace.toLowerCase()}-${pole.toLowerCase()}.png`;
}
