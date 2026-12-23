-- Migrasi 0011: Alur scan OK/NG per station, sesi produksi bersama per Line,
-- Repair (boleh masuk WO yang sama), ID Internal (INT:), dan Pairing ID + SN.

-- 1. Nonaktifkan stage ST-09 (Scan & Packing) agar tidak menduplikasi menu Pairing SN & Packing.
UPDATE stages
SET status = 'INACTIVE'
WHERE id = 'st-09' AND code = 'ST-09';

-- 2. Inisialisasi sequence untuk ID Internal (INT).
INSERT INTO label_sequences (name, next_value, updated_at_utc)
VALUES ('INT', 1, CAST(CURRENT_TIMESTAMP AS TEXT))
ON CONFLICT (name) DO NOTHING;

-- 3. Penugasan Line pada akun & pilihan Line aktif pada sesi login.
ALTER TABLE accounts
    ADD COLUMN IF NOT EXISTS assigned_line_id TEXT REFERENCES lines (id);

ALTER TABLE auth_sessions
    ADD COLUMN IF NOT EXISTS selected_line_id TEXT REFERENCES lines (id);

-- Pastikan hanya ada satu sesi produksi aktif per Line.
WITH ranked AS (
    SELECT id, ROW_NUMBER() OVER (PARTITION BY line_id ORDER BY started_at_utc DESC, id DESC) AS rn
    FROM production_sessions
    WHERE ended_at_utc IS NULL
)
UPDATE production_sessions s
SET ended_at_utc = CAST(CURRENT_TIMESTAMP AS TEXT),
    active_work_order_id = NULL
FROM ranked r
WHERE s.id = r.id AND r.rn > 1;

CREATE INDEX IF NOT EXISTS idx_production_sessions_line_active
    ON production_sessions (line_id, ended_at_utc);

-- 4. Migrasi izin akun: Admin mendapat production.manage, station.all, repair.record;
-- pemegang ng.record dimigrasikan ke repair.record.
INSERT INTO account_permissions (account_id, permission)
SELECT DISTINCT ap.account_id, p.perm
FROM account_permissions ap
CROSS JOIN (VALUES ('production.manage'), ('station.all'), ('repair.record')) AS p(perm)
WHERE ap.permission IN ('admin.master', 'admin.accounts')
ON CONFLICT DO NOTHING;

INSERT INTO account_permissions (account_id, permission)
SELECT account_id, 'repair.record'
FROM account_permissions
WHERE permission = 'ng.record'
ON CONFLICT DO NOTHING;

DELETE FROM account_permissions
WHERE permission = 'ng.record'
  AND EXISTS (
      SELECT 1 FROM account_permissions ap2
      WHERE ap2.account_id = account_permissions.account_id
        AND ap2.permission = 'repair.record'
  );

-- 5. Perluas status unit untuk proses antar station dan kesiapan Pairing SN.
ALTER TABLE units
    ADD COLUMN IF NOT EXISTS next_stage_code TEXT;

ALTER TABLE units
    DROP CONSTRAINT IF EXISTS units_status_check;

ALTER TABLE units
    ADD CONSTRAINT units_status_check
    CHECK (status IN ('IN_PROGRESS', 'READY_PAIRING', 'NG_QUARANTINE', 'REWORK_RETEST', 'OK_FINAL', 'QC_HOLD'));

UPDATE units
SET next_stage_code = stage_code
WHERE next_stage_code IS NULL
  AND status IN ('NG_QUARANTINE', 'REWORK_RETEST')
  AND stage_code <> '';

CREATE INDEX IF NOT EXISTS idx_units_next_stage
    ON units (next_stage_code, status, last_event_at_utc DESC);

-- 6. Riwayat scan OK per station inspeksi.
CREATE TABLE IF NOT EXISTS unit_station_scans (
    id               TEXT PRIMARY KEY,
    unit_id          TEXT NOT NULL REFERENCES units (id),
    seq              INTEGER NOT NULL CHECK (seq > 0),
    label_id         TEXT NOT NULL,
    stage_id         TEXT NOT NULL,
    stage_code       TEXT NOT NULL,
    stage_name       TEXT NOT NULL,
    stage_seq        INTEGER NOT NULL,
    attempt_no       INTEGER NOT NULL DEFAULT 0,
    wo_id            TEXT,
    wo_number        TEXT,
    actor_account_id TEXT NOT NULL,
    actor_name       TEXT NOT NULL,
    shift_code       TEXT NOT NULL DEFAULT '',
    line_code        TEXT NOT NULL DEFAULT '',
    sku_code         TEXT NOT NULL DEFAULT '',
    family_code      TEXT NOT NULL DEFAULT '',
    session_id       TEXT NOT NULL DEFAULT '',
    note             TEXT NOT NULL DEFAULT '',
    occurred_at_utc  TEXT NOT NULL,
    UNIQUE (unit_id, seq)
);

CREATE INDEX IF NOT EXISTS idx_station_scans_unit
    ON unit_station_scans (unit_id, seq);

CREATE INDEX IF NOT EXISTS idx_station_scans_stage_time
    ON unit_station_scans (stage_code, occurred_at_utc DESC);

-- 7. Perluas mode scan OK akhir untuk Pairing ID Internal + SN PLN.
ALTER TABLE unit_ok_scans
    DROP CONSTRAINT IF EXISTS unit_ok_scans_mode_check;

ALTER TABLE unit_ok_scans
    ADD CONSTRAINT unit_ok_scans_mode_check
    CHECK (mode IN ('SERIAL_ONLY', 'REWORK_PAIR', 'INTERNAL_PAIR', 'REPAIR_PAIR'));
