using System.Security.Cryptography;
using System.Text;
using Traceability.Application;
using Traceability.Domain;

namespace Traceability.Infrastructure.Foundation;

/// <summary>
/// Login email/password dengan hash dari fasilitas autentikasi framework,
/// sesi server-side yang dapat diakhiri, dan provisioning admin awal
/// tanpa password bawaan (Fase 1 langkah 3).
/// </summary>
public sealed class AccountService : IAccountService
{
    private readonly AccountStore _store;
    private readonly MasterCatalogStore _catalog;
    private readonly IProductionSessionService _production;
    private readonly IPasswordHasher _hasher;
    private readonly TraceDbOptions _options;

    public AccountService(AccountStore store, MasterCatalogStore catalog, IProductionSessionService production,
        IPasswordHasher hasher, TraceDbOptions options)
    {
        _store = store;
        _catalog = catalog;
        _production = production;
        _hasher = hasher;
        _options = options;
    }

    public bool HasAnyAccount() => _store.HasAnyAccount();

    public LoginResultDto Login(string email, string password)
    {
        var normalizedEmail = (email ?? string.Empty).Trim();
        if (normalizedEmail.Length == 0 || string.IsNullOrEmpty(password))
        {
            throw FoundationErrors.BadRequest("LOGIN_INPUT", "Email dan password wajib diisi.");
        }

        var account = _store.FindByEmail(normalizedEmail);
        if (account is null || !_hasher.Verify(account.PasswordHash, password))
        {
            // Pesan generik: tidak membocorkan email mana yang terdaftar.
            throw FoundationErrors.BadRequest("LOGIN_DENIED", "Email atau password salah.");
        }

        if (!string.Equals(account.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw AccountServiceErrors.ForbiddenLoginDisabled();
        }

        var token = NewToken();
        var now = DateTimeOffset.UtcNow;
        var expires = now.AddHours(Math.Max(1, _options.SessionLifetimeHours));
        _store.InsertSession(new AuthSessionRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            AccountId = account.Id,
            TokenHash = HashToken(token),
            SelectedLineId = account.AssignedLineId,
            CreatedAtUtc = now.ToString("O"),
            ExpiresAtUtc = expires.ToString("O"),
            LastSeenAtUtc = now.ToString("O"),
        });

        var strictLine = !string.IsNullOrWhiteSpace(account.AssignedLineId);
        return new LoginResultDto
        {
            Token = token,
            ExpiresAtUtc = expires.ToString("O"),
            Profile = ToProfile(account, _production.GetCurrent(account.Id, account.AssignedLineId, strictLine)),
        };
    }

    public CallerPrincipal? ResolveSession(string? token, bool includeProduction = true)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        var session = _store.FindSessionByTokenHash(HashToken(token.Trim()));
        if (session is null) return null;

        if (session.RevokedAtUtc is not null)
        {
            throw FoundationErrors.Unauthorized("Sesi sudah diakhiri. Silakan login ulang.");
        }

        if (DateTimeOffset.TryParse(session.ExpiresAtUtc, out var expires) && expires <= DateTimeOffset.UtcNow)
        {
            throw FoundationErrors.Unauthorized("Sesi login sudah berakhir. Silakan login ulang.");
        }

        var account = _store.FindById(session.AccountId);
        if (account is null) return null;

        if (!string.Equals(account.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw AccountServiceErrors.ForbiddenLoginDisabled();
        }

        _store.TouchSession(session.Id, DateTimeOffset.UtcNow.ToString("O"));

        var strictLine = !string.IsNullOrWhiteSpace(account.AssignedLineId);
        var preferredLine = strictLine ? account.AssignedLineId : session.SelectedLineId;

        return new CallerPrincipal
        {
            AccountId = account.Id,
            Email = account.Email,
            FullName = account.FullName,
            MustChangePassword = account.MustChangePassword,
            SessionId = session.Id,
            AssignedLineId = account.AssignedLineId,
            SelectedLineId = session.SelectedLineId,
            Permissions = account.Permissions,
            Production = includeProduction ? _production.GetCurrent(account.Id, preferredLine, strictLine) : null,
        };
    }

    public void Logout(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var session = _store.FindSessionByTokenHash(HashToken(token.Trim()));
        if (session is not null)
        {
            _store.RevokeSession(session.Id, DateTimeOffset.UtcNow.ToString("O"));
        }
    }

    public IReadOnlyList<AccountDto> ListAccounts()
    {
        return _store.ListAccounts().Select(ToDto).ToList();
    }

