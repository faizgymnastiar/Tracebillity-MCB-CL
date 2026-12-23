import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Pilih Line aktif untuk sesi login saat ini. */
export async function PUT(request: Request): Promise<NextResponse> {
  return proxyJson('/api/v1/production/select-line', {
    method: 'PUT',
    body: await request.text(),
    requireOperator: true,
  });
}
