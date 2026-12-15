import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

export async function GET(request: Request): Promise<NextResponse> {
  const date = new URL(request.url).searchParams.get('date') ?? undefined;
  return proxyJson('/api/v1/traceability/daily-summary', { query: { date } });
}