    public AccountDto CreateAccount(CreateAccountInput input)
    {
        var email = (input.Email ?? string.Empty).Trim();
        var fullName = (input.FullName ?? string.Empty).Trim();
        if (email.Length == 0 || !email.Contains('@'))
        {
            throw FoundationErrors.BadRequest("ACCOUNT_EMAIL", "Email akun tidak valid.");
        }

        if (fullName.Length == 0)
        {
            throw FoundationErrors.BadRequest("ACCOUNT_NAME", "Nama lengkap wajib diisi.");
        }

        if (string.IsNullOrEmpty(input.Password) || input.Password.Length < 8)
        {
            throw FoundationErrors.BadRequest("ACCOUNT_PASSWORD", "Password minimal 8 karakter.");
        }

        if (_store.FindByEmail(email) is not null)
        {
            throw FoundationErrors.Conflict("ACCOUNT_EXISTS", $"Email {email} sudah terdaftar.");
        }

        var permissions = PermissionCatalog.NormalizeMany(input.Permissions);
        if (permissions.Count == 0)
        {
            throw FoundationErrors.BadRequest("ACCOUNT_PERMISSIONS", "Pilih minimal satu hak operasi.");
        }

        var assignedLineId = NormalizeLineId(input.AssignedLineId);
        var nowUtc = DateTimeOffset.UtcNow.ToString("O");
        var account = new AccountRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Email = email,
            FullName = fullName,
            PasswordHash = _hasher.Hash(input.Password),
            Status = EntityStatus.Active,
            MustChangePassword = false,
            AssignedLineId = assignedLineId,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            Permissions = permissions,
        };
        _store.Insert(account, permissions);
        return ToDto(account);
    }

    public AccountDto UpdateAccount(UpdateAccountInput input)
    {
        var account = _store.FindById(input.Id ?? string.Empty)
            ?? throw FoundationErrors.NotFound("Akun tidak ditemukan.");

        if (!string.IsNullOrWhiteSpace(input.FullName)) account.FullName = input.FullName.Trim();
        if (!string.IsNullOrWhiteSpace(input.Status)) account.Status = EntityStatus.Normalize(input.Status);
        if (input.AssignedLineId is not null)
        {
            account.AssignedLineId = NormalizeLineId(input.AssignedLineId);
        }
        if (!string.IsNullOrWhiteSpace(input.NewPassword))
        {
            if (input.NewPassword.Length < 8)
            {
                throw FoundationErrors.BadRequest("ACCOUNT_PASSWORD", "Password minimal 8 karakter.");
            }

            account.PasswordHash = _hasher.Hash(input.NewPassword);
            account.MustChangePassword = true;
            // Reset password oleh admin mengakhiri seluruh sesi aktif akun.
            _store.RevokeAllSessions(account.Id, DateTimeOffset.UtcNow.ToString("O"));
        }

        List<string>? permissions = input.Permissions is null
            ? null
            : PermissionCatalog.NormalizeMany(input.Permissions);
        if (permissions is not null && permissions.Count == 0)
        {
            throw FoundationErrors.BadRequest("ACCOUNT_PERMISSIONS", "Pilih minimal satu hak operasi.");
        }

        account.UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O");
        _store.Update(account, permissions);
        return ToDto(_store.FindById(account.Id) ?? account);
    }

    public void ChangeOwnPassword(string accountId, string currentPassword, string newPassword)
    {
        var account = _store.FindById(accountId)
            ?? throw FoundationErrors.NotFound("Akun tidak ditemukan.");
        if (!_hasher.Verify(account.PasswordHash, currentPassword ?? string.Empty))
        {
            throw FoundationErrors.BadRequest("PASSWORD_WRONG", "Password saat ini salah.");
        }

        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 8)
        {
            throw FoundationErrors.BadRequest("PASSWORD_WEAK", "Password baru minimal 8 karakter.");
        }

        account.PasswordHash = _hasher.Hash(newPassword);
        account.MustChangePassword = false;
        account.UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O");
        _store.Update(account, null);
    }

    public IReadOnlyList<AuthSessionDto> ListSessions(string? accountIdFilter)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        return _store.ListSessions(accountIdFilter).Select(session => new AuthSessionDto
        {
            Id = session.Id,
            AccountId = session.AccountId,
            Email = _store.EmailOfAccount(session.AccountId) ?? string.Empty,
            CreatedAtUtc = session.CreatedAtUtc,
            ExpiresAtUtc = session.ExpiresAtUtc,
            LastSeenAtUtc = session.LastSeenAtUtc,
            Revoked = session.RevokedAtUtc is not null
                       || (DateTimeOffset.TryParse(session.ExpiresAtUtc, out var exp) && exp <= nowUtc),
        }).ToList();
    }

    public void RevokeSession(string sessionId, CallerPrincipal caller)
    {
        var session = _store.ListSessions(null).FirstOrDefault(item => item.Id == sessionId)
            ?? throw FoundationErrors.NotFound("Sesi tidak ditemukan.");
        if (session.AccountId != caller.AccountId && !caller.Has(PermissionCatalog.AdminAccounts))
        {
            throw FoundationErrors.Forbidden(PermissionCatalog.AdminAccounts);
        }

        _store.RevokeSession(sessionId, DateTimeOffset.UtcNow.ToString("O"));
    }

    /// <summary>
    /// Provisioning admin awal tanpa password bawaan: hanya berjalan bila tabel
    /// akun masih kosong. Password bisa disuplai lewat environment; tanpa suplai,
    /// password acak dibuat dan dilaporkan sekali melalui hasil (log start-up).
    /// </summary>
    public string ProvisionBootstrapAdmin(string? email, string? password)
    {
        if (_store.HasAnyAccount()) return "Akun sudah ada; provisioning admin dilewati.";

        var normalizedEmail = (email ?? string.Empty).Trim();
        if (normalizedEmail.Length == 0)
        {
            return "Provisioning admin dilewati: Trace__BootstrapAdmin__Email belum diset. " +
                   "Set email admin awal lalu jalankan ulang API.";
        }

        var generated = string.IsNullOrEmpty(password);
        var effectivePassword = generated ? GeneratePassword() : password!;
        var nowUtc = DateTimeOffset.UtcNow.ToString("O");
        var account = new AccountRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Email = normalizedEmail,
            FullName = "Administrator",
            PasswordHash = _hasher.Hash(effectivePassword),
            Status = EntityStatus.Active,
            MustChangePassword = generated,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            Permissions = PermissionCatalog.AdminDefaults.ToList(),
        };
        _store.Insert(account, account.Permissions);

        return generated
            ? $"Admin awal \"{normalizedEmail}\" dibuat dengan password sementara (sekali tampil, wajib diganti): {effectivePassword}"
            : $"Admin awal \"{normalizedEmail}\" dibuat dari konfigurasi environment.";
    }

    private string? NormalizeLineId(string? lineId)
    {
        if (string.IsNullOrWhiteSpace(lineId)) return null;
        var trimmed = lineId.Trim();
        var line = _catalog.FindLine(trimmed)
            ?? throw FoundationErrors.BadRequest("LINE_INVALID", "Line yang dipilih tidak ditemukan.");
        return line.Id;
    }

    private AuthProfileDto ToProfile(AccountRecord account, ProductionContextDto? production)
    {
        return new AuthProfileDto
        {
            AccountId = account.Id,
            Email = account.Email,
            FullName = account.FullName,
            Status = account.Status,
            MustChangePassword = account.MustChangePassword,
            AssignedLineId = account.AssignedLineId,
            Permissions = account.Permissions,
            Production = production,
        };
    }

    private static AccountDto ToDto(AccountRecord account) => new()
    {
        Id = account.Id,
        Email = account.Email,
        FullName = account.FullName,
        Status = account.Status,
        MustChangePassword = account.MustChangePassword,
        AssignedLineId = account.AssignedLineId,
        Permissions = account.Permissions,
        CreatedAtUtc = account.CreatedAtUtc,
    };

    private static string NewToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes);
    }

    private static string GeneratePassword()
    {
        const string alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789@#%$";
        var chars = alphabet.ToCharArray();
        var password = new char[16];
        for (var i = 0; i < password.Length; i += 1)
        {
            password[i] = chars[RandomNumberGenerator.GetInt32(chars.Length)];
        }

        return new string(password);
    }
}

