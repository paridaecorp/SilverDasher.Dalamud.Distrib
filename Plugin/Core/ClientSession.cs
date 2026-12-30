using System.Text.Json;
using System.Threading.Channels;

namespace SilverDasher;

// Samples, commands, MQTT messages and completed requests are reduced by a single worker.
// Only immutable display snapshots cross back into Draw/Update.
internal sealed partial class ClientSession : IDisposable
{
    private readonly Channel<object> queue = Channel.CreateUnbounded<object>(new() { SingleReader = true });
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private readonly Action<Exception> log;
    private readonly SiteClient api;
    private readonly Relay relay;
    private readonly Preferences preferences;
    private readonly Catalog catalog;
    private readonly OnlineData online;
    private readonly bool updates;
    private readonly bool offline;
    private ReceiveOptions options;
    private Frame? frame;
    // Between two maps or worlds: the frame left behind. The lists stay up and go on, the connection is kept.
    private Frame? held;
    private long left;
    internal long KeepLoading = 180_000, KeepLogout = 60_000;
    private LiveFeed live;
    private Reports reports;
    private Policy policy = new([], 0);
    private Scout scout;
    private Board? board;
    private JsonElement islands;
    private int assigned, manual, picked, minutes;
    private string page = "", status = "连接中", note = "", error = "";
    private bool map;
    private long nextView, fetched, nextPolicy, nextLocal;
    private readonly Forecast forecast;
    private readonly HashSet<string> pending = [];
    private int epoch;
    public volatile string Mode = "";
    public volatile Snapshot? View;
    private volatile Menu menu;
    public Menu Menu => menu;
    public bool Finished => worker.IsCompleted;
    public bool Failed => worker.IsFaulted;
    public bool Ready => View != null;
    // Seconds until 刷新 works again.
    public int TimerWait => Math.Max(api.TimerWait, boardAt == 0 ? 0 : (int)Math.Max(0, (boardAt + ManualMs - api.Now + 999) / 1000));

    public ClientSession(string directory, Action<Exception> onError, SiteClient? fixture = null, string? libraryDirectory = null, WeatherTable? weather = null, HttpMessageHandler? files = null)
    {
        log = onError;
        forecast = new(weather ?? WeatherTable.Empty);
        scout = new(forecast);
        offline = fixture != null;
        api = fixture ?? new();
        preferences = new(directory);
        // Tests that bring no files of their own don't go online for them.
        updates = fixture == null || files != null;
        online = new(Path.Combine(directory, "data"), files);
        catalog = online.Load();
        catalog.Publish();
        options = preferences.Read(catalog);
        minutes = preferences.Minutes;
        menu = catalog.BuildMenu();
        reports = new(catalog);
        live = new(catalog);
        relay = new(u => Send(u), api, libraryDirectory ?? AppContext.BaseDirectory);
        worker = Task.Run(Run);
    }

    public void Send(object item)
    {
        if (item is Update { Topic.Length: > 0 } && queue.Reader.CanCount && queue.Reader.Count > 512) return;
        queue.Writer.TryWrite(item);
    }
    private void Subscribe() =>
        relay.Configure((frame ?? held) is { } f ? catalog.Topics(options, f.World, f.Territory) : [], options.Catalog);
    private void Leave(bool loading)
    {
        if (left == 0) left = Json.Now;
        var over = Json.Now - left >= (loading ? KeepLoading : KeepLogout);
        relay.Away(over);
        if (frame != null) { held = frame; Reset(null); }
        if (!over) return;
        View = null;
        if (held != null) { held = null; Subscribe(); }
        if (!loading) Logout();
    }
    // Visit 0: shown, but nothing can be done with it and the game map gets none of it.
    private void Hold(Frame f)
    {
        nextView = Json.Now + 1000;
        if (View is { } old)
            View = old with { Visit = 0, At = Json.Now, Options = options, Live = Live(f, Json.Now), History = live.History, Notice = live.Notice, Busy = false };
    }

