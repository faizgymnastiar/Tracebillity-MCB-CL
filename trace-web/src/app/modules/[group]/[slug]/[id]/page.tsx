import Link from 'next/link';
import { notFound, redirect } from 'next/navigation';
import { AppShell } from '@/components/layout/AppShell';
import { StationScanWorkspace } from '@/components/traceability/StationScanWorkspace';
import { TraceDetailView } from '@/components/traceability/TraceDetailView';
import { ApiOfflineNotice } from '@/components/ui/ApiOfflineNotice';
import { EmptyState, Panel } from '@/components/ui/SharedUi';
import { getTraceSession, PERMISSIONS, readOperatorContext } from '@/server/session';
import {
  TRACE_API_ORIGIN,
  getHealth,
  getNgStations,
  getNgSummary,
  getPublicConfig,
  getTraceDetail,
  isTraceApiReachable,
} from '@/server/trace-backend';

export const dynamic = 'force-dynamic';

interface DetailPageProps {
  params: Promise<{ group: string; slug: string; id: string }>;
}

export default async function TraceDetailPage({ params }: DetailPageProps) {
  const { group, slug, id } = await params;
  if (group !== 'traceability' || (slug !== 'database' && slug !== 'station')) notFound();

  const [session, config, health, context] = await Promise.all([
    getTraceSession(),
    getPublicConfig(),
    getHealth(),
    readOperatorContext(),
  ]);
  const { profile, remote } = session;
  if (!profile.authenticated || remote?.mustChangePassword) redirect('/login');

  if (slug === 'station') {
    const stationCode = decodeURIComponent(id).trim().toUpperCase();
    const allowed =
      profile.permissions.includes('station.all') || profile.permissions.includes(`station:${stationCode}`);
    if (!allowed) redirect('/');

    const online = await isTraceApiReachable();
    if (!online) {
      return (
        <AppShell
          profile={profile}
          companyName={config.companyName}
          subtitle={config.subtitle}
          logoDataUrl={config.logoDataUrl}
          health={health}
          stations={config.ngStations}
        >
          <ApiOfflineNotice origin={TRACE_API_ORIGIN} />
        </AppShell>
      );
    }

    const [summary, stations] = await Promise.all([
      getNgSummary(context, stationCode),
      getNgStations(context),
    ]);

    return (
      <AppShell
        profile={profile}
        companyName={config.companyName}
        subtitle={config.subtitle}
        logoDataUrl={config.logoDataUrl}
        health={health}
        stations={config.ngStations}
      >
        <StationScanWorkspace
          stationCode={stationCode}
          initialSummary={summary}
          initialStations={stations}
          contextVersion={session.production?.contextVersion ?? null}
          production={session.production}
          permissions={profile.permissions}
        />
      </AppShell>
    );
  }

  if (!profile.permissions.includes(PERMISSIONS.history)) redirect('/');

  const online = await isTraceApiReachable();
  let detail = null;
  if (online) {
    try {
      detail = await getTraceDetail(id, context);
    } catch {
      // 403 (tanpa hak history.read) / 500 diperlakukan sebagai "tidak dapat ditampilkan".
      detail = null;
    }
  }

  return (
    <AppShell
      profile={profile}
      companyName={config.companyName}
      subtitle={config.subtitle}
      logoDataUrl={config.logoDataUrl}
      health={health}
      stations={config.ngStations}
    >
      {detail ? (
        <TraceDetailView detail={detail} />
      ) : !online ? (
        <ApiOfflineNotice origin={TRACE_API_ORIGIN} />
      ) : (
        <Panel title="Entitas tidak ditemukan">
          <EmptyState>
            Tidak ada serial number, inner box, atau outer box dengan kode <code>{id}</code>. Periksa kembali hasil scan
            atau kembali ke database traceability.
          </EmptyState>
          <div className="form-actions" style={{ justifyContent: 'center' }}>
            <Link href="/modules/traceability/database" className="hero-button ghost"
              style={{ borderColor: '#cbd5e1', color: '#161b41', padding: '8px 12px' }}>
              Kembali ke database
            </Link>
          </div>
        </Panel>
      )}
    </AppShell>
  );
}
