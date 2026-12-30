/** Huruf bulan PLN: A = Januari sampai M = Desember, tanpa I (Panduan Nomer Serial R01). */
const MONTH_LETTERS = 'ABCDEFGHJKLM';

/** Kode batch PLN dari tanggal produksi: huruf bulan + tanggal, mis. 2026-12-30 = M30. */
export function plnBatch(productionDate: string): string {
  const match = /^\d{4}-(\d{2})-(\d{2})$/.exec(productionDate);
  const letter = match ? MONTH_LETTERS[Number.parseInt(match[1], 10) - 1] : '';
  return match && letter ? `${letter}${match[2]}` : '';
}
