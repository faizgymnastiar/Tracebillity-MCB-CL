import { proxyJson } from '@/server/trace-proxy';

type Context = { params: Promise<{ action?: string[] }> };

export async function GET(request: Request, context: Context) {
  const { action } = await context.params;
  if (action?.length) return new Response(null, { status: 404 });
  const { search } = new URL(request.url);
  return proxyJson(`/api/v1/labels/usb-queue${search}`, { requireOperator: true });
}

export async function POST(request: Request, context: Context) {
  const { action } = await context.params;
  const step = action?.join('/');
  if (step !== 'claim-next') return new Response(null, { status: 404 });
  return proxyJson('/api/v1/labels/usb-queue/claim-next', {
    method: 'POST',
    requireOperator: true,
    body: await request.text(),
  });
}
