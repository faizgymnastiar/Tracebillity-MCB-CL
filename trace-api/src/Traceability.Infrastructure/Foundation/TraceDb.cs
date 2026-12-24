using System.Reflection;
using System.Text;
using System.Data.Common;
using Npgsql;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>Konfigurasi database fondasi — seluruhnya dapat diset lewat environment.</summary>
public sealed class TraceDbOptions
{
    /// <summary>Connection string PostgreSQL (Npgsql). Wajib diisi.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Bila true, semua endpoint operasi mewajibkan sesi login + izin.</summary>
    public bool AuthEnforced { get; set; } = true;

    public string? BootstrapAdminEmail { get; set; }
    public string? BootstrapAdminPassword { get; set; }
    public int SessionLifetimeHours { get; set; } = 12;

    /// <summary>Fase 2: batas terukur jumlah label per permintaan generate/job cetak.</summary>
    public int LabelMaxPerRequest { get; set; } = 10000;

    /// <summary>Fase 3: batas percobaan rework per unit (default tiga, SSOT §5).</summary>
    public int NgMaxAttempts { get; set; } = 3;

    /// <summary>
    /// Lokasi catatan penerbitan label (ledger), di luar database, sehingga backup DB
    /// yang tertinggal tetap dapat direkonsiliasi terhadap ledger yang lebih baru.
    /// </summary>
    public string? LabelLedgerPath { get; set; }

    /// <summary>Path ledger penerbitan label, relatif terhadap content root bila tidak absolut.</summary>
    public string ResolvedLedgerPath(string contentRoot)
    {
        var raw = string.IsNullOrWhiteSpace(LabelLedgerPath) ? "data/label-issuance.log" : LabelLedgerPath.Trim();
        return System.IO.Path.IsPathRooted(raw)
            ? raw
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(contentRoot,
                raw.Replace('/', System.IO.Path.DirectorySeparatorChar)));
    }
}

/// <summary>Titik tunggal akses ke database PostgreSQL fondasi.</summary>
public sealed class TraceDb : IDisposable
{
    private readonly TraceDbOptions _options;
    private readonly string _description;
    private readonly NpgsqlDataSource _postgres;

    public TraceDb(TraceDbOptions options, string contentRoot)
    {
        _options = options;
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
            throw new InvalidOperationException("Trace:Db:ConnectionString wajib diisi (PostgreSQL).");
        var builder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
        _description = $"postgresql://{builder.Host}:{builder.Port}/{builder.Database}";
        _postgres = NpgsqlDataSource.Create(options.ConnectionString);
    }

    public TraceDbOptions Options => _options;

    /// <summary>Lokasi database tanpa kredensial (untuk log/diagnosis).</summary>
    public string DatabasePath => _description;

    public DbConnection OpenConnection() => _postgres.OpenConnection();

    public void Dispose() => _postgres.Dispose();

    /// <summary>Jalankan migrasi terversi. Aman dipanggil berulang (idempoten).</summary>
    public IReadOnlyList<string> Initialize()
    {
        using var connection = OpenConnection();

        using (var transaction = Sql.BeginWrite(connection))
        {
            Sql.Execute(connection, """
                CREATE TABLE IF NOT EXISTS schema_versions (version TEXT PRIMARY KEY, applied_at_utc TEXT NOT NULL);
                """);
            Sql.Execute(connection, """
                CREATE OR REPLACE FUNCTION trace_wib_day(value text) RETURNS text
                LANGUAGE sql STABLE STRICT AS $$
                    SELECT to_char(value::timestamptz AT TIME ZONE 'Asia/Jakarta', 'YYYY-MM-DD')
                $$;
                """);
            transaction.Commit();
        }

        return MigrationRunner.ApplyAll(connection);
    }
}

/// <summary>
/// Menerapkan skrip SQL tertanam sesuai urutan nama. Versi yang sudah tercatat
/// di schema_versions dilewati, sehingga migrasi dapat dijalankan ulang tanpa
/// seed ganda.
/// </summary>
internal static class MigrationRunner
{
    private const string ResourceFolder = "Migrations";

    public static IReadOnlyList<string> ApplyAll(DbConnection connection)
    {
        var applied = new List<string>();
        var scripts = DiscoverScripts();

        foreach (var (version, sql) in scripts)
        {
            using var transaction = Sql.BeginWrite(connection);
            if (Sql.ScalarLong(connection, "SELECT COUNT(*) FROM schema_versions WHERE version = @version;",
                    ("@version", version)) > 0) continue;
            using (var run = connection.CreateCommand())
            {
                run.Transaction = transaction;
                run.CommandText = sql;
                run.ExecuteNonQuery();
            }

            using (var log = connection.CreateCommand())
            {
                log.Transaction = transaction;
                log.CommandText =
                    "INSERT INTO schema_versions (version, applied_at_utc) VALUES (@version, @appliedAt);";
                Sql.Bind(log, ("@version", version), ("@appliedAt", DateTimeOffset.UtcNow.ToString("O")));
                log.ExecuteNonQuery();
            }

            transaction.Commit();
            applied.Add(version);
        }

        return applied;
    }

    private static IEnumerable<(string Version, string Sql)> DiscoverScripts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var results = new List<(string, string)>();

        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(name => name.Contains($".{ResourceFolder}.", StringComparison.Ordinal)
                                    && name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(name => name, StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            // Nama resource: Traceability.Infrastructure.Migrations.0001_foundation.sql
            var scriptName = resource.Split('.')[^2];
            var version = scriptName.Split('_')[0];
            results.Add((version, reader.ReadToEnd()));
        }

        return results;
    }
}
