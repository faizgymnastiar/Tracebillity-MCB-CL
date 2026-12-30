import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Batch PLN dan nomor urut serial berikutnya untuk SKU pada tanggal produksi. */
export async function GET(request: Request): Promise<NextResponse> {
  const { searchParams } = new URL(request.url);
  const query: Record<string, string> = {};
  for (const key of ['skuId', 'date']) {
    const value = searchParams.get(key)?.trim();
    if (value) query[key] = value;
  }
  return proxyJson('/api/v1/production/next-serial', { requireOperator: true, query });
}
