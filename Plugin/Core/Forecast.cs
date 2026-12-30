using System.Text.Json;

namespace SilverDasher;

internal readonly record struct Span(long Start, long End);

// The game's own tables, read once: a map's weather chances and which ids carry a weather's name.
internal sealed record WeatherTable(Dictionary<int, (int Weather, int Percent)[]> Rates, Dictionary<string, int[]> Names)
{
    public static readonly WeatherTable Empty = new([], []);
}

// Port of the website's spawnForecast.ts: when the timed conditions of an S hold together.
internal sealed class Forecast(WeatherTable table)
{
    internal const long Period = 1_400_000, EtDay = 3 * Period, Phase = 4 * EtDay, Horizon = 14 * 86_400_000L, Week = 7 * 86_400_000L;
    private static readonly string[][] Phases =
    [
        ["new moon", "新月"], ["waxing crescent", "娥眉月", "蛾眉月"], ["first quarter", "上弦月"], ["waxing gibbous", "盈凸月"],
        ["full moon", "满月", "滿月"], ["waning gibbous", "亏凸月", "虧凸月"], ["last quarter", "下弦月"], ["waning crescent", "残月", "殘月"]
    ];
    private readonly Dictionary<(long, int, string), Span[]?> cache = [];

    internal static int Target(long at)
    {
        var bell = at / 175_000;
        var increment = (bell + 8 - bell % 8) % 24;
        var seed = unchecked((uint)(at / EtDay * 100 + increment));
        var step = unchecked((seed << 11) ^ seed);
        return (int)(((step >> 8) ^ step) % 100);
    }

    internal static bool Timed(JsonElement rule) =>
        rule.Text("type") is "weather" or "moon_phase" or "eorzea_time" || rule.Field("params").Text("calendar_rule").Length > 0;

    public Span[]? Now(int map, JsonElement[] rules, long now) => Windows(map, rules, now / Period * Period);
    public Span[]? From(int map, JsonElement[] rules, long after) => Windows(map, rules, after / Week * Week);

    // null = a condition can't be worked out, which is different from "never within the horizon".
    private Span[]? Windows(int map, JsonElement[] rules, long start)
    {
        var timed = rules.Where(Timed).ToArray();
        var key = (start, map, string.Concat(timed.Select(r => r.Text("type") + r.Field("params").GetRawText())));
        if (cache.TryGetValue(key, out var known)) return known;
        if (cache.Count > 32) cache.Clear();
        var end = start + Horizon;
        Span[]? common = [new(start, end)];
        foreach (var rule in timed)
        {
            var next = Intervals(rule, map, start, end);
            common = next == null ? null : Intersect(common, next);
            if (common == null) break;
        }
        return cache[key] = common;
    }

    private static Span[] Intersect(Span[] a, List<Span> b)
    {
        var result = new List<Span>();
        for (int i = 0, j = 0; i < a.Length && j < b.Count;)
        {
            long start = Math.Max(a[i].Start, b[j].Start), end = Math.Min(a[i].End, b[j].End);
            if (start < end) result.Add(new(start, end));
            if (a[i].End < b[j].End) i++; else j++;
        }
        return result.ToArray();
    }

