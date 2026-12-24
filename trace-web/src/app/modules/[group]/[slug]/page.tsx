import { notFound, redirect } from 'next/navigation';
import type { ReactNode } from 'react';
import type { LabelNamespace, ScanMode } from '@/types';
import { AppShell } from '@/components/layout/AppShell';
import { ApiOfflineNotice } from '@/components/ui/ApiOfflineNotice';
import { PackingHistory, PackingWorkspace } from '@/components/traceability/PackingWorkspace';
import { ExportStudioWorkspace } from '@/components/traceability/ExportStudioWorkspace';
import { getIsoDate, shiftIso } from '@/lib/datetime';
import { getNavLabelBySlug } from '@/lib/navigation';
import { LabelStockWorkspace } from '@/components/traceability/LabelStockWorkspace';
import { NgReworkWorkspace, type NgWorkspaceView } from '@/components/traceability/NgReworkWorkspace';
import { ScanWorkspace } from '@/components/traceability/ScanWorkspace';
import { PERMISSIONS, getTraceSession, readOperatorContext } from '@/server/session';
import {
  TRACE_API_ORIGIN,
  getDailySummary,
  getHealth,
  getLabelSummary,
  getNgStations,
  getNgSummary,
  getPublicConfig,
  getScanState,
  isTraceApiReachable,
  listRecords,
} from '@/server/trace-backend';

export const dynamic = 'force-dynamic';

interface ModulePageProps {
  params: Promise<{ group: string; slug: string }>;
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}

const VALID_SLUGS = [
  'station',
  'repair',
  'final-inspection',
  'pairing-sn',
  'scan-ng',
  'rework',
  'ok-akhir',
  'scan',
  'quarantine',
  'database',
  'reports',
  'labels',
  'packing-inner',
  'packing-outer',
  'packing',
];

const NG_VIEW_BY_SLUG: Record<'scan-ng' | 'repair' | 'final-inspection', NgWorkspaceView> = {
  'scan-ng': 'ng',
  repair: 'repair',
  'final-inspection': 'pairing',
};

function firstValue(value: string | string[] | undefined): string {
  if (Array.isArray(value)) return value[0] ?? '';
  return value ?? '';
}

function parseMode(value: string): ScanMode {
  const normalized = value.toUpperCase();
  return normalized === 'NG' || normalized === 'REWORK' ? normalized : 'OK';
}

function parseNamespace(value: string): LabelNamespace {
  const normalized = value.trim().toUpperCase();
  return normalized === 'INNER' || normalized === 'OUTER' ? normalized : 'INT';
}

