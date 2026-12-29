-- Migrasi 0100: khusus Web 2 (branch web-simple). Nomor 0100+ dipakai agar tidak bentrok
-- dengan migrasi main (0013, 0014, ...).

-- 1. ST-09 kembali menjadi pilihan pos asal defect pada Scan NG.
UPDATE stages SET status = 'ACTIVE' WHERE id = 'st-09' AND code = 'ST-09';

-- 2. Label Inner/Outer manual tanpa batch mulai 500001 agar tidak kembar dengan Web 1.
INSERT INTO label_sequences (name, next_value, updated_at_utc)
VALUES ('INNER', 500001, CAST(CURRENT_TIMESTAMP AS TEXT)),
       ('OUTER', 500001, CAST(CURRENT_TIMESTAMP AS TEXT))
ON CONFLICT (name) DO UPDATE
SET next_value = GREATEST(label_sequences.next_value, EXCLUDED.next_value);

-- 3. Scan per pos tidak dipakai di Web 2.
DELETE FROM account_permissions WHERE permission = 'station.all' OR permission LIKE 'station:%';
