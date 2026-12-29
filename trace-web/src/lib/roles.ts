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
  { label: 'Operator Scan NG', permissions: ['ng.record'] },
  { label: 'Operator Rework Selesai', permissions: ['repair.record'] },
  { label: 'Operator OK Akhir', permissions: ['scan.unit'] },
  { label: 'Operator Packing Inner', permissions: ['scan.inner'] },
  { label: 'Operator Packing Outer', permissions: ['scan.outer'] },
  { label: 'Petugas Generate ID', permissions: ['print.manage'] },
  { label: 'Pembaca Riwayat', permissions: ['history.read'] },
];

export function matchingRole(permissions: string[]): RolePreset | undefined {
  return ROLE_PRESETS.find(
    (role) =>
      role.permissions.length === permissions.length &&
      role.permissions.every((permission) => permissions.includes(permission)),
  );
}