    private static long? Offset(JsonElement value)
    {
        var text = value.ToString().Trim();
        if (text.StartsWith("ET", StringComparison.OrdinalIgnoreCase)) text = text[2..].Trim();
        var parts = text.Split(':');
        return parts.Length == 2 && parts[1].Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) &&
            h is >= 0 and <= 23 && m is >= 0 and <= 59 ? (h * 60 + m) * EtDay / 1440 : null;
    }
    private static Span? Range(JsonElement start, JsonElement end) => Offset(start) is { } a && Offset(end) is { } b
        ? new(a, b <= a ? b + EtDay : b) : null;
    private static Span? Range(JsonElement pair) => pair.Rows() is { Length: 2 } p ? Range(p[0], p[1]) : null;

    private static List<Span> Daily(long start, long end, Span[] ranges)
    {
        var merged = new List<Span>();
        var all = new List<Span>();
        for (var day = start / EtDay * EtDay - EtDay; day < end; day += EtDay)
            all.AddRange(ranges.Select(r => new Span(day + r.Start, day + r.End)));
        foreach (var span in all.OrderBy(s => s.Start))
            if (merged.Count > 0 && merged[^1].End >= span.Start) merged[^1] = new(merged[^1].Start, Math.Max(merged[^1].End, span.End));
            else merged.Add(span);
        return merged;
    }
    private static int PhaseOf(string name) => Array.FindIndex(Phases, p => p.Contains(name.Trim().ToLowerInvariant()));

    private List<Span>? Intervals(JsonElement rule, int map, long start, long end)
    {
        var p = rule.Field("params");
        switch (rule.Text("type"))
        {
            case "weather": return Weather(p, map, start, end);
            case "eorzea_time": return Range(p.Field("start"), p.Field("end")) is { } hours ? Daily(start, end, [hours]) : null;
            case "moon_phase":
                var wanted = p.Rows("phases").Select(n => PhaseOf(n.ToString())).ToArray();
                if (wanted.Length == 0 || wanted.Contains(-1)) return null;
                var moons = new List<Span>();
                for (var n = (start + EtDay / 2) / Phase; n * Phase - EtDay / 2 < end; n++)
                {
                    if (!wanted.Contains((int)(n % 8))) continue;
                    long opens = n * Phase - EtDay / 2, closes = opens + Phase;
                    if (moons.Count > 0 && moons[^1].End == opens) moons[^1] = new(moons[^1].Start, closes);
                    else moons.Add(new(opens, closes));
                }
                return moons;
        }
        if (p.Text("calendar_rule") == "any_et_window")
        {
            var ranges = p.Rows("et_windows").Select(Range).ToArray();
            return ranges.Length == 0 || ranges.Any(r => r == null) ? null : Daily(start, end, ranges.Select(r => r!.Value).ToArray());
        }
        if (p.Text("calendar_rule") == "first_and_later_lunar_nights")
        {
            var target = PhaseOf(p.Text("phase"));
            if (target < 0 || Range(p.Field("first_night")) is not { } first || Range(p.Field("later_nights")) is not { } later) return null;
            var nights = new List<Span>();
            for (var n = (start + EtDay / 2) / Phase; n * Phase - EtDay / 2 < end; n++)
            {
                if (n % 8 != target) continue;
                long midnight = n * Phase, last = midnight + Phase - EtDay / 2;
                nights.Add(new(midnight + first.Start, midnight + first.End));
                for (var day = midnight; day + later.Start < last; day += EtDay)
                    nights.Add(new(day + later.Start, Math.Min(day + later.End, last)));
            }
            return nights;
        }
        return null;
    }

    private List<Span>? Weather(JsonElement p, int map, long start, long end)
    {
        if (!table.Rates.TryGetValue(map, out var rates) || rates.Sum(r => r.Percent) != 100) return null;
        var ids = new HashSet<int>();
        if (p.Rows("weather_ids") is { Length: > 0 } rows)
            foreach (var row in rows) { if (row.ValueKind != JsonValueKind.Number || !row.TryGetInt32(out var id) || id <= 0) return null; ids.Add(id); }
        else
            foreach (var name in p.Rows("weather_chs"))
            {
                if (!table.Names.TryGetValue(name.ToString().Trim().ToLowerInvariant(), out var found)) return null;
                ids.UnionWith(found);
            }
        if (ids.Count == 0) return null;
        var duration = p.Field("duration_min") is { ValueKind: JsonValueKind.Number } d ? (long)(d.GetDouble() * 60_000) : 0;
        if (duration < 0 || duration > Horizon) return null;
        var result = new List<Span>();
        long? run = null;
        for (var at = (start - duration) / Period * Period; at < end; at += Period)
        {
            var target = Target(at);
            var id = rates.First(r => (target -= r.Percent) < 0).Weather;
            var match = ids.Contains(id) != p.Flag("negate");
            if (match) run ??= at;
            var boundary = match ? Math.Min(at + Period, end) : at;
            if (run is { } began && (!match || boundary == end))
            {
                var opens = Math.Max(start, began + duration);
                if (opens < boundary) result.Add(new(opens, boundary));
                run = null;
            }
        }
        return result;
    }
}

internal sealed record Cycle(long Min, long Max, long LastKill, bool Lost);
internal sealed record Status(string State, string Text, string Tone);

