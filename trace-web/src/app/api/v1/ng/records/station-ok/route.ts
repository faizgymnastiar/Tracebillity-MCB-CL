import { NextResponse } from 'next/server';
import { proxyJson, readContextVersion } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Catat scan OK pada satu station inspeksi. */
export async function POST(request: Request): Promise<NextResponse> {
  return proxyJson('/api/v1/ng/records/station-ok', {
    method: 'POST',
    body: await request.text(),
    requireOperator: true,
    contextVersion: readContextVersion(request),
  });
}
