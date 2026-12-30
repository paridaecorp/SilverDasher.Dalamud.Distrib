using System.Text.Json;
using System.Text.RegularExpressions;

namespace SilverDasher;

internal sealed partial class ClientSession
{
    private JsonElement rules;
    private TriggerRun? trigger;
    private void ResetTriggers() { trigger = null; Mode = ""; mine = null; due.Remove("mine"); }
    private void Contribute(Frame f)
    {
        if (rules.ValueKind != JsonValueKind.Object) return;
        if (trigger == null)
        {
            var rule = rules.Rows("results").FirstOrDefault(x => x.Num("territoryId") == f.Territory);
            var action = rule.Text("action");
            if (rule.Num("mobId") == 0)
            {
                rule = rules.Rows("kills").FirstOrDefault(x => x.Num("territoryId") == f.Territory);
                action = "kill";
            }
            trigger = new(rule, action == "" ? "discard" : action);
        }
        var run = trigger;
        if (run.Mob == 0) return;
        if (Mode.Length == 0) Mode = f.Visit + ":" + run.Action;
        var address = "api/hunts/trigger-state?world=" + f.World + "&mob=" + run.Mob;
        var line = f.Instance > 0 ? f.Instance : picked;
        if (line > 0) address += "&instance=" + line;
        if (f.At >= run.Next && !pending.Contains("phase"))
        {
            run.Next = f.At + 30000;
            Request("phase", address, result => { if (trigger == run) run.Apply(result); });
        }
        if (run.Instance < 0 || line > 0 && line != run.Instance) return;
        run.Observe(f);
        LoadMine(f, run);
        if (pending.Contains("credit")) return;
        var payload = run.Take(f.At);
        if (payload == null) return;
        payload["world"] = f.World; payload["instance"] = run.Instance; payload["mob"] = run.Mob;
        payload["guest"] = preferences.Guest;
        if (preferences.Token.Length != 0) payload["token"] = preferences.Token;
        else payload.Remove("token");
        Request("credit", "api/hunts/overlay/contribute", result =>
        {
            if (trigger != run) return;
            run.Received(result);
            if (result.Field("mine").ValueKind == JsonValueKind.Number) mine = (MineKey(f, run), result.Num("mine"));
        }, payload, _ => run.Retry(f.At));
    }
}

// Tracks one confirmed visit and instance. Only structured evidence leaves this class,
// never the chat lines used to identify a local action.
internal sealed class TriggerRun(JsonElement rule, string action)
{
    public int Mob => rule.Num("mobId");
    public string Action => action;
    public int Instance = -1;
    public long Next;
    private JsonElement state;
    public JsonElement State => state;
    public JsonElement Rule => rule;
    // The server's clock minus this PC's.
    public long Offset { get; private set; }
    private long readyUntil, flush, notice, lastSeen, settle, completed, claim, claimTime, fishAt, killAt, started;
    private int tries, side;
    private bool ridden, passed, beaten;
    private JsonElement dig, found;
    private string released = "";
    private int point = -1;
    private readonly Dictionary<uint, uint> hp = [];
    private readonly Dictionary<uint, long> selfDestruct = [];
    private readonly List<Dictionary<string, object>> batch = [];
    private readonly List<object> kills = [];
    private object[] sentKills = [];
    private Dictionary<string, object>? retry;
    private long retryAt;
    private int retries;
    private Dictionary<string, object>? sent;
    public void Apply(JsonElement data)
    {
        if (data.Text("phase") == "") return;
        if (state.Text("phase") == "ready" && data.Text("phase") != "ready")
        {
            hp.Clear(); point = -1; ridden = passed = false;
            if (data.Text("phase") != "spawned") { completed = claim = 0; batch.Clear(); kills.Clear(); retry = null; }
        }
        state = data;
        if (data.Time("now") is > 0 and var server) Offset = server - Json.Now;
        Instance = data.Num("instance", -1);
        Next = Json.Now + (state.Text("phase") switch { "ready" => 15000, "spawned" => 20000, _ => 60000 });
        readyUntil = Json.Now + 45000;
        // The weather is about to change: ask right after that.
        if (data.Field("weather").Field("until").Number() is > 0 and var until) Next = Math.Min(Next, Math.Max(Json.Now + 1000, (long)(until * 1000) - Offset + 500));
        if (data.Time("windowStart") > Json.Now) Next = Math.Min(Next, data.Time("windowStart") + 1000);
    }