// Port of the website's tracker.ts for a single row: 冷却中 / 可尝试 / 等待环境 …
internal static class Tracker
{
    private const int Garlok = 2964, Laideronnette = 2953, Kirlirger = 13360;
    private static readonly JsonElement[] KirlirgerRules = JsonSerializer.Deserialize<JsonElement[]>(
        """[{"type":"weather","params":{"weather_ids":[4]}},{"type":"moon_phase","params":{"phases":["新月"]}},{"type":"eorzea_time","params":{"start":"00:00","end":"08:00"}}]""")!;

    public static string Clock(long ms)
    {
        var s = Math.Max(0, (ms + 999) / 1000);
        return $"{s / 3600:00}:{s / 60 % 60:00}:{s % 60:00}";
    }
    public static string Ago(long at, long now)
    {
        var m = Math.Max(0, (now - at) / 60000);
        return $"{m / 60:00}:{m % 60:00}";
    }

    public static Status Read(int mob, int map, JsonElement[] conditions, Cycle cycle, int? hp, long now, Forecast forecast)
    {
        if (hp is { } left) return new("spawned", $"已出现 HP {left}%", "spawned");
        var rules = mob != Kirlirger ? conditions :
            conditions.Concat(KirlirgerRules.Where(r => conditions.All(c => c.Text("type") != r.Text("type")))).ToArray();
        bool automatic = mob == Garlok, fog = mob == Kirlirger, weatherSpawn = mob == Laideronnette;
        var hasWeather = rules.Any(r => r.Text("type") == "weather");
        var missing = weatherSpawn && !hasWeather;
        long min = cycle.Min, max = cycle.Max;
        bool known = min > 0, hasMax = max > 0 && max >= min, cooling = known && now < min;
        Span? After(long at) => forecast.From(map, rules, at)?.Where(w => w.End > at).Select(w => (Span?)w).FirstOrDefault();
        var windows = automatic || missing ? null : weatherSpawn || fog ? forecast.From(map, rules, now) : forecast.Now(map, rules, now);
        var next = cooling && !automatic && !missing ? After(min) :
            windows?.Where(w => w.End > now).Select(w => (Span?)w).FirstOrDefault();
        long? First(long at) => hasWeather && After(at) is { } w ? Math.Max(at, w.Start) : null;
        var earliest = automatic && known ? First(min) : null;
        var latest = earliest != null && hasMax ? First(max) : null;
        if (automatic && latest < now)
            earliest = latest = forecast.From(map, rules, now)?.Where(w => w.Start > now).Select(w => (long?)w.Start).FirstOrDefault();
        var nextAt = earliest ?? (next is { } n && (known || fog) ? known ? Math.Max(min, n.Start) : n.Start : null);
        var state = "unknown";
        if (known)
        {
            if (automatic) state = earliest == null ? "unknown" : "automatic";
            else if (cooling) state = "cooldown";
            else if (next is { } w) state = w.Start <= now ? "ready" : "upcoming";
            else if (windows != null) state = "unavailable";
        }
        var tone = state switch { "ready" => "ready", "upcoming" or "automatic" => "amber", _ => "muted" };
        var text = state switch { "ready" => "可尝试", "upcoming" => "等待环境", "unavailable" => "预测范围内暂无共同窗口", _ => "窗口待确认" };
        if (cooling && state == "cooldown") (text, tone) = ("冷却中 " + Clock(min - now), "cooldown");
        else if (state == "upcoming" && nextAt is { } opens) text = "窗口期开始 " + Clock(opens - now);
        else if (state == "automatic")
            text = earliest > now ? "窗口期开始 " + Clock(earliest.Value - now) : latest >= now ? "窗口期结束 " + Clock(latest.Value - now) : "已进入窗口期";
        else if (state == "ready" && weatherSpawn) text = "已进入预计刷新窗口";
        else if (state == "ready" && fog) text = "已进入预计触发窗口";
        else if (state == "unknown" && fog && nextAt != null) text = "环境窗口 · 冷却待确认";
        else if (state == "ready" && max > 0)
        {
            if (max <= now) (text, tone) = ("可触发", "forced");
            // The overlay's short form: the chance that the cooldown is over, then the time to 100%.
            else text = (hasMax && !cycle.Lost && max > min ? $"{(now - min) * 100 / (max - min)}% 距强制 " : "可尝试 距强制 ") + Clock(max - now);
        }
        return cycle.Lost ? new(state, "疑似丢失-" + text, "cooldown") : new(state, text, tone);
    }
}
