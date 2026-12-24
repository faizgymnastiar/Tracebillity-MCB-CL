import type { NavGroupConfig, NavItemConfig, NgStation } from '@/types';
import { DEFAULT_CONFIG } from '@/lib/config';

export const FINAL_INSPECTION_ITEM: NavItemConfig = {
  slug: 'final-inspection',
  label: 'Final Station Inspection',
  href: '/modules/traceability/final-inspection',
  icon: 'check',
  requiredPermission: 'scan.unit',
  apiEndpoint: '/api/v1/ng/summary',
  description: 'Inspeksi akhir pasca ST-08 Laser QR: validasi OK & pairing ID Internal dengan SN PLN',
};

export const NAVIGATION_GROUPS: NavGroupConfig[] = [
  {
    id: 'overview',
    label: 'OVERVIEW',
    defaultOpen: true,
    items: [
      {
        slug: 'home',
        label: 'Control Room',
        href: '/',
        icon: 'home',
        requiredPermission: 'traceability.view',
        apiEndpoint: '/api/v1/traceability/daily-summary',
        description: 'Ringkasan output harian, sesi Line, dan akses cepat modul',
      },
    ],
  },
  {
    id: 'pos-ng',
    label: 'POS NG',
    defaultOpen: true,
    items: [
      {
        slug: 'scan-ng',
        label: 'Pos Scan NG',
        href: '/modules/traceability/scan-ng',
        icon: 'warning',
        requiredPermission: 'ng.record',
        apiEndpoint: '/api/v1/ng/summary',
        description: 'Pos terpisah untuk mencatat unit NG yang disisihkan dari line',
      },
    ],
  },
  {
    id: 'pos-repair',
    label: 'POS REPAIR',
    defaultOpen: true,
    items: [
      {
        slug: 'repair',
        label: 'Pos Repair',
        href: '/modules/traceability/repair',
        icon: 'refresh',
        requiredPermission: 'repair.record',
        apiEndpoint: '/api/v1/ng/summary',
        description: 'Catat perbaikan unit NG sebelum uji ulang di station gagal',
      },
    ],
  },
  {
    id: 'traceability',
    label: 'PACKING & TRACEABILITY',
    defaultOpen: true,
    items: [
      {
        slug: 'labels',
        label: 'Generate ID',
        href: '/modules/traceability/labels',
        icon: 'print',
        requiredPermission: 'traceability.label',
        apiEndpoint: '/api/v1/labels/batches',
        description: 'Batch & cetak QR ID Internal, Inner Box, dan Outer Box',
      },
      {
        slug: 'packing-inner',
        label: 'Packing Inner',
        href: '/modules/traceability/packing-inner',
        icon: 'scan',
        requiredPermission: 'scan.inner',
        apiEndpoint: '/api/v1/packing/work-order',
        description: 'Pindai serial unit OK akhir ke dalam kemasan inner box',
      },
      {
        slug: 'packing-outer',
        label: 'Packing Outer',
        href: '/modules/traceability/packing-outer',
        icon: 'scan',
        requiredPermission: 'scan.outer',
        apiEndpoint: '/api/v1/packing/work-order',
        description: 'Pindai QR inner box tertutup ke dalam kemasan outer box',
      },
      {
        slug: 'database',
        label: 'Riwayat Unit',
        href: '/modules/traceability/database',
        icon: 'database',
        requiredPermission: 'traceability.history',
        apiEndpoint: '/api/v1/packing/history',
        description: 'Penelusuran ID Internal, serial number, inner box, dan outer box',
      },
      {
        slug: 'reports',
        label: 'Laporan Harian',
        href: '/modules/traceability/reports',
        icon: 'report',
        requiredPermission: 'traceability.history',
        apiEndpoint: '/api/v1/traceability/daily-summary',
        description: 'Rekap produksi harian, yield, dan ekspor data',
      },
    ],
  },
  {
    id: 'governance',
    label: 'GOVERNANCE',
    items: [
      {
        slug: 'super-admin',
        label: 'Super Admin Studio',
        href: '/super-admin',
        icon: 'admin',
        requiredPermission: 'gov.admin',
        apiEndpoint: '/api/v1/config',
        description: 'Kontrol brand, format kode, printer, akun, dan master data',
      },
    ],
  },
];

function hasPermission(permissions: string[], required: string): boolean {
  return permissions.includes(required);
}

export function buildNavigationGroups(
  permissions: string[],
  stations: NgStation[] = DEFAULT_CONFIG.ngStations,
): NavGroupConfig[] {
  const activeStations = (stations.length > 0 ? stations : DEFAULT_CONFIG.ngStations)
    .filter((station) => station.id.toUpperCase() !== 'ST-09');

  const hasAllStations = permissions.includes('station.all');
  const stationItems: NavItemConfig[] = activeStations
    .filter((station) => hasAllStations || permissions.includes(`station:${station.id.toUpperCase()}`))
    .map((station) => ({
      slug: `station-${station.id}`,
      label: station.label.replace(':', ' —'),
      href: `/modules/traceability/station/${encodeURIComponent(station.id.toUpperCase())}`,
      icon: 'scan',
      requiredPermission: `station:${station.id.toUpperCase()}`,
      apiEndpoint: `/api/v1/ng/summary?stationCode=${encodeURIComponent(station.id.toUpperCase())}`,
      description: `Scan OK menggunakan ID Internal pada ${station.label}`,
    }));

  if (hasPermission(permissions, FINAL_INSPECTION_ITEM.requiredPermission)) {
    stationItems.push(FINAL_INSPECTION_ITEM);
  }

  const groups: NavGroupConfig[] = [
    {
      ...NAVIGATION_GROUPS[0],
      items: NAVIGATION_GROUPS[0].items.filter((item) => hasPermission(permissions, item.requiredPermission)),
    },
  ];

  if (stationItems.length > 0) {
    groups.push({
      id: 'stations',
      label: 'STATION INSPEKSI',
      defaultOpen: true,
      items: stationItems,
    });
  }

  for (const group of NAVIGATION_GROUPS.slice(1)) {
    const items = group.items.filter((item) => hasPermission(permissions, item.requiredPermission));
    if (items.length > 0) {
      groups.push({ ...group, items });
    }
  }

  return groups.filter((group) => group.items.length > 0);
}

export function findNavItemBySlug(slug: string): NavItemConfig | undefined {
  if (slug === 'final-inspection' || slug === 'pairing-sn') return FINAL_INSPECTION_ITEM;
  for (const group of NAVIGATION_GROUPS) {
    const found = group.items.find((item) => item.slug === slug);
    if (found) return found;
  }
  return undefined;
}

export function getNavLabelBySlug(slug: string, fallback: string): string {
  return findNavItemBySlug(slug)?.label ?? fallback;
}
