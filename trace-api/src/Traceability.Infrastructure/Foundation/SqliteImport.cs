using Microsoft.Data.Sqlite;
using Npgsql;
using NpgsqlTypes;

namespace Traceability.Infrastructure.Foundation;

public static class SqliteImport
{
    // Foreign keys require parents before children. Schema versions belong to the target.
    private static readonly string[] Tables =
    [
        "accounts", "account_permissions", "auth_sessions", "product_families", "product_poles", "product_skus",
        "shifts", "lines", "stages", "defects", "production_sessions", "work_orders",
        "label_sequences", "label_batches", "ng_labels", "print_jobs", "print_job_labels",
        "units", "unit_ng_events", "unit_rework_events", "unit_ok_scans", "scan_request_keys",
        "packing_boxes", "packing_units", "packing_inners", "usb_print_dispatch",
    ];

    private static readonly HashSet<string> SeedTables =
        ["product_families", "product_poles", "product_skus", "shifts", "lines", "stages", "defects", "label_sequences"];

    public static IReadOnlyDictionary<string, int> Run(TraceDb target, string sourcePath)
    {
        using var destination = target.OpenConnection();
        if (destination is not NpgsqlConnection postgres)
            throw new InvalidOperationException("Import SQLite memerlukan target PostgreSQL.");
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
        }.ToString());
        source.Open();
        using var snapshot = source.BeginTransaction(deferred: true);
        using var transaction = Sql.BeginWrite(postgres);

        foreach (var table in Tables.Where(table => !SeedTables.Contains(table)))
        {
            if (Sql.ScalarLong(postgres, $"SELECT COUNT(*) FROM {table};") != 0)
                throw new InvalidOperationException($"Import memerlukan target baru. Tabel {table} sudah berisi data.");
        }
        // Keep the sequence floor even if the target has a reconciled ledger.
        var sequenceFloor = Sql.ScalarLong(postgres, "SELECT next_value FROM label_sequences WHERE name = 'NG';");
        foreach (var table in Enumerable.Reverse(Tables).Where(SeedTables.Contains))
            Sql.Execute(postgres, $"DELETE FROM {table};");

        var counts = new Dictionary<string, int>();
        foreach (var table in Tables)
        {
            using var select = source.CreateCommand();
            select.Transaction = (SqliteTransaction)snapshot;
            select.CommandText = $"SELECT * FROM {table};";
            using var reader = select.ExecuteReader();
            using var insert = postgres.CreateCommand();
            insert.Transaction = (NpgsqlTransaction)transaction;
            var columns = Enumerable.Range(0, reader.FieldCount)
                .Select(i => "\"" + reader.GetName(i).Replace("\"", "\"\"") + "\"");
            var placeholders = Enumerable.Range(1, reader.FieldCount).Select(i => $"${i}");
            insert.CommandText = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", placeholders)});";
            for (var i = 0; i < reader.FieldCount; i++) insert.Parameters.Add(new NpgsqlParameter());

            var count = 0;
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var parameter = insert.Parameters[i];
                    parameter.NpgsqlDbType = reader.GetDataTypeName(i).ToUpperInvariant() switch
                    {
                        "INTEGER" or "BIGINT" => NpgsqlDbType.Bigint,
                        _ => NpgsqlDbType.Text,
                    };
                    parameter.Value = reader.GetValue(i);
                }
                insert.ExecuteNonQuery();
                count++;
            }
            counts.Add(table, count);
        }
        Sql.Execute(postgres, """
            UPDATE label_sequences SET next_value = GREATEST(next_value, @floor,
                (SELECT COALESCE(MAX(seq), 0) + 1 FROM ng_labels WHERE namespace = 'NG')) WHERE name = 'NG';
            INSERT INTO label_sequences (name, next_value, updated_at_utc)
            VALUES
                ('INT', COALESCE((SELECT MAX(seq) + 1 FROM ng_labels WHERE namespace = 'INT'), 1), CAST(CURRENT_TIMESTAMP AS TEXT)),
                ('INNER', COALESCE((SELECT MAX(seq) + 1 FROM ng_labels WHERE namespace = 'INNER'), 1), CAST(CURRENT_TIMESTAMP AS TEXT)),
                ('OUTER', COALESCE((SELECT MAX(seq) + 1 FROM ng_labels WHERE namespace = 'OUTER'), 1), CAST(CURRENT_TIMESTAMP AS TEXT))
            ON CONFLICT (name) DO NOTHING;
            """, ("@floor", sequenceFloor));
        transaction.Commit();
        return counts;
    }
}
