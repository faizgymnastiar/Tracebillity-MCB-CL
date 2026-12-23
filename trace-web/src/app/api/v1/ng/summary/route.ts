import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Ringkasan antrean station, repair, dan pairing ID & SN. */
export async function GET(request: Request): Promise<NextResponse> {
  const { searchParams } = new URL(request.url);
  const stationCode = searchParams.get('stationCode')?.trim() ?? '';
  return proxyJson('/api/v1/ng/summary', {
    requireOperator: true,
    query: stationCode ? { stationCode } : undefined,
  });
}
