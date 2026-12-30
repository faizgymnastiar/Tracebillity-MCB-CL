'use client';

import { useState } from 'react';
import { cn } from '@/lib/cn';
import { PageHeader } from '@/components/ui/SharedUi';
import { AccountsPanel } from '@/components/admin/AccountsPanel';
import { MasterProductionPanel } from '@/components/admin/MasterProductionPanel';

type AdminTab = 'akun' | 'masterprod';

const TABS: Array<{ id: AdminTab; label: string; hint: string }> = [
  { id: 'masterprod', label: 'Master produksi', hint: 'SKU, kode material PLN, isi kemasan, shift, line, pos, dan defect' },
  { id: 'akun', label: 'Akun & izin', hint: 'Akun login, hak operasi, dan sesi aktif' },
];

/** Pengaturan yang dipakai Web 2: master produksi dan akun. Brand, teks UI, dan format kode tidak bisa diubah. */
export function SuperAdminWorkspace({ canManageAccounts }: { canManageAccounts: boolean }) {
  const [tab, setTab] = useState<AdminTab>('masterprod');

  return (
    <>
      <PageHeader
        eyebrow="GOVERNANCE • SUPER ADMIN"
        title="Super Admin Studio"
        description="Kelola master produksi serta akun dan hak operasi."
      />
      <div className="seg-tabs" role="tablist" aria-label="Bagian pengaturan">
        {TABS.filter((item) => item.id !== 'akun' || canManageAccounts).map((item) => (
          <button
            key={item.id}
            type="button"
            role="tab"
            aria-selected={tab === item.id}
            className={cn('seg-tab', tab === item.id && 'active')}
            onClick={() => setTab(item.id)}
            title={item.hint}
          >
            {item.label}
          </button>
        ))}
      </div>
      {tab === 'akun' && canManageAccounts ? <AccountsPanel /> : <MasterProductionPanel />}
    </>
  );
}
