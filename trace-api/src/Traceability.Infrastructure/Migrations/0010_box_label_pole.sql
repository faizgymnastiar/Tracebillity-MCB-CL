-- Migrasi 0010: label INNER/OUTER diterbitkan per Pole (1P/3P/...). Payload baru berbentuk
-- INNER:1P:000001; batch lama tanpa pole tetap sah dengan pole_code kosong.
ALTER TABLE label_batches
    ADD COLUMN IF NOT EXISTS pole_code TEXT NOT NULL DEFAULT '';
