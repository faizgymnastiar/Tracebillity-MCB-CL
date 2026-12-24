import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Saran kode batch berikutnya (B01, B02, ...) untuk tanggal produksi. */
export async function GET(request: Request): Promise<NextResponse> {
  const { searchParams } = new URL(request.url);
  const date = searchParams.get('date')?.trim() ?? '';
  return proxyJson('/api/v1/production/next-batch', {
    requireOperator: true,
    query: date ? { date } : undefined,
  });
}