export default async function ModulePage({ params, searchParams }: ModulePageProps) {
  const { group, slug } = await params;
  const query = await searchParams;

  if (group !== 'traceability') notFound();
  if (!VALID_SLUGS.includes(slug)) notFound();

  if (slug === 'quarantine') redirect('/modules/traceability/scan-ng');
  if (slug === 'rework') redirect('/modules/traceability/repair');
  if (slug === 'ok-akhir' || slug === 'pairing-sn') redirect('/modules/traceability/final-inspection');

  const [session, config, health, context] = await Promise.all([
    getTraceSession(),
    getPublicConfig(),
    getHealth(),
    readOperatorContext(),
  ]);
  const { profile, remote } = session;
  if (!profile.authenticated || remote?.mustChangePassword) redirect('/login');

  if (slug === 'scan' && remote) redirect('/modules/traceability/final-inspection');

  if (slug === 'station') {
    const stations = config.ngStations.filter((st) => st.id.toUpperCase() !== 'ST-09');
    const firstAllowed = stations.find(
      (st) => profile.permissions.includes('station.all') || profile.permissions.includes(`station:${st.id.toUpperCase()}`),
    );
    if (firstAllowed) redirect(`/modules/traceability/station/${encodeURIComponent(firstAllowed.id.toUpperCase())}`);
    redirect('/');
  }

  const shell = (children: ReactNode) => (
    <AppShell
      profile={profile}
      companyName={config.companyName}
      subtitle={config.subtitle}
      logoDataUrl={config.logoDataUrl}
      health={health}
      stations={config.ngStations}
    >
      {children}
    </AppShell>
  );

  if ((slug === 'scan' || slug === 'ok-akhir') && !remote) {
    if (!profile.permissions.includes(PERMISSIONS.write)) redirect('/');
    if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);
    const snapshot = await getScanState(context);
    return shell(<ScanWorkspace initialSnapshot={snapshot} initialMode={parseMode(firstValue(query.mode))} />);
  }

  if (slug === 'packing') {
    if (profile.permissions.includes('scan.inner')) redirect('/modules/traceability/packing-inner');
    if (profile.permissions.includes('scan.outer')) redirect('/modules/traceability/packing-outer');
    redirect('/');
  }

  if (slug === 'packing-inner' || slug === 'packing-outer') {
    const kind = slug === 'packing-inner' ? 'inner' : 'outer';
    if (!profile.permissions.includes(`scan.${kind}`)) redirect('/');
    if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);
    const capacity =
      kind === 'inner'
        ? (session.production?.innerCapacity || config.innerCap)
        : (session.production?.outerCapacity || config.outerCap);
    return shell(
      <PackingWorkspace
        production={session.production}
        kind={kind}
        configuredCapacity={capacity}
        title={getNavLabelBySlug(slug, kind === 'inner' ? 'Packing Inner' : 'Packing Outer')}
      />,
    );
  }

  // Fase 3: layar Pos Scan NG, Pos Repair, dan Final Station Inspection sebagai menu mandiri.
  if (slug === 'scan-ng' || slug === 'repair' || slug === 'final-inspection') {
    const allowed =
      slug === 'final-inspection'
        ? profile.permissions.includes('scan.unit')
        : slug === 'scan-ng'
          ? profile.permissions.includes('ng.record')
          : profile.permissions.includes('repair.record');
    if (!allowed) redirect('/');
    if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);
    const [summary, stations] = await Promise.all([
      getNgSummary(context),
      getNgStations(context),
    ]);
    return shell(
      <NgReworkWorkspace
        view={NG_VIEW_BY_SLUG[slug]}
        pageTitle={getNavLabelBySlug(
          slug,
          slug === 'scan-ng'
            ? 'Pos Scan NG'
            : slug === 'repair'
              ? 'Pos Repair'
              : 'Final Station Inspection',
        )}
        initialRef={firstValue(query.ref)}
        initialSummary={summary}
        initialStations={stations}
        contextVersion={session.production?.contextVersion ?? null}
        production={session.production}
        reworkActions={config.reworks}
      />,
    );
  }

  // Fase 2: layar stok label (INT, INNER, OUTER terpisah) — butuh hak generate/cetak, produksi, atau riwayat.
  if (slug === 'labels') {
    if (!profile.authenticated) redirect('/login');
    const canManage =
      profile.permissions.includes(PERMISSIONS.label) ||
      profile.permissions.includes('production.manage');
    if (!canManage && !profile.permissions.includes(PERMISSIONS.history)) redirect('/');
    if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);
    const initialNamespace = parseNamespace(firstValue(query.ns));
    const stock = await getLabelSummary(context, initialNamespace);
    return shell(
      <LabelStockWorkspace
        initialSummary={stock}
        initialNamespace={initialNamespace}
        canManage={canManage}
        title={getNavLabelBySlug('labels', 'Generate ID')}
      />,
    );
  }

  // Fase 1: seluruh layar baca-data menuntut sesi login + hak riwayat dari backend.
  if (!profile.authenticated) redirect('/login');
  if (!profile.permissions.includes(PERMISSIONS.history)) redirect('/');

  if (slug === 'database') {
    if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);
    return shell(
      <PackingHistory
        initialSearch={firstValue(query.search)}
        title={getNavLabelBySlug('database', 'Riwayat Unit')}
      />,
    );
  }

  if (!(await isTraceApiReachable())) return shell(<ApiOfflineNotice origin={TRACE_API_ORIGIN} />);

  const reportDate = firstValue(query.date) || shiftIso(getIsoDate(), -1);
  const [data, summary] = await Promise.all([
    listRecords({ search: '', date: reportDate, status: 'ALL', page: 1, pageSize: 250 }, context),
    getDailySummary(context, reportDate),
  ]);
  return shell(
    <ExportStudioWorkspace
      initialData={data}
      initialDate={reportDate}
      initialSummary={summary}
      title={getNavLabelBySlug('reports', 'Laporan Harian')}
      companyName={config.companyName}
      templates={config.exportTemplates}
    />,
  );
}
