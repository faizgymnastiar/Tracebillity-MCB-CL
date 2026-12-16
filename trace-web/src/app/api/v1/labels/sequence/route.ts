import { NextResponse } from 'next/server';
import { proxyJson } from '@/server/trace-proxy';

export const dynamic = 'force-dynamic';

/** Kondisi sequence penerbitan label per namespace (NG, INNER, OUTER). */
export async function GET(request: Request): Promise<NextResponse> {
  const { searchParams } = new URL(request.url);
  return proxyJson('/api/v1/labels/sequence', {
    requireOperator: true,
    query: {
      namespace: searchParams.get('namespace') ?? '',
    },
  });
}