    private async Task Run()
    {
        try
        {
            await foreach (var msg in queue.Reader.ReadAllAsync(stop.Token))
            {
                try
                {
                    switch (msg)
                    {
                        case Away a: Leave(a.Loading); break;
                        case Frame f:
                            if (Json.Now - f.At > 3000) continue;
                            Sample(f);
                            break;
                        case Update u: Receive(u); break;
                        case Action done: done(); break;
                        default: Control(JsonSerializer.SerializeToElement(msg)); nextView = 0; break;
                    }
                    if (Json.Now < nextView) continue;
                    if (frame != null) Publish(frame);
                    else if (held != null) Hold(held);
                }
                catch (Exception ex)
                {
                    error = "无法处理当前数据";
                    if (Json.Now >= nextLog) { nextLog = Json.Now + 30000; log(ex); }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { relay.Dispose(); api.Dispose(); online.Dispose(); }
    }
    private long nextLog;
    private (uint Home, string Name)? identity;
    private void Logout()
    {
        if (identity == null) return;
        identity = null; View = null;
        reports = new(catalog); live = new(catalog);
        status = "连接中"; nextPolicy = 0; policy = new([], 0);
        rules = default;
    }
    private void Reset(Frame? f)
    {
        if (pending.Contains("rules")) nextPolicy = 0;
        epoch++; pending.Clear();
        // The old view stays until the next one is ready: clearing it here made the window blink.
        frame = f; Mode = "";
        if (f != null) { held = null; left = 0; }
        scout = new(forecast); board = null; boardAt = 0; islands = default; assigned = manual = picked = 0;
        fetched = nextLocal = nextView = 0; error = note = "";
        ResetExtras();
        ResetIsland();
        ResetTriggers();
        Subscribe();
    }
    private void Sample(Frame f)
    {
        if (identity != (f.Home, f.Name)) { Logout(); identity = (f.Home, f.Name); }
        if (!offline) relay.Observe(f);
        if (frame?.Visit != f.Visit) Reset(f);
        frame = f;
        if (updates && f.At >= nextData) UpdateData(f.At);
        ObserveIsland(f);
        if (api.Ready)
        {
            if (f.At >= nextPolicy) LoadPolicy(f);
            Refresh(f, false);
            LoadExtras(f);
            LoadIsland(f);
            LoadZone(f);
            Contribute(f);
        }
        if (status == "已连接")
            reports.Scan(f, assigned, policy, options.Catalog, relay.Enqueue, n => live.Accept(n, options, f, true));
        if (options.Enabled && f.At >= nextLocal && (!f.Island || assigned > 0))
        {
            nextLocal = f.At + 3000;
            foreach (var e in f.Fates)
                if (!e.Ended || e.Progress >= 100)
                    live.Accept(new("f", e.Id, f.Island ? 0 : f.World, f.Territory, f.Island ? assigned : f.Instance,
                        e.Progress, 0, Reports.Coord(e.X), Reports.Coord(e.Y)), options, f, true);
        }
        if (board != null) scout.Observe(f, catalog, board.Instance);
    }
    private void Receive(Update u)
    {
        if (u.Status.Length > 0)
        {
            status = u.Status;
            if (status == "已连接") reports = new(catalog);
            nextView = 0; return;
        }
        if ((frame ?? held) is not { } f) return;
        var doc = JsonSerializer.Deserialize<JsonElement>(u.Payload);
        if (u.Topic == "isl")
        {
            if (frame != null && f.Island && doc.Num("vis") == f.Visit && doc.Num("m") == f.Territory && doc.Num("n") > 0)
            {
                assigned = doc.Num("n"); nextView = 0;
            }
        }
        else if (live.Decode(u.Topic, doc) is { } n) live.Accept(n, options, f);
    }

    private void Rebuild(Frame f)
    {
        if (!scout.Loaded) return;
        var before = board?.Instance;
        board = scout.Build(f.Instance, picked, f.At);
        if (before != null && before != board.Instance) ResetLine();
    }

    private void Publish(Frame f)
    {
        var now = Json.Now;
        Rebuild(f);
        var info = status == "已连接" ? "上报中" : status;
        View = new(f.Visit, (uint)f.Territory, now, catalog.WorldName(f.World), catalog.MapName(f.Territory), info,
            board, fetched, f.Island ? Explore(f) : null, error, note, pending.Contains("action"), preferences.Name, options,
            Live(f, now), live.History, minutes, BuildHud(f, now), Extras(f, now)) { Share = shared, WorldId = f.World, Notice = live.Notice, Zones = zones };
        nextView = now + 1000;
    }

    private void Save()
    {
        try { preferences.Save(options); }
        catch (Exception) { note = "设置未能保存到本机"; }
    }
    private void Control(JsonElement msg)
    {
        var ui = msg.Text("ui"); var text = msg.Text("text"); var value = msg.Num("value"); var on = msg.Flag("on");
        var before = options;
        switch (ui)
        {
            case "context": page = msg.Text("page"); map = msg.Flag("map"); Look((uint)Math.Max(0, msg.Num("shown"))); return;
            case "option":
                options = text switch
                {
                    "enabled" => options with { Enabled = on },
                    "overlay" => options with { Overlay = on },
                    "catalog" => options with { Catalog = on },
                    "zone" => options with { Zone = on },
                    "local" => options with { Local = on },
                    _ => options
                };
                if (!options.Enabled || !options.Overlay) live.Clear();
                break;
            case "scope" when text is "dc" or "here" or "all" or "custom": options = options with { Scope = text }; break;
            case "servers": options = options with { Servers = msg.Rows("keys").Select(k => int.Parse(k.ToString())).ToArray() }; break;
            case "choose":
                var set = new HashSet<string>(options.Selected);
                foreach (var key in msg.Rows("keys")) { if (on) set.Add(key.ToString()); else set.Remove(key.ToString()); }
                options = options with { Selected = set }; break;
            case "default": options = options with { Scope = "all", Local = false, Zone = false, Selected = catalog.Default.Selected }; break;
            case "clear": live.ClearHistory(); return;
            case "dismiss": live.Dismiss(text); return;
            default:
                if (frame is not { } f || msg.Num("visit") != f.Visit) return;
                switch (ui)
                {
                    case "refresh": Refresh(f, true); break;
                    case "line" when f.Instance == 0 && board?.Lines.Contains(value) == true:
                        picked = value; note = ""; ResetLine(); ResetTriggers(); Rebuild(f); break;
                    case "minutes" when value is 0 or 60 or 90: 
                        minutes = preferences.Minutes = value; Save(); break;
                    case "count-reset" when Placed:
                        preferences.Resets[LineKey(f)] = Json.Now; Save(); break;
                    case "count-restore" when Placed:
                        preferences.Resets.Remove(LineKey(f)); Save(); break;
                    case "share": if (f.Island) ShareIsland(f); else Share(f); break;
                    case "pick" when f.Island: Pick(f, text); break;
                    case "island": manual = value; islandKills.Clear(); due.Remove("island-kills"); break;
                    case "bind": case "unbind": case "working": case "failure": case "kill": case "privacy":
                        Submit(f, ui, text, value, msg.Num("minutes"), msg.Field("anonymous") is { ValueKind: JsonValueKind.True or JsonValueKind.False } a ? a.GetBoolean() : null); break;
                }
                return;
        }
        if (before != options) { Subscribe(); Save(); }
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        stop.Cancel();
    }
}
