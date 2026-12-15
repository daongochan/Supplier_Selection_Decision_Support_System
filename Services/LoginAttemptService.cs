using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace SupplierSelectionDSS.Services;

public class LoginAttemptService : ILoginAttemptService
{
    private readonly IMemoryCache _cache;
    private readonly IDistributedCache? _distributedCache;
    private readonly ILogger<LoginAttemptService> _logger;

    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);

    public LoginAttemptService(
        IMemoryCache cache,
        ILogger<LoginAttemptService> logger,
        IDistributedCache? distributedCache = null)
    {
        _cache = cache;
        _distributedCache = distributedCache;
        _logger = logger;
    }

    public async Task<(bool IsLockedOut, int RemainingMinutes)> CheckLockoutAsync(string username, string ipAddress)
    {
        var lockoutKey = GetLockoutKey(username, ipAddress);
        if (_distributedCache != null)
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
        var attemptsKey = GetAttemptsKey(username, ipAddress);
        var lockoutKey = GetLockoutKey(username, ipAddress);

        if (_distributedCache != null)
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
