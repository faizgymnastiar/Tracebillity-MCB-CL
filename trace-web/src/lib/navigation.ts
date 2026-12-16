import type { NavGroupConfig, NavItemConfig } from '@/types';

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
        description: 'Ringkasan output harian dan akses cepat gerbang scan',
      },
    ],
  },
  {
    id: 'traceability',
    label: 'TRACEABILITY',
    defaultOpen: true,
    items: [
      {
        slug: 'ok-akhir',
        label: 'OK Akhir',
        href: '/modules/traceability/ok-akhir',
        icon: 'check',
        requiredPermission: 'scan.unit',
        apiEndpoint: '/api/v1/ng/summary',
        description: 'Kunci hasil scan OK akhir dengan serial atau pasangan label',
      },
      {
        slug: 'scan-ng',
        label: 'Scan NG',
        href: '/modules/traceability/scan-ng',
        icon: 'warning',
        requiredPermission: 'ng.record',
        apiEndpoint: '/api/v1/ng/summary',
        description: 'Catat unit NG ke karantina dengan label QR internal',
      },
      {
        slug: 'rework',
        label: 'Rework Selesai',
        href: '/modules/traceability/rework',
        icon: 'refresh',
        requiredPermission: 'ng.record',
        apiEndpoint: '/api/v1/ng/summary',
        description: 'Catat penyelesaian perbaikan unit sebelum uji ulang',
      },
      {
        slug: 'labels',
        label: 'Generate ID',
        href: '/modules/traceability/labels',
        icon: 'print',
        requiredPermission: 'traceability.label',
        apiEndpoint: '/api/v1/labels/batches',
        description: 'Generate ID, batch, dan stok QR terpisah untuk Label NG, Inner Box, dan Outer Box',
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
        description: 'Penelusuran serial number, inner box, dan outer box',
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
        description: 'Kontrol brand, format kode, printer, dan master data',
      },
    ],
  },
];

export function findNavItemBySlug(slug: string): NavItemConfig | undefined {
  for (const group of NAVIGATION_GROUPS) {
    const found = group.items.find((item) => item.slug === slug);
    if (found) return found;
  }
  return undefined;
}

export function getNavLabelBySlug(slug: string, fallback: string): string {
  return findNavItemBySlug(slug)?.label ?? fallback;
}