    internal static (string Item, int Qty, bool Hq, string Who)? Parse(string mode, string text)
    {
        var pattern = mode switch
        {
            "discard" => @"^舍弃了“(?<i>.+)” ?×(?<n>[\d,]+)。$",
            "gather" => @"获得了“(?<i>.+)”(?: ?×(?<n>[\d,]+))?。$",
            "craft" => @"^(?:(?<who>.*)制作“(?<i>.+)”(?:×(?<n>[\d,]+))?成功！|“(?<i>.+)”(?:×(?<n>[\d,]+))?制作成功！)$",
            "fish" => @"成功钓上了(?<i>.+?)（[\d.]+星寸）(?: ?×(?<n>[\d,]+))?。$",
            "leve" => @"^理符任务“(?<i>[^：]*(?:任务|任務|指令|讨伐委托)：.+)”开始。$",
            _ => ""
        };
        if (pattern == "") return null;
        var match = Regex.Match(text, pattern);
        if (!match.Success) return null;
        var raw = match.Groups["i"].Value;
        var item = Regex.Replace(raw, @"[\ue000-\uf8ff]", "").Trim();
        if (item.Length is 0 or > 64) return null;
        var quantity = int.TryParse(match.Groups["n"].Value.Replace(",", ""), out var n) ? n : 1;
        return (item, Math.Clamp(quantity, 1, 9999), raw.Contains('\ue03c'), match.Groups["who"].Value);
    }
    private bool Active(long at)
    {
        if (state.Text("phase") != "ready" || at > readyUntil) return false;
        var hours = rule.Rows("hours");
        if (hours.Length != 2) return true;
        int start = hours[0].GetInt32(), end = hours[1].GetInt32(), minute = (int)(at * 12 / 35000 % 1440);
        return start == end || (start < end ? minute >= start && minute < end : minute >= start || minute < end);
    }
    private int Point(float x, float y)
    {
        var points = rule.Rows("points");
        if (points.Length == 0) return 0;
        var radius = rule.Field("radius") is { ValueKind: JsonValueKind.Number } r ? r.GetDouble() : 0;
        return Array.FindIndex(points, p => Math.Pow(p[0].GetDouble() - x, 2) + Math.Pow(p[1].GetDouble() - y, 2) <= radius * radius);
    }
    private void Add(Frame f, string item, int qty = 1, Player? actor = null, bool hq = false, bool position = false)
    {
        if (item == "" || batch.Count >= 160) return;
        var entry = new Dictionary<string, object>
        {
            ["item"] = item,
            ["quantity"] = qty,
            ["at"] = f.At,
            ["key"] = Guid.NewGuid().ToString("N"),
            ["hq"] = hq
        };
        if (actor != null)
        {
            entry["own"] = actor.Id == f.Id; entry["name"] = actor.Name; entry["world"] = actor.Home;
        }
        if (position)
        {
            float x = actor?.X ?? f.X, y = actor?.Y ?? f.Y;
            if (Point(x, y) < 0) return;
            entry["x"] = x; entry["y"] = y;
        }
        if (batch.Count == 0) flush = f.At + 700;
        if (action == "fish") flush = f.At + 1500;
        batch.Add(entry);
    }
    private static Player Actor(JsonElement e) => new((uint)e.Long("actor"), e.Text("name"), (uint)e.Long("home"),
        0, e.Field("x").GetSingle(), e.Field("y").GetSingle(), 0);
    public void Observe(Frame f)
    {
        var active = Active(f.At);
        foreach (var raw in f.Events)
        {
            var e = JsonSerializer.SerializeToElement(raw);
            var text = e.Text("text");
            if (text.StartsWith("感觉到了强大的恶名精英的气息")) { notice = f.At; continue; }
            if (!active) continue;
            if (action == "kill")
            {
                var target = rule.Rows("targets").FirstOrDefault(row => row.Text("name") == e.Text("victim")).Num("id");
                if (target == 0 || e.Long("home") == 0) continue;
                kills.Add(new { target, actor = e.Long("actor"), at = e.Long("at"), name = e.Text("name"), world = e.Long("home") });
                if (killAt == 0) killAt = f.At + 30000;
                continue;
            }
            if (e.Text("action") is { Length: > 0 } label)
            {
                if (action == "chest" && label == "挖掘") dig = e;
                else if (action == "cast" && label == rule.Text("itemName") || action == "eat" && label == "食物")
                    Add(f, label, actor: Actor(e), position: true);
                else if (action == "die")
                {
                    var player = Actor(e);
                    if (f.At - selfDestruct.GetValueOrDefault(player.Id) > 6000)
                        Add(f, "死亡", actor: player, position: true);
                    selfDestruct[player.Id] = f.At;
                }
                continue;
            }
            if (action == "chest")
            {
                if (text == "发现隐藏的宝箱！" && f.At - dig.Long("at") < 10000) found = dig;
                if (text == "成功打开了宝箱的锁！" && f.At - found.Long("at") < 900000)
                {
                    Add(f, "宝箱", actor: Actor(found), position: true); found = default; beaten = false; started = f.At;
                }
                if (text == "将陷阱引来的魔物全部打倒了！") beaten = true;
                if (beaten && text.EndsWith("金币。") && started > 0) { settle = f.At + 3000; started = 0; }
                continue;
            }
            if (action == "fish" && !text.Contains("成功钓上了"))
            {
                var match = Regex.Match(text, @"(?:无法持有更多的|背包已满，无法获得|将钓到的|将上钩的)(.+?)(?:，.*放生了。|。|×[\d,]+放生了。|放回到了钓场中。)$");
                if (match.Success)
                {
                    released = match.Groups[1].Value; fishAt = f.At;
                    batch.RemoveAll(r => r["item"].Equals(released));
                }
                continue;
            }
            if (Parse(action, text) is not { } parsed) continue;
            if (action == "fish" && released == parsed.Item && f.At - fishAt <= 1500) continue;
            var wanted = rule.Text("itemName");
            if (wanted != "" && wanted != parsed.Item && !rule.Rows("others").Any(x => x.ToString() == parsed.Item)) continue;
            if (parsed.Qty < rule.Num("minPerLine") || rule.Flag("hq") && !parsed.Hq) continue;
            Player? crafter = null;
            if (action == "craft")
            {
                if (parsed.Who == "" || (Convert.ToInt32(e.Text("code"), 16) >> 11) == 1)
                    crafter = new(f.Id, f.Name, f.Home, 0, f.X, f.Y, 0);
                else
                {
                    var matches = f.Players.Where(p => p.Name == parsed.Who).ToArray();
                    if (matches.Length != 1) continue;
                    crafter = matches[0];
                }
            }
            Add(f, parsed.Item, parsed.Qty, crafter, parsed.Hq);
        }
        if (!active) return;
        if (action is "die" or "fall")
            foreach (var p in f.Players)
            {
                var before = hp.GetValueOrDefault(p.Id);
                hp[p.Id] = p.Hp;
                if (action == "die" && before > 0 && p.Hp == 0 && f.At - selfDestruct.GetValueOrDefault(p.Id) > 6000)
                {
                    Add(f, "死亡", actor: p, position: true);
                    selfDestruct[p.Id] = f.At;
                }
                if (action == "fall" && before > 1 && p.Hp == 1) Add(f, "摔落", actor: p, position: true);
            }
        if (action == "porter")
        {
            int sign = Math.Sign(f.Y);
            if (f.Taxi && ridden && !passed && sign != 0 && side != 0 && side != sign)
            { Add(f, "陆行鸟运输"); passed = true; started = f.At; }
            if (!f.Taxi && ridden && passed) { settle = f.At + 3000; started = 0; passed = false; }
            if (sign != 0) side = sign;
            ridden = f.Taxi;
        }
        if (action == "minion")
        {
            bool Right(Player p) => p.Pet != 0 && (rule.Num("itemId") == 0 || p.Pet == rule.Num("itemId"));
            var at = Point(f.X, f.Y);
            var weather = state.Field("weather");
            if (!f.Players.Any(p => p.Id == f.Id && Right(p)) || f.Players.Count(Right) < rule.Num("crowd", 1) ||
                rule.Rows("weather").Length > 0 && (!weather.Flag("ok") || weather.Long("until") * 1000 < f.At)) at = -1;
            if (at != point && at >= 0)
                Add(f, rule.Text("itemName") is { Length: > 0 } pet ? pet : "宠物", position: true);
            point = at;
        }
    }
    public Dictionary<string, object>? Take(long now)
    {
        if (retry != null)
        {
            if (now < retryAt) return null;
            sent = retry; retry = null; if (sent.ContainsKey("sentAt")) sent["sentAt"] = now; return sent;
        }
        retries = 0;
        if (batch.Count > 0 && (now >= flush || batch.Count >= 40))
        {
            var rows = batch.Take(40).ToArray(); batch.RemoveRange(0, rows.Length);
            lastSeen = (long)rows[^1]["at"];
            return sent = new() { ["events"] = rows, ["sentAt"] = now };
        }
        if (kills.Count > 0 && (now >= killAt || kills.Count >= 100))
        {
            sentKills = kills.Take(100).ToArray(); kills.RemoveRange(0, sentKills.Length); killAt = now + 15000;
            return sent = new() { ["kills"] = sentKills, ["sentAt"] = now };
        }
        if (claim != 0 && notice >= lastSeen - 1500 && notice - lastSeen <= (action is "chest" or "porter" ? 900000 : 10000)
            && now >= claimTime && tries < 5)
        {
            claimTime = now + new[] { 5000, 10000, 20000, 30000, 45000 }[tries++];
            return sent = new() { ["claim"] = claim };
        }
        if (completed != 0 && now >= settle && notice < lastSeen - 1500 && started == 0 &&
            state.Text("phase") == "ready" && now <= readyUntil && rule.Text("needs") == "" &&
            now - lastSeen < (action is "chest" or "porter" ? 900000 : 120000))
        {
            var id = completed; completed = 0;
            return sent = new() { ["settle"] = id };
        }
        return null;
    }
    public void Received(JsonElement result)
    {
        if (sent == null) return;
        if (sent.ContainsKey("events"))
        {
            claim = result.Long("last"); tries = 0; claimTime = 0;
            completed = result.Long("completed"); settle = Json.Now + 3000;
        }
        if (sent.ContainsKey("kills"))
            foreach (var row in result.Rows("pending"))
                if (row.TryGetInt32(out var index) && index >= 0 && index < sentKills.Length) kills.Add(sentKills[index]);
        if (sent.ContainsKey("claim") && result.Flag("saved")) claim = 0;
        Apply(result); sent = null;
    }
    public void Retry(long now)
    {
        if (sent != null && retries++ < 2) { retry = sent; retryAt = now + 15000; }
    }
}
