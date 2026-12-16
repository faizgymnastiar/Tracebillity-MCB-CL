-- Migrasi 0008: penyimpanan persisten konfigurasi Super Admin Studio (InnerCap, OuterCap, SnPattern, dsb.) di PostgreSQL.

CREATE TABLE IF NOT EXISTS app_settings (
    key            TEXT PRIMARY KEY,
    payload_json   TEXT NOT NULL,
    updated_at_utc TEXT NOT NULL
);
