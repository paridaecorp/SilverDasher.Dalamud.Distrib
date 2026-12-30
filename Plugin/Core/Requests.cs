using System.Text.Json;

namespace SilverDasher;

internal sealed partial class ClientSession
{
    private void Request(string name, string route, Action<JsonElement> apply, object? body = null, Action<string>? fail = null)
    {
        if (!api.Ready || !pending.Add(name)) return;
        int generation = epoch;
        _ = Fetch();
        async Task Fetch()
        {
            JsonElement data = default;
            Exception? problem = null;
            try { data = await api.Request(route, body, stop.Token).ConfigureAwait(false); }
            catch (Exception e) { problem = e; }
            if (stop.IsCancellationRequested) return;
            Send((Action)(() =>
            {
                if (epoch != generation) return;
                pending.Remove(name);
                nextView = 0;
                if (problem == null) { apply(data); return; }
                if (problem is SiteError { Status: 401 } && !api.Ready)
                {
                    due.Clear(); boardAt = nextPolicy = 0;
                    if (trigger != null) trigger.Next = 0;
                }
                if (problem is SiteError { Unbound: true }) { preferences.Name = preferences.Token = ""; Save(); }
                var message = problem switch { SiteError => problem.Message, OperationCanceledException => "请求超时", _ => "请求失败" };
                if (fail != null) fail(message);
                else if (problem is SiteError { Status: 401 or 403 }) error = message;
            }));
        }
    }

    private void LoadPolicy(Frame f)
    {
        nextPolicy = f.At + 300000;
        Request("policy", "api/hunts/trigger-mobs", data =>
        {
            var ids = new Dictionary<int, int[]>();
            foreach (var field in data.EnumerateObject())
                if (int.TryParse(field.Name, out var id)) ids[id] = field.Value.Rows().Select(x => x.GetInt32()).ToArray();
            policy = policy with { Allowed = ids, Until = Json.Now + 600000 };
        });
        Request("settings", "api/hunts/plugin-settings", data =>
        {
            int Rate(string key, int fallback) => data.Num(key) is >= 6 and <= 60 and var n && n % 6 == 0 ? n : fallback;
            policy = policy with
            {
                Hunt = Rate("hunt_report_seconds", 6),
                Ordinary = Rate("ordinary_fate_report_seconds", 24),
                Exploration = Rate("exploration_fate_report_seconds", 6)
            };
        });
        Request("rules", "api/hunts/discard-rules?minion=1", data =>
        {
            if (rules.ValueKind == JsonValueKind.Object && JsonElement.DeepEquals(rules, data)) return;
            rules = data; ResetTriggers();
        });
    }
    // 刷新 by hand: the site keeps a board for a few seconds anyway.
    private const int ManualMs = 15000;
    private long boardAt;
    private void Refresh(Frame f, bool force)
    {
        if (!force && !(f.Island ? page == "island" || assigned == 0 : Scouting)) return;
        if (!api.Ready || pending.Contains("board")) return;
        var wait = f.Island ? force ? 5000 : IslandMs : force ? ManualMs : BoardMs;
        // A new map or world starts at 0 and loads at once.
        if (boardAt != 0 && api.Now - boardAt < wait || !f.Island && api.TimerWait > 0) return;
        boardAt = Math.Max(1, api.Now);
        var url = f.Island ? $"api/hunts/exploration/{f.Territory}?overview=1" :
            $"api/hunts/timers?tracker=1&all_worlds=1&spawn_scan=1&territory={f.Territory}&world_id={f.World}";
        Request("board", url, data =>
        {
            if (f.Island) islands = data;
            else { scout.Load(data, f); Rebuild(f); }
            error = ""; fetched = Json.Now;
        }, fail: message => error = message);
    }

    private void Submit(Frame f, string ui, string text, int line, int ago = 0, bool? anonymous = null)
    {
        if (!api.Ready) { note = "请等待插件登录"; return; }
        if (pending.Contains("action")) return;
        note = "";
        void Fail(string message) => note = message;
        if (ui == "bind")
        {
            Request("action", "api/accounts/overlay/pair", r =>
            {
                if (r.Text("token").Length == 0 || r.Text("username").Length == 0) { note = "绑定失败"; return; }
                preferences.Token = r.Text("token"); preferences.Name = r.Text("username");
                note = "已绑定"; Save();
            }, new { code = text.Trim() }, Fail);
            return;
        }
        var token = preferences.Token;
        if (token == "") return;
        if (ui == "unbind")
        {
            Request("action", "api/hunts/overlay/cycle/0/0/0", _ =>
            {
                preferences.Token = preferences.Name = ""; note = "已解除绑定"; Save();
            }, new { token, action = "unbind" }, Fail);
            return;
        }
        if (board is not { Mob: > 0 } b || b.Instance != line || b.Mob.ToString() != text || line < 0 || error.Length != 0 || Json.Now - fetched > 120000) return;
        var path = $"api/hunts/overlay/cycle/{f.World}/{b.Mob}/{line}";
        var when = DateTimeOffset.UtcNow.AddMinutes(-Math.Clamp(ago, 0, 360));
        Request("action", path, state =>
        {
            if (board?.Instance != line || board.Mob != b.Mob || token != preferences.Token) return;
            var payload = new Dictionary<string, object> { { "token", token }, { "action", ui == "kill" ? "report_kill" : ui } };
            // The first report needs the player's choice: 实名 or 匿名.
            if (anonymous is { } hidden) payload["anonymous"] = hidden;
            else if (!state.Flag("privacy_chosen") && ui != "privacy") payload["anonymous"] = true;
            var on = !state.Rows("working").Any(p => p.Flag("mine"));
            if (ui == "kill") payload["at"] = when.ToString("O");
            if (ui == "working") payload["on"] = on;
            if (ui == "failure") { payload["cycle"] = state.Text("cycle"); payload["request_id"] = Guid.NewGuid().ToString(); }
            Request("action", path, _ =>
            {
                note = ui switch { "kill" => "已上报击杀", "failure" => "已记录失败", "working" => on ? "已标记施工" : "已停止施工", _ => anonymous == true ? "将保持匿名" : "已改为实名" };
                due.Remove("cycle"); due.Remove("working");
            }, payload, Fail);
        }, new { token, action = "state" }, Fail);
    }
}
