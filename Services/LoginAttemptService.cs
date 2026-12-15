using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class LoginAttemptService : ILoginAttemptService
{
    private readonly IMemoryCache _cache;
    private readonly IDistributedCache? _distributedCache;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly MultiInstanceOptions _multiInstanceOptions;
    private readonly ILogger<LoginAttemptService> _logger;

    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);

    public LoginAttemptService(
        IMemoryCache cache,
        ILogger<LoginAttemptService> logger,
        IDistributedCache? distributedCache = null,
        IServiceScopeFactory? scopeFactory = null,
        IOptions<MultiInstanceOptions>? multiInstanceOptions = null)
    {
        _cache = cache;
        _distributedCache = distributedCache;
        _scopeFactory = scopeFactory;
        _multiInstanceOptions = multiInstanceOptions?.Value ?? new MultiInstanceOptions();
        _logger = logger;
    }

    public async Task<(bool IsLockedOut, int RemainingMinutes)> CheckLockoutAsync(string username, string ipAddress)
    {
        if (await TryGetRelationalDbAsync() is { } dbScope)
        {
            await using (dbScope.Scope)
            {
                return await CheckLockoutSqlAsync(dbScope.Db, username, ipAddress);
            }
        }

        var lockoutKey = GetLockoutKey(username, ipAddress);
        if (_distributedCache != null && !_multiInstanceOptions.Enabled)
        {
            var raw = await _distributedCache.GetStringAsync(lockoutKey);
            if (!string.IsNullOrWhiteSpace(raw) && long.TryParse(raw, out var ticks))
            {
                var lockoutUntilUtc = new DateTime(ticks, DateTimeKind.Utc);
                if (lockoutUntilUtc > DateTime.UtcNow)
                {
                    var remaining = (int)Math.Ceiling((lockoutUntilUtc - DateTime.UtcNow).TotalMinutes);
                    return (true, Math.Max(1, remaining));
                }

                await _distributedCache.RemoveAsync(lockoutKey);
            }

            return (false, 0);
        }

        if (_cache.TryGetValue(lockoutKey, out DateTime memLockoutUntilUtc))
        {
            if (memLockoutUntilUtc > DateTime.UtcNow)
            {
                var remaining = (int)Math.Ceiling((memLockoutUntilUtc - DateTime.UtcNow).TotalMinutes);
                return (true, Math.Max(1, remaining));
            }
            // Expired, clear it
            _cache.Remove(lockoutKey);
        }

        return (false, 0);
    }

    public async Task<int> RecordFailedAttemptAsync(string username, string ipAddress)
    {
        if (await TryGetRelationalDbAsync() is { } dbScope)
        {
            await using (dbScope.Scope)
            {
                return await RecordFailedAttemptSqlAsync(dbScope.Db, username, ipAddress);
            }
        }

        var attemptsKey = GetAttemptsKey(username, ipAddress);
        var lockoutKey = GetLockoutKey(username, ipAddress);

        if (_distributedCache != null && !_multiInstanceOptions.Enabled)
        {
            var rawAttempts = await _distributedCache.GetStringAsync(attemptsKey);
            var distAttempts = int.TryParse(rawAttempts, out var parsed) ? parsed : 0;
            distAttempts++;

            await _distributedCache.SetStringAsync(
                attemptsKey,
                distAttempts.ToString(),
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = FailureWindow
                });

            if (distAttempts >= MaxFailedAttempts)
            {
                var lockoutUntil = DateTime.UtcNow.Add(LockoutDuration);
                await _distributedCache.SetStringAsync(
                    lockoutKey,
                    lockoutUntil.Ticks.ToString(),
                    new DistributedCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = LockoutDuration
                    });

                await _distributedCache.RemoveAsync(attemptsKey);

                _logger.LogWarning(
                    "IP {IpAddress} với tài khoản {Username} đã bị khóa tạm thời 15 phút do thử sai {Attempts} lần liên tiếp.",
                    SanitizeIp(ipAddress),
                    SanitizeUsernameForLogging(username),
                    distAttempts);
            }

            return distAttempts;
        }

        var currentAttempts = _cache.GetOrCreate(attemptsKey, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = FailureWindow;
            entry.Size = 1;
            return 0;
        });

        currentAttempts++;

        _cache.Set(attemptsKey, currentAttempts, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = FailureWindow,
            Size = 1
        });

        if (currentAttempts >= MaxFailedAttempts)
        {
            var lockoutUntil = DateTime.UtcNow.Add(LockoutDuration);
            _cache.Set(lockoutKey, lockoutUntil, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = LockoutDuration,
                Size = 1
            });

            // Reset failure counter when lockout is triggered so that after lockout expires,
            // the user is NOT immediately locked again after 1 single mistake!
            _cache.Remove(attemptsKey);

            _logger.LogWarning(
                "IP {IpAddress} với tài khoản {Username} đã bị khóa tạm thời 15 phút do thử sai {Attempts} lần liên tiếp.",
                SanitizeIp(ipAddress),
                SanitizeUsernameForLogging(username),
                currentAttempts);
        }

        return currentAttempts;
    }

    public async Task ResetAttemptsAsync(string username, string ipAddress)
    {
        if (await TryGetRelationalDbAsync() is { } dbScope)
        {
            await using (dbScope.Scope)
            {
                await ResetAttemptsSqlAsync(dbScope.Db, username, ipAddress);
            }
        }

        var attemptsKey = GetAttemptsKey(username, ipAddress);
        var lockoutKey = GetLockoutKey(username, ipAddress);
        if (_distributedCache != null)
        {
            await _distributedCache.RemoveAsync(attemptsKey);
            await _distributedCache.RemoveAsync(lockoutKey);
        }

        _cache.Remove(attemptsKey);
        _cache.Remove(lockoutKey);
    }

    private readonly record struct RelationalDbLease(AsyncServiceScope Scope, ApplicationDbContext Db);

    private Task<RelationalDbLease?> TryGetRelationalDbAsync()
    {
        if (_scopeFactory == null)
        {
            return Task.FromResult<RelationalDbLease?>(null);
        }

        var scope = _scopeFactory.CreateAsyncScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (!db.Database.IsRelational())
            {
                scope.Dispose();
                return Task.FromResult<RelationalDbLease?>(null);
            }

            return Task.FromResult<RelationalDbLease?>(new RelationalDbLease(scope, db));
        }
        catch
        {
            scope.Dispose();
            return Task.FromResult<RelationalDbLease?>(null);
        }
    }

    private static async Task<(bool IsLockedOut, int RemainingMinutes)> CheckLockoutSqlAsync(
        ApplicationDbContext db,
        string username,
        string ipAddress)
    {
        var key = BuildAttemptKey(username, ipAddress);
        var nowUtc = DateTime.UtcNow;

        var row = await db.AuthLoginAttempts
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.AttemptKey == key);

        if (row?.LockoutUntilUtc is not DateTime lockoutUntilUtc)
        {
            return (false, 0);
        }

        if (lockoutUntilUtc > nowUtc)
        {
            var remaining = (int)Math.Ceiling((lockoutUntilUtc - nowUtc).TotalMinutes);
            return (true, Math.Max(1, remaining));
        }

        await db.AuthLoginAttempts
            .Where(x => x.AttemptKey == key && x.LockoutUntilUtc != null && x.LockoutUntilUtc <= nowUtc)
            .ExecuteDeleteAsync();

        return (false, 0);
    }

    private async Task<int> RecordFailedAttemptSqlAsync(
        ApplicationDbContext db,
        string username,
        string ipAddress)
    {
        var key = BuildAttemptKey(username, ipAddress);
        var strategy = db.Database.CreateExecutionStrategy();

        var attempts = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var nowUtc = DateTime.UtcNow;
                var row = await db.AuthLoginAttempts
                    .FromSqlInterpolated($"SELECT AttemptKey, FailedCount, WindowStartedAtUtc, LockoutUntilUtc, UpdatedAtUtc FROM dbo.AuthLoginAttempts WITH (UPDLOCK, HOLDLOCK) WHERE AttemptKey = {key}")
                    .FirstOrDefaultAsync();

                int resultAttempts;
                if (row == null)
                {
                    db.AuthLoginAttempts.Add(new AuthLoginAttempt
                    {
                        AttemptKey = key,
                        FailedCount = 1,
                        WindowStartedAtUtc = nowUtc,
                        LockoutUntilUtc = null,
                        UpdatedAtUtc = nowUtc
                    });
                    resultAttempts = 1;
                }
                else if (row.LockoutUntilUtc.HasValue && row.LockoutUntilUtc.Value > nowUtc)
                {
                    row.UpdatedAtUtc = nowUtc;
                    resultAttempts = MaxFailedAttempts;
                }
                else if (nowUtc - row.WindowStartedAtUtc >= FailureWindow ||
                         (row.LockoutUntilUtc.HasValue && row.LockoutUntilUtc.Value <= nowUtc))
                {
                    row.FailedCount = 1;
                    row.WindowStartedAtUtc = nowUtc;
                    row.LockoutUntilUtc = null;
                    row.UpdatedAtUtc = nowUtc;
                    resultAttempts = 1;
                }
                else
                {
                    row.FailedCount++;
                    row.UpdatedAtUtc = nowUtc;
                    if (row.FailedCount >= MaxFailedAttempts)
                    {
                        resultAttempts = row.FailedCount;
                        row.LockoutUntilUtc = nowUtc.Add(LockoutDuration);
                        row.FailedCount = 0;
                    }
                    else
                    {
                        resultAttempts = row.FailedCount;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return resultAttempts;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        });

        if (attempts >= MaxFailedAttempts)
        {
            _logger.LogWarning(
                "IP {IpAddress} với tài khoản {Username} đã bị khóa tạm thời 15 phút do thử sai {Attempts} lần liên tiếp (atomic SQL lockout).",
                SanitizeIp(ipAddress),
                SanitizeUsernameForLogging(username),
                attempts);
        }

        return attempts;
    }

    private static async Task ResetAttemptsSqlAsync(
        ApplicationDbContext db,
        string username,
        string ipAddress)
    {
        var key = BuildAttemptKey(username, ipAddress);
        await db.AuthLoginAttempts
            .Where(x => x.AttemptKey == key)
            .ExecuteDeleteAsync();
    }

    private static string BuildAttemptKey(string username, string ipAddress)
    {
        var raw = $"{SanitizeIp(ipAddress)}:{NormalizeUsername(username)}";
        if (raw.Length <= 200)
        {
            return raw;
        }

        return "sha:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    public string SanitizeUsernameForLogging(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return "[Empty]";

        // Loại bỏ ký tự điều khiển (tránh CRLF injection / log forging)
        var cleaned = new string(username.Where(c => !char.IsControl(c)).ToArray()).Trim();

        // Giới hạn độ dài tối đa 50 ký tự
        if (cleaned.Length > 50)
        {
            cleaned = cleaned.Substring(0, 50) + "...";
        }

        return cleaned;
    }

    private static string GetAttemptsKey(string username, string ipAddress) =>
        $"login_attempts:{SanitizeIp(ipAddress)}:{NormalizeUsername(username)}";

    private static string GetLockoutKey(string username, string ipAddress) =>
        $"login_lockout:{SanitizeIp(ipAddress)}:{NormalizeUsername(username)}";

    private static string NormalizeUsername(string username) =>
        (username ?? string.Empty).Trim().ToLowerInvariant();

    private static string SanitizeIp(string ipAddress) =>
        string.IsNullOrWhiteSpace(ipAddress) ? "unknown_ip" : ipAddress.Trim();
}
