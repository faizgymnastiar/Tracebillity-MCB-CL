import type { PermissionOption } from '@/types';

export interface RolePreset {
  label: string;
  permissions: string[];
}

export const ROLE_PRESETS: RolePreset[] = [
  {
    label: 'Super Admin',
    permissions: [
      'admin.accounts',
      'admin.master',
      'production.manage',
      'station.all',
      'ng.record',
      'repair.record',
      'scan.unit',
      'scan.inner',
      'scan.outer',
      'print.manage',
      'history.read',
    ],
  },
  { label: 'Leader Produksi (WO & Line)', permissions: ['production.manage', 'print.manage', 'history.read'] },
  { label: 'Admin Akun', permissions: ['admin.accounts'] },
  { label: 'Admin Master', permissions: ['admin.master'] },
  { label: 'Operator Semua Station (Scan OK)', permissions: ['station.all'] },
  { label: 'Operator Pos Scan NG', permissions: ['ng.record'] },
  { label: 'Operator Pos Repair', permissions: ['repair.record'] },
  { label: 'Operator Final Station Inspection', permissions: ['scan.unit'] },
  { label: 'Operator Packing Inner', permissions: ['scan.inner'] },
  { label: 'Operator Packing Outer', permissions: ['scan.outer'] },
  { label: 'Petugas Generate ID', permissions: ['print.manage'] },
  { label: 'Pembaca Riwayat', permissions: ['history.read'] },
];

export function buildRolePresets(availablePermissions: PermissionOption[]): RolePreset[] {
  const stationPresets = availablePermissions
    .filter((item) => item.key.startsWith('station:'))
    .map((item) => ({
      label: item.label,
      permissions: [item.key],
    }));
  return [...ROLE_PRESETS, ...stationPresets];
}

export function matchingRole(permissions: string[], availablePermissions: PermissionOption[] = []) {
  const allPresets = availablePermissions.length > 0 ? buildRolePresets(availablePermissions) : ROLE_PRESETS;
  const exact = allPresets.find(
    (role) =>
      role.permissions.length === permissions.length &&
      role.permissions.every((permission) => permissions.includes(permission)),
  );
  if (exact) return exact;
  if (permissions.length === 1 && permissions[0].startsWith('station:')) {
    return { label: `Operator Station ${permissions[0].slice(8)}`, permissions };
  }
  return undefined;
}
