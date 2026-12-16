-- Migrasi 0007: pemisahan stok & sequence label untuk NG, INNER, dan OUTER + sinkronisasi packing_boxes.

-- 1. Sequence nomor urut bersifat per namespace (NG, INNER, OUTER), bukan satu kolom seq global.
ALTER TABLE ng_labels DROP CONSTRAINT IF EXISTS ng_labels_seq_key;
ALTER TABLE ng_labels ADD CONSTRAINT uq_ng_labels_namespace_seq UNIQUE (namespace, seq);

CREATE INDEX IF NOT EXISTS idx_label_batches_ns_created ON label_batches (namespace, created_at_utc DESC);
CREATE INDEX IF NOT EXISTS idx_ng_labels_ns_status ON ng_labels (namespace, status, created_at_utc);

-- 2. Inisialisasi sequence INNER & OUTER dengan menjaga lantai di atas box yang sudah pernah tercatat.
INSERT INTO label_sequences (name, next_value, updated_at_utc)
VALUES (
    'INNER',
    GREATEST(
        1,
        COALESCE((
            SELECT MAX(CAST(SUBSTRING(qr FROM '^INNER:([0-9]+)$') AS BIGINT)) + 1
            FROM packing_boxes
            WHERE kind = 'INNER' AND qr ~ '^INNER:[0-9]+$'
        ), 1),
        COALESCE((SELECT MAX(seq) + 1 FROM ng_labels WHERE namespace = 'INNER'), 1)
    ),
    CAST(CURRENT_TIMESTAMP AS TEXT)
)
ON CONFLICT (name) DO UPDATE
SET next_value = GREATEST(label_sequences.next_value, EXCLUDED.next_value);

INSERT INTO label_sequences (name, next_value, updated_at_utc)
VALUES (
    'OUTER',
    GREATEST(
        1,
        COALESCE((
            SELECT MAX(CAST(SUBSTRING(qr FROM '^OUTER:([0-9]+)$') AS BIGINT)) + 1
            FROM packing_boxes
            WHERE kind = 'OUTER' AND qr ~ '^OUTER:[0-9]+$'
        ), 1),
        COALESCE((SELECT MAX(seq) + 1 FROM ng_labels WHERE namespace = 'OUTER'), 1)
    ),
    CAST(CURRENT_TIMESTAMP AS TEXT)
)
ON CONFLICT (name) DO UPDATE
SET next_value = GREATEST(label_sequences.next_value, EXCLUDED.next_value);

-- 3. Sinkronkan status label stok yang sudah terpakai pada packing_boxes.
UPDATE ng_labels l
SET status = 'BOUND',
    bound_serial = COALESCE(
        (SELECT b.wo || ' → ' || pi.outer_qr FROM packing_boxes b
         JOIN packing_inners pi ON pi.inner_qr = b.qr WHERE b.qr = l.payload),
        (SELECT b.wo FROM packing_boxes b WHERE b.qr = l.payload)
    ),
    bound_at_utc = COALESCE(l.bound_at_utc, b.opened_at)
FROM packing_boxes b
WHERE l.payload = b.qr
  AND l.namespace = b.kind
  AND l.status = 'AVAILABLE';
