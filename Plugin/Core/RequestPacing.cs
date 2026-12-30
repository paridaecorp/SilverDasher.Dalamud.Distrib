using System.Net.Http.Headers;

namespace SilverDasher;

// One budget per loaded plugin, including when /sdash reload replaces the session.
// Stays below what the site allows, so a map change can load its board right away (as the overlay
// does) without being turned down.
internal sealed class RequestPacing(Func<long> milliseconds)
{
    internal const string Timers = "/api/hunts/timers";
    internal const int Boards = 5, RefillMs = 15000;
    private readonly Dictionary<string, long> next = [];
    private readonly object sync = new();
    // When the budget would be full again: every board takes RefillMs of it.
    private long full;

    public long Now => milliseconds();
    public int WaitSeconds(string path)
    {
        lock (sync) return Remaining(path);
    }

    private int Remaining(string path)
    {
        var now = milliseconds();
        var left = next.GetValueOrDefault(path) - now;
        if (path == Timers) left = Math.Max(left, full - now - (Boards - 1) * RefillMs);
        return left <= 0 ? 0 : (int)Math.Min(int.MaxValue, (left + 999) / 1000);
    }

    public void Reserve(string path)
    {
        lock (sync)
        {
            var delay = Remaining(path);
            if (delay > 0) throw new SiteError(429, false, $"请求冷却中，{delay} 秒后重试");
            next.Remove(path);
            if (path == Timers) full = Math.Max(full, milliseconds()) + RefillMs;
        }
    }

    public int Throttled(string path, RetryConditionHeaderValue? retryAfter)
    {
        var interval = retryAfter?.Delta ?? (retryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(2);
        lock (sync)
        {
            var deadline = milliseconds() + Math.Max(60000L, (long)Math.Ceiling(interval.TotalMilliseconds));
            next[path] = Math.Max(next.GetValueOrDefault(path), deadline);
            return Remaining(path);
        }
    }
}