public sealed class MasterCatalogService : IMasterCatalogService
{
    private readonly MasterCatalogStore _store;
    private readonly IMasterProjection _projection;
    private readonly ITraceStore _traceStore;

    public MasterCatalogService(MasterCatalogStore store, IMasterProjection projection, ITraceStore traceStore)
    {
        _store = store;
        _projection = projection;
        _traceStore = traceStore;
    }

    public MasterCatalogDto GetCatalog(bool activeOnly)
    {
        return BuildCatalog(null, activeOnly);
    }

    public MasterCatalogDto GetCatalogForFamily(string familyId, bool activeOnly)
    {
        return BuildCatalog(familyId, activeOnly);
    }

    public void UpsertFamily(MasterItemInput input)
    {
        var code = RequireCode(input.Code, "Kode keluarga wajib diisi.");
        var name = RequireName(input.Name);
        _store.Upsert("product_families", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["code"] = code,
            ["name"] = name,
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertPole(MasterItemInput input)
    {
        var code = RequireCode(input.Code, "Kode Series/Pole wajib diisi.");
        var name = RequireName(input.Name);
        var family = _store.FindFamily(input.FamilyId ?? string.Empty)
            ?? throw FoundationErrors.BadRequest("POLE_FAMILY", "Series/Pole wajib terkait keluarga produk yang sah.");
        var poleCount = input.PoleCount ?? 0;
        var innerCap = input.InnerCapacity ?? 0;
        var outerCap = input.OuterCapacity ?? 0;
        if (poleCount <= 0 || innerCap <= 0 || outerCap <= 0)
        {
            throw FoundationErrors.BadRequest("POLE_CAPACITY", "Jumlah pole, kapasitas inner, dan kapasitas outer wajib > 0.");
        }

        _store.Upsert("product_poles", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["family_id"] = family.Id,
            ["code"] = code,
            ["name"] = name,
            ["pole_count"] = poleCount,
            ["inner_capacity"] = innerCap,
            ["outer_capacity"] = outerCap,
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertSku(MasterItemInput input)
    {
        var code = RequireCode(input.Code, "Kode SKU wajib diisi.");
        var name = RequireName(input.Name);
        var family = _store.FindFamily(input.FamilyId ?? string.Empty)
            ?? throw FoundationErrors.BadRequest("SKU_FAMILY", "SKU wajib terkait keluarga produk yang sah.");
        var pole = _store.FindPole(input.PoleId ?? string.Empty);
        if (pole is null || !string.Equals(pole.FamilyId, family.Id, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("SKU_POLE", "SKU wajib terkait Series/Pole pada keluarga produk yang sama.");
        }

        var plnCode = string.Empty;
        if (!string.IsNullOrWhiteSpace(input.PlnCode))
        {
            plnCode = PlnSerialRules.NormalizePlnMaterialCode(input.PlnCode)
                ?? throw FoundationErrors.BadRequest("SKU_PLN_CODE",
                    "Kode Material PLN harus 11 digit (0325000xxxx) atau 7 digit (325xxxx).");
        }
        else if (!string.IsNullOrWhiteSpace(input.Id))
        {
            plnCode = _store.FindSku(input.Id)?.PlnCode ?? string.Empty;
        }

        _store.Upsert("product_skus", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["family_id"] = family.Id,
            ["pole_id"] = pole.Id,
            ["code"] = code,
            ["name"] = name,
            ["pln_code"] = plnCode,
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertShift(MasterItemInput input)
    {
        _store.Upsert("shifts", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["code"] = RequireCode(input.Code, "Kode shift wajib diisi."),
            ["name"] = RequireName(input.Name),
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertLine(MasterItemInput input)
    {
        _store.Upsert("lines", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["code"] = RequireCode(input.Code, "Kode line wajib diisi."),
            ["name"] = RequireName(input.Name),
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertStage(MasterItemInput input)
    {
        var code = RequireCode(input.Code, "Kode tahap wajib diisi (mis. ST-10).").ToUpperInvariant();
        var name = RequireName(input.Name);
        var family = _store.FindFamily(input.FamilyId ?? string.Empty)
            ?? throw FoundationErrors.BadRequest("STAGE_FAMILY", "Tahap wajib terkait keluarga produk yang sah.");
        var seq = input.Seq is > 0 ? input.Seq.Value : NextSeq(code);
        _store.Upsert("stages", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["family_id"] = family.Id,
            ["code"] = code,
            ["name"] = name,
            ["seq"] = seq,
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void UpsertDefect(MasterItemInput input)
    {
        var name = RequireName(input.Name);
        var stage = _store.FindStage(input.StageId ?? string.Empty)
            ?? throw FoundationErrors.BadRequest("DEFECT_STAGE", "Defect wajib terkait tahap yang sah.");
        var groupCode = (input.GroupCode ?? string.Empty).Trim().ToUpperInvariant();
        if (groupCode.Length > 0 && !groupCode.StartsWith("DF-", StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("DEFECT_GROUP", "Kode grup defect harus berformat DF-xx.");
        }

        // Kode grup mengikuti posnya bila tidak diisi (DF-01 untuk ST-01, dst).
        if (groupCode.Length == 0) groupCode = "DF-" + stage.Code.Split('-')[^1];

        _store.Upsert("defects", input.Id ?? string.Empty, new Dictionary<string, object?>
        {
            ["stage_id"] = stage.Id,
            ["group_code"] = groupCode,
            ["name"] = name,
            ["status"] = EntityStatus.Normalize(input.Status),
        });
        SyncProjection();
    }

    public void SetStatus(string entity, string id, string status)
    {
        var normalized = EntityStatus.Normalize(status);
        switch (entity.ToLowerInvariant())
        {
            case "family":
                RequireExists(_store.FindFamily(id), "Keluarga produk tidak ditemukan.");
                _store.SetStatus("product_families", id, normalized);
                break;
            case "pole":
                RequireExists(_store.FindPole(id), "Series/Pole tidak ditemukan.");
                _store.SetStatus("product_poles", id, normalized);
                break;
            case "sku":
                RequireExists(_store.FindSku(id), "SKU tidak ditemukan.");
                _store.SetStatus("product_skus", id, normalized);
                break;
            case "shift":
                RequireExists(_store.FindShift(id), "Shift tidak ditemukan.");
                _store.SetStatus("shifts", id, normalized);
                break;
            case "line":
                RequireExists(_store.FindLine(id), "Line tidak ditemukan.");
                _store.SetStatus("lines", id, normalized);
                break;
            case "stage":
                RequireExists(_store.FindStage(id), "Tahap tidak ditemukan.");
                _store.SetStatus("stages", id, normalized);
                break;
            case "defect":
                RequireExists(_store.FindDefect(id), "Defect tidak ditemukan.");
                _store.SetStatus("defects", id, normalized);
                break;
            default:
                throw FoundationErrors.BadRequest("MASTER_ENTITY", $"Entitas master \"{entity}\" tidak dikenal.");
        }

        SyncProjection();
    }

    private MasterCatalogDto BuildCatalog(string? familyId, bool activeOnly)
    {
        var catalog = new MasterCatalogDto
        {
            Families = _store.Families(!activeOnly),
            Poles = _store.Poles(!activeOnly),
            Skus = _store.Skus(!activeOnly),
            Shifts = _store.Shifts(!activeOnly),
            Lines = _store.Lines(!activeOnly),
            Stages = _store.Stages(familyId, !activeOnly),
        };

        if (activeOnly)
        {
            var familyIds = catalog.Families.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            catalog.Skus = catalog.Skus.Where(item => familyIds.Contains(item.FamilyId)).ToList();
        }

        return catalog;
    }

    private static int NextSeq(string stageCode)
    {
        var tail = stageCode.Split('-')[^1];
        return int.TryParse(tail, out var number) ? number : 99;
    }

    private static string RequireCode(string? value, string message)
    {
        var code = (value ?? string.Empty).Trim();
        if (code.Length == 0) throw FoundationErrors.BadRequest("MASTER_CODE", message);
        return code;
    }

    private static string RequireName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length == 0) throw FoundationErrors.BadRequest("MASTER_NAME", "Nama master wajib diisi.");
        return name;
    }

    private static void RequireExists(object? found, string message)
    {
        if (found is null) throw FoundationErrors.NotFound(message);
    }

    /// <summary>Perubahan master langsung tercermin ke pilihan engine scan (snapshot dropdown).</summary>
    private void SyncProjection()
    {
        lock (_traceStore.Gate)
        {
            _projection.Apply(_traceStore.State.Config);
        }
    }
}

/// <summary>
/// Sesi produksi & WO (Fase 1 langkah 5). Memvalidasi master aktif, relasi
/// keluarga SKU, target pcs positif, dan menjaga context_version untuk menolak
/// transaksi dengan konteks lama.
/// </summary>
public sealed class ProductionSessionService : IProductionSessionService
{
    private readonly ProductionStore _store;
    private readonly MasterCatalogStore _catalog;
    private readonly AccountStore _accounts;
    private readonly IConfigService _config;
    private readonly ILabelStockService _labelStock;
    private readonly LabelStore _labelStore;

    public ProductionSessionService(ProductionStore store, MasterCatalogStore catalog,
        AccountStore accounts, IConfigService config, ILabelStockService labelStock, LabelStore labelStore)
    {
        _store = store;
        _catalog = catalog;
        _accounts = accounts;
        _config = config;
        _labelStock = labelStock;
        _labelStore = labelStore;
    }

    public ProductionContextDto? GetCurrent(string accountId, string? preferredLineId = null, bool strictLine = false)
    {
        if (!string.IsNullOrWhiteSpace(preferredLineId))
        {
            var byLine = _store.FindActiveByLine(preferredLineId);
            if (byLine is not null) return ToContext(byLine);
            if (strictLine) return null;
        }

        var active = _store.ListActiveSessions();
        if (active.Count == 0) return null;
        var owned = active.FirstOrDefault(item => string.Equals(item.AccountId, accountId, StringComparison.Ordinal));
        return ToContext(owned ?? active[0]);
    }

    public ProductionOverviewDto GetOverview(CallerPrincipal caller)
    {
        var strictLine = !string.IsNullOrWhiteSpace(caller.AssignedLineId);
        var active = _store.ListActiveSessions().Select(ToContext).ToList();
        var current = caller.Production ?? GetCurrent(caller.AccountId,
            strictLine ? caller.AssignedLineId : caller.SelectedLineId, strictLine);
        return new ProductionOverviewDto
        {
            Active = current is not null,
            CanManage = caller.CanManageProduction(),
            LockedLineId = caller.AssignedLineId,
            Production = current,
            ActiveSessions = active,
        };
    }

    public ProductionContextDto SelectLine(CallerPrincipal caller, string lineId)
    {
        if (!string.IsNullOrWhiteSpace(caller.AssignedLineId) &&
            !string.Equals(caller.AssignedLineId, lineId, StringComparison.Ordinal))
        {
            throw FoundationErrors.Forbidden("Akun Anda dikunci pada Line tertentu dan tidak dapat pindah Line.");
        }

        var session = _store.FindActiveByLine(lineId)
            ?? throw FoundationErrors.Conflict("NO_PRODUCTION_SESSION",
                "Belum ada sesi produksi aktif pada Line yang dipilih.");
        _accounts.UpdateSelectedLine(caller.SessionId, session.LineId);
        return ToContext(session);
    }

    public ProductionContextDto Start(CallerPrincipal caller, StartProductionInput input)
    {
        var shift = _catalog.FindShift(input.ShiftId ?? string.Empty);
        if (shift is null || !string.Equals(shift.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("SHIFT_INVALID", "Shift tidak ditemukan atau sudah nonaktif.");
        }

        var targetLineId = !string.IsNullOrWhiteSpace(caller.AssignedLineId)
            ? caller.AssignedLineId!
            : (input.LineId ?? string.Empty);
        var line = _catalog.FindLine(targetLineId);
        if (line is null || !string.Equals(line.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("LINE_INVALID", "Line tidak ditemukan atau sudah nonaktif.");
        }

        var sku = _catalog.FindSku(input.SkuId ?? string.Empty)
            ?? throw FoundationErrors.BadRequest("SKU_UNKNOWN", $"SKU \"{input.SkuId}\" tidak ditemukan.");
        if (!string.Equals(sku.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("SKU_INACTIVE", $"SKU \"{sku.Code}\" sudah nonaktif.");
        }

        var family = _catalog.FindFamily(sku.FamilyId)
            ?? throw FoundationErrors.BadRequest("SKU_FAMILY", $"SKU \"{sku.Code}\" tidak memiliki keluarga sah.");

        var pole = _catalog.FindPole(sku.PoleId);
        if (pole is null || !string.Equals(pole.Status, EntityStatus.Active, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("POLE_INVALID", $"Series/Pole untuk SKU \"{sku.Code}\" tidak ditemukan atau nonaktif.");
        }

        if (!string.IsNullOrWhiteSpace(input.PoleId) && !string.Equals(input.PoleId, pole.Id, StringComparison.Ordinal))
        {
            throw FoundationErrors.BadRequest("POLE_MISMATCH", $"SKU \"{sku.Code}\" bukan milik Series/Pole terpilih.");
        }

        if (input.WorkOrders.Count == 0)
        {
            throw FoundationErrors.BadRequest("WO_REQUIRED", "Isi minimal satu WO untuk mulai produksi.");
        }

        var nowUtc = DateTimeOffset.UtcNow.ToString("O");
        var session = new ProductionSessionRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            AccountId = caller.AccountId,
            OperatorName = caller.FullName,
            ShiftId = shift.Id,
            LineId = line.Id,
            SkuId = sku.Id,
            ShiftCode = shift.Code,
            ShiftName = shift.Name,
            LineCode = line.Code,
            LineName = line.Name,
            SkuCode = sku.Code,
            SkuName = sku.Name,
            FamilyCode = family.Code,
            PoleId = pole.Id,
            PoleCode = pole.Code,
            PoleName = pole.Name,
            InnerCapacity = pole.InnerCapacity,
            OuterCapacity = pole.OuterCapacity,
            StartedAtUtc = nowUtc,
        };

        var workOrderNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var draft in input.WorkOrders)
        {
            var wo = NewWorkOrder(session.Id, draft, workOrderNumbers, batchKeys, sku.PlnCode);
            if (_store.ActiveWorkOrderNumberTakenElsewhere(session.Id, wo.Number))
            {
                throw FoundationErrors.Conflict("WO_DUPLICATE",
                    $"Nomor WO \"{wo.Number}\" sedang aktif pada Line lain.");
            }
            session.WorkOrders.Add(wo);
        }

        var activeNumber = (input.ActiveWorkOrderNumber ?? string.Empty).Trim();
        session.ActiveWorkOrderId = string.IsNullOrEmpty(activeNumber)
            ? session.WorkOrders[0].Id
            : MatchWorkOrder(session, activeNumber).Id;

        // Satu Line hanya satu sesi produksi aktif; sesi lama di Line tersebut ditutup otomatis.
        _store.InsertSession(session);
        try
        {
            foreach (var wo in session.WorkOrders)
            {
                GenerateWorkOrderLabels(caller, wo, pole.Code, pole.InnerCapacity, pole.OuterCapacity);
            }
        }
        catch
        {
            _store.DeleteSessionCascade(session.Id);
            throw;
        }

        if (string.IsNullOrWhiteSpace(caller.AssignedLineId))
        {
            _accounts.UpdateSelectedLine(caller.SessionId, line.Id);
        }
        return ToContext(session);
    }

    public ProductionContextDto SetActiveWorkOrder(CallerPrincipal caller, string workOrderNumber, string? lineId = null)
    {
        var session = RequireTargetSession(caller, lineId);
        var workOrder = MatchWorkOrder(session, workOrderNumber);

        session.ActiveWorkOrderId = workOrder.Id;
        session.ContextVersion += 1;
        _store.SetActiveWorkOrder(session.Id, workOrder.Id, session.ContextVersion);
        return ToContext(session);
    }

    public ProductionContextDto AddWorkOrder(CallerPrincipal caller, WorkOrderInput input, string? lineId = null)
    {
        var session = RequireTargetSession(caller, lineId);
        var sku = _catalog.FindSku(session.SkuId);
        var innerCap = session.InnerCapacity > 0 ? session.InnerCapacity : 12;
        var outerCap = session.OuterCapacity > 0 ? session.OuterCapacity : 10;
        var poleCode = string.IsNullOrWhiteSpace(session.PoleCode) ? "1P" : session.PoleCode;
        var existingBatches = session.WorkOrders
            .Where(item => !string.IsNullOrWhiteSpace(item.ProductionDate) && !string.IsNullOrWhiteSpace(item.BatchCode))
            .Select(item => $"{item.ProductionDate}|{item.BatchCode}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var workOrder = NewWorkOrder(session.Id, input,
            new HashSet<string>(session.WorkOrders.Select(item => item.Number), StringComparer.OrdinalIgnoreCase),
            existingBatches, sku?.PlnCode ?? string.Empty);
        if (_store.ActiveWorkOrderNumberTakenElsewhere(session.Id, workOrder.Number))
        {
            throw FoundationErrors.Conflict("WO_DUPLICATE",
                $"Nomor WO \"{workOrder.Number}\" sedang aktif pada Line lain.");
        }
        _store.InsertWorkOrder(session.Id, workOrder);
        try
        {
            GenerateWorkOrderLabels(caller, workOrder, poleCode, innerCap, outerCap);
        }
        catch
        {
            _store.DeleteWorkOrder(workOrder.Id);
            throw;
        }
        session.WorkOrders.Add(workOrder);
        return ToContext(session);
    }

    public void End(CallerPrincipal caller, string? lineId = null)
    {
        var session = RequireTargetSession(caller, lineId);
        _store.EndSession(session.Id, DateTimeOffset.UtcNow.ToString("O"), session.ContextVersion + 1);
    }

    private ProductionSessionRecord RequireTargetSession(CallerPrincipal caller, string? requestedLineId)
    {
        var targetLine = !string.IsNullOrWhiteSpace(caller.AssignedLineId)
            ? caller.AssignedLineId
            : (!string.IsNullOrWhiteSpace(requestedLineId) ? requestedLineId.Trim() : caller.SelectedLineId);

        if (!string.IsNullOrWhiteSpace(targetLine))
        {
            var byLine = _store.FindActiveByLine(targetLine);
            if (byLine is not null) return byLine;
        }

        var active = _store.ListActiveSessions();
        if (active.Count > 0 && string.IsNullOrWhiteSpace(caller.AssignedLineId))
        {
            return active[0];
        }

        throw FoundationErrors.Conflict("NO_PRODUCTION_SESSION",
            "Belum ada sesi produksi aktif pada Line ini. Gunakan Mulai produksi di beranda.");
    }

    private WorkOrderRecord NewWorkOrder(string sessionId, WorkOrderInput input, HashSet<string> taken,
        HashSet<string> batchKeys, string plnCode)
    {
        var number = (input.Number ?? string.Empty).Trim().ToUpperInvariant();
        if (number.Length == 0)
        {
            throw FoundationErrors.BadRequest("WO_NUMBER", "Nomor WO wajib diisi.");
        }

        if (taken.Contains(number))
        {
            throw FoundationErrors.Conflict("WO_DUPLICATE",
                $"Nomor WO \"{number}\" sudah dipakai dalam sesi ini. " +
                "Scope identitas nomor WO lintas proses menunggu konfirmasi pemilik proses.");
        }

        var client = (input.Client ?? string.Empty).Trim();
        if (client.Length == 0)
        {
            throw FoundationErrors.BadRequest("WO_CLIENT", "Klien WO wajib diisi.");
        }

        if (input.TargetQty is < 1 or > 9999)
        {
            throw FoundationErrors.BadRequest("WO_TARGET", "Target WO harus antara 1 sampai 9.999 pcs.");
        }

        var rawDate = string.IsNullOrWhiteSpace(input.ProductionDate) ? Wib.IsoDate() : input.ProductionDate.Trim();
        if (!DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var prodDate))
        {
            throw FoundationErrors.BadRequest("WO_PRODUCTION_DATE", "Tanggal produksi wajib format yyyy-MM-dd.");
        }

        var batchCode = string.IsNullOrWhiteSpace(input.BatchCode)
            ? _labelStore.NextSuggestedBatchCode(rawDate)
            : PlnSerialRules.NormalizeBatchCode(input.BatchCode)
              ?? throw FoundationErrors.BadRequest("WO_BATCH_CODE", "Kode batch wajib format B01..B99.");

        var batchKey = $"{rawDate}|{batchCode}";
        if (batchKeys.Contains(batchKey)
            || _store.BatchTakenOnDate(rawDate, batchCode)
            || _labelStore.BatchExistsForDate(StockLabelRules.Internal, rawDate, batchCode))
        {
            throw FoundationErrors.Conflict("BATCH_DUPLICATE",
                $"Batch {batchCode} pada tanggal {rawDate} sudah pernah digunakan. Pilih kode batch berikutnya.");
        }

        var serialPrefix = (input.SerialPrefix ?? string.Empty).Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(plnCode))
        {
            serialPrefix = PlnSerialRules.BuildSerialPrefix(plnCode, prodDate);
        }

        long startSeq;
        int seqDigits;
        var rawStart = string.IsNullOrWhiteSpace(input.StartSeqText) ? "0001" : input.StartSeqText;
        if (!SerialSequenceRules.TryParseStartSeq(rawStart, out startSeq, out seqDigits, out var seqErr))
        {
            throw FoundationErrors.BadRequest("WO_SERIAL_START", seqErr);
        }

        var snPattern = _config.GetConfig().SnPattern?.Trim() ?? string.Empty;
        if (serialPrefix.Length > 0 && snPattern.Length > 0)
        {
            var firstSn = SerialSequenceRules.FormatSerial(serialPrefix, startSeq, seqDigits);
            var lastSn = SerialSequenceRules.FormatSerial(serialPrefix, startSeq + input.TargetQty - 1, seqDigits);
            var regex = $@"\A(?:{snPattern})\z";
            if (!System.Text.RegularExpressions.Regex.IsMatch(firstSn, regex)
                || !System.Text.RegularExpressions.Regex.IsMatch(lastSn, regex))
            {
                throw FoundationErrors.BadRequest("WO_SERIAL_PATTERN",
                    $"Rentang serial WO ({firstSn} s/d {lastSn}) tidak sesuai pola SN PLN aktif ({snPattern}).");
            }
        }

        if (serialPrefix.Length > 0 && _store.HasOverlappingSerialRange(serialPrefix, startSeq, startSeq + input.TargetQty - 1))
        {
            throw FoundationErrors.Conflict("WO_SERIAL_OVERLAP",
                $"Rentang serial {serialPrefix} #{startSeq}..#{startSeq + input.TargetQty - 1} bertabrakan dengan WO lain.");
        }

        taken.Add(number);
        batchKeys.Add(batchKey);
        return new WorkOrderRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            SessionId = sessionId,
            Number = number,
            Client = client,
            ShippingReference = OrDash(input.ShippingReference),
            TargetQty = input.TargetQty,
            SerialPrefix = serialPrefix,
            StartSeq = startSeq,
            SeqDigits = seqDigits,
            ProductionDate = rawDate,
            BatchCode = batchCode,
            CreatedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
        };
    }

    private void GenerateWorkOrderLabels(CallerPrincipal caller, WorkOrderRecord wo, string poleCode, int innerCap, int outerCap)
    {
        var (innerCount, outerCount) = SerialSequenceRules.ComputeExpectedCounts(wo.TargetQty, innerCap, outerCap);
        var intResult = _labelStock.Generate(caller, new GenerateBatchInput
        {
            Namespace = StockLabelRules.Internal,
            Quantity = wo.TargetQty,
            ProductionDate = wo.ProductionDate,
            BatchCode = wo.BatchCode,
            WorkOrderId = wo.Id,
            WorkOrderNumber = wo.Number,
            Note = $"Auto WO {wo.Number} ({wo.ProductionDate} {wo.BatchCode})",
            IdempotencyKey = $"AUTO-WO-{wo.Id}-INT",
        });

        var innerResult = _labelStock.Generate(caller, new GenerateBatchInput
        {
            Namespace = StockLabelRules.Inner,
            Quantity = innerCount,
            Pole = poleCode,
            ProductionDate = wo.ProductionDate,
            BatchCode = wo.BatchCode,
            WorkOrderId = wo.Id,
            WorkOrderNumber = wo.Number,
            Note = $"Auto WO {wo.Number} ({wo.ProductionDate} {wo.BatchCode})",
            IdempotencyKey = $"AUTO-WO-{wo.Id}-INNER",
        });

        var outerResult = _labelStock.Generate(caller, new GenerateBatchInput
        {
            Namespace = StockLabelRules.Outer,
            Quantity = outerCount,
            Pole = poleCode,
            ProductionDate = wo.ProductionDate,
            BatchCode = wo.BatchCode,
            WorkOrderId = wo.Id,
            WorkOrderNumber = wo.Number,
            Note = $"Auto WO {wo.Number} ({wo.ProductionDate} {wo.BatchCode})",
            IdempotencyKey = $"AUTO-WO-{wo.Id}-OUTER",
        });

        wo.IntBatchId = intResult.Batch.Id;
        wo.InnerBatchId = innerResult.Batch.Id;
        wo.OuterBatchId = outerResult.Batch.Id;
        _store.UpdateWorkOrderBatches(wo.Id, wo.IntBatchId, wo.InnerBatchId, wo.OuterBatchId);
    }

    private static WorkOrderRecord MatchWorkOrder(ProductionSessionRecord session, string numberOrId)
    {
        var needle = (numberOrId ?? string.Empty).Trim();
        var match = session.WorkOrders.FirstOrDefault(item =>
            string.Equals(item.Id, needle, StringComparison.Ordinal)
            || string.Equals(item.Number, needle, StringComparison.OrdinalIgnoreCase));
        return match ?? throw FoundationErrors.BadRequest("WO_ACTIVE",
            $"WO \"{numberOrId}\" tidak dapat dipakai pada sesi dan SKU terpilih.");
    }

    private ProductionContextDto ToContext(ProductionSessionRecord session)
    {
        var active = session.WorkOrders.FirstOrDefault(item => item.Id == session.ActiveWorkOrderId);
        return new ProductionContextDto
        {
            ProductionSessionId = session.Id,
            OperatorName = session.OperatorName,
            ShiftCode = session.ShiftCode,
            ShiftName = session.ShiftName,
            LineId = session.LineId,
            LineCode = session.LineCode,
            LineName = session.LineName,
            SkuCode = session.SkuCode,
            SkuName = session.SkuName,
            FamilyCode = session.FamilyCode,
            PoleId = session.PoleId,
            PoleCode = session.PoleCode,
            PoleName = session.PoleName,
            InnerCapacity = session.InnerCapacity > 0 ? session.InnerCapacity : 12,
            OuterCapacity = session.OuterCapacity > 0 ? session.OuterCapacity : 10,
            ActiveWorkOrderId = active?.Id,
            ActiveWorkOrderNumber = active?.Number,
            ActiveWorkOrderSerialPrefix = active?.SerialPrefix,
            ActiveWorkOrderStartSeq = active?.StartSeq,
            ActiveWorkOrderSeqDigits = active?.SeqDigits,
            ActiveWorkOrderProductionDate = active?.ProductionDate,
            ActiveWorkOrderBatchCode = active?.BatchCode,
            ActiveWorkOrderIntBatchId = active?.IntBatchId,
            ActiveWorkOrderInnerBatchId = active?.InnerBatchId,
            ActiveWorkOrderOuterBatchId = active?.OuterBatchId,
            WorkOrderClient = active?.Client,
            ShippingReference = active?.ShippingReference,
            TargetQty = active?.TargetQty,
            ContextVersion = session.ContextVersion,
            StartedAtUtc = session.StartedAtUtc,
            WorkOrders = session.WorkOrders.Select(item => new WorkOrderDto
            {
                Id = item.Id,
                Number = item.Number,
                Client = item.Client,
                ShippingReference = item.ShippingReference,
                TargetQty = item.TargetQty,
                SerialPrefix = item.SerialPrefix,
                StartSeq = item.StartSeq,
                SeqDigits = item.SeqDigits,
                ProductionDate = item.ProductionDate,
                BatchCode = item.BatchCode,
                IntBatchId = item.IntBatchId,
                InnerBatchId = item.InnerBatchId,
                OuterBatchId = item.OuterBatchId,
            }).ToList(),
        };
    }

    private static string OrDash(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? "-" : trimmed;
    }
}

/// <summary>
/// Menerjemahkan master DB aktif menjadi daftar yang dipakai engine scan lama
/// (AppConfig) agar snapshot & validasi konsisten dengan sumber resmi.
/// </summary>
public sealed class MasterProjection : IMasterProjection
{
    private readonly MasterCatalogStore _store;

    public MasterProjection(MasterCatalogStore store) => _store = store;

    public void Apply(AppConfig config)
    {
        var skus = _store.Skus(false).Select(item => item.Name).ToList();
        if (skus.Count > 0) Replace(config.Skus, skus);

        var lines = _store.Lines(false).Select(item => item.Name).ToList();
        if (lines.Count > 0) Replace(config.Lines, lines);

        var shifts = _store.Shifts(false).Select(item => item.Name).ToList();
        if (shifts.Count > 0) Replace(config.Shifts, shifts);

        // Grup defect ditampilkan bersama kodenya (SSOT §2) namun tiap opsi tetap baris terpisah.
        var stations = _store.Stages(null, false)
            .OrderBy(item => item.Seq)
            .Select(stage => new NgStation
            {
                Id = stage.Code,
                Label = $"{stage.Code}: {stage.Name}",
                Defects = stage.Defects
                    .Select(defect => $"{defect.GroupCode}: {defect.Name}")
                    .ToList(),
            })
            .ToList();
        if (stations.Count > 0)
        {
            config.NgStations.Clear();
            config.NgStations.AddRange(stations);
        }
    }

    private static void Replace(List<string> target, List<string> values)
    {
        target.Clear();
        target.AddRange(values);
    }
}

internal static class AccountServiceErrors
{
    public static FoundationException ForbiddenLoginDisabled() =>
        new(FoundationFailure.Forbidden, "ACCOUNT_DISABLED", "Akun tidak aktif. Hubungi administrator.");
}
