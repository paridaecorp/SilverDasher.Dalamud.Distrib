using Dalamud.Game.Command;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace SilverDasher;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/sdash";
    private readonly IDalamudPluginInterface plugin;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IChatGui chat;
    private readonly INotificationManager notices;
    private readonly IPluginLog log;
    private readonly IClientState client;
    private readonly GameFeed feed;
    private readonly Panel panel;
    private readonly WeatherTable weather;
    private ClientSession? window;
    private long next;
    private long lastSeen = -60000;
    private long retryAt;

    public Plugin(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework, IChatGui chat,
        IGameGui gui, IClientState client, IObjectTable objects, ICondition conditions, IFateTable fates, IDataManager data,
        ITextureProvider textures, INotificationManager notices, IPluginLog log)
    {
        this.plugin = plugin;
        this.commands = commands;
        this.framework = framework;
        this.chat = chat;
        this.notices = notices;
        this.log = log;
        this.client = client;
        feed = new(client, objects, conditions, fates, data);
        panel = new(plugin, gui, objects, textures, new GameMaps(data, textures));
        weather = Weather(data);
        var (crystals, scales) = GameNavigation.Read(data.Excel);
        Navigation.Use(crystals, scales);
        if (!commands.AddHandler(Command, new CommandInfo((_, args) => Open(args.Trim().ToLowerInvariant()))
        {
            HelpMessage = "银山雀儿 · live 实时 · history 历史 · scout 排点 · island 岛屿 · settings 设置 · account 绑定 · hide 隐藏 · unlock 解锁 · pass 穿透 · reset 复位",
            AllowedInMacros = false
        })) throw new InvalidOperationException("命令 /sdash 已被占用");
        plugin.UiBuilder.Draw += Draw;
        plugin.UiBuilder.OpenMainUi += Show;
        plugin.UiBuilder.OpenConfigUi += Settings;
        framework.Update += Tick;
    }

    // Weather chances of every map, for the time windows in the scout title.
    private static WeatherTable Weather(IDataManager data)
    {
        var rates = new Dictionary<int, (int, int)[]>();
        var maps = data.GetExcelSheet<TerritoryType>();
        var tables = data.GetExcelSheet<WeatherRate>();
        foreach (var map in maps)
        {
            if (map.WeatherRate.RowId == 0 || tables.GetRowOrDefault(map.WeatherRate.RowId) is not { } table) continue;
            rates[(int)map.RowId] = Enumerable.Range(0, Math.Min(table.Rate.Count, table.Weather.Count))
                .Select(i => ((int)table.Weather[i].RowId, (int)table.Rate[i])).Where(r => r.Item2 > 0).ToArray();
        }
        var names = data.GetExcelSheet<Lumina.Excel.Sheets.Weather>().Select(w => (Name: w.Name.ExtractText().Trim().ToLowerInvariant(), Id: (int)w.RowId))
            .Where(w => w.Name.Length > 0).GroupBy(w => w.Name).ToDictionary(g => g.Key, g => g.Select(w => w.Id).ToArray());
        return new(rates, names);
    }

    // What the game shows now: a changed setting may only count from the next login on.
    private static unsafe int Theme()
    {
        var stage = AtkStage.Instance();
        return stage == null || stage->AtkUIColorHolder == null ? 0 : stage->AtkUIColorHolder->ActiveColorThemeType;
    }
    private void Draw()
    {
        // Some moments of a journey count as not logged in: the window does not blink for them.
        if (client.IsLoggedIn || feed.InTransition) lastSeen = Environment.TickCount64;
        else if (Environment.TickCount64 - lastSeen > 5000) return;
        panel.Theme = Theme();
        panel.Draw(window, feed.ActiveVisit, feed.InTransition ? 0 : client.TerritoryType);
    }

    // The plugin puts nothing into the game, the chat log included: these are Dalamud's own notices.
    private void Say(string text, bool error = false) => notices.AddNotification(new Notification
    {
        Title = "银山雀儿", Content = text, Type = error ? NotificationType.Error : NotificationType.Info, InitialDuration = TimeSpan.FromSeconds(error ? 10 : 6)
    });

    private void Show() => Open("show");
    private void Settings() => Open("settings");

    private static bool ValidOpacity(string page) => page.StartsWith("opacity ") && int.TryParse(page[8..], out var pct) && pct is >= 10 and <= 100;

    private void Open(string page)
    {
        if (page is not ("" or "show" or "hide" or "off" or "live" or "history" or "settings" or "scout" or "island" or "account" or "lock" or "unlock" or "pass" or "reload" or "reset") && !ValidOpacity(page))
        {
            Say("/sdash [live | history | scout | island | settings | account | hide | lock | unlock | pass | opacity 10-100 | reload | reset]");
            return;
        }
        if (window is { Finished: true }) Close();
        if (page == "off")
        {
            page = "hide";
            Say("已隐藏窗口，后台上报仍在运行。");
        }
        if (page == "reload") Close();
        panel.Open(page);
        if (window == null && client.IsLoggedIn && page != "hide") Start();
    }

    private void Start()
    {
        try
        {
            window = new(plugin.ConfigDirectory.FullName, ex => log.Error(ex, "SilverDasher update failed"), libraryDirectory: plugin.AssemblyLocation.DirectoryName!, weather: weather);
            chat.ChatMessage += feed.OnChat;
            chat.LogMessage += feed.OnLog;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Cannot initialize SilverDasher");
            Retry("无法启动，请检查插件文件和 /xllog。");
        }
    }

    private void Retry(string error)
    {
        if (retryAt == 0) Say(error, true);
        retryAt = Environment.TickCount64 + 30000;
        Close();
    }

    private void Tick(IFramework _)
    {
        if (Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 200;
        if (window == null && client.IsLoggedIn && Environment.TickCount64 >= retryAt) Start();
        if (window == null) return;
        if (window.Finished)
        {
            if (window.Failed) Retry("后台连接中断，稍后重试。请检查 /xllog。");
            else Close();
            return;
        }
        try
        {
            window.Send(feed.Sample(window.Mode, false));
            if (window.Ready)
            {
                retryAt = 0;
                panel.SendContext(window);
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to read game state, stopping SilverDasher");
            Retry("获取游戏状态失败，稍后重试。");
        }
    }

    private void Close()
    {
        if (window == null) return;
        chat.ChatMessage -= feed.OnChat;
        chat.LogMessage -= feed.OnLog;
        feed.Reset();
        window.Dispose();
        window = null;
    }

    public void Dispose()
    {
        framework.Update -= Tick;
        plugin.UiBuilder.Draw -= Draw;
        plugin.UiBuilder.OpenMainUi -= Show;
        plugin.UiBuilder.OpenConfigUi -= Settings;
        commands.RemoveHandler(Command);
        Close();
        panel.Dispose();
    }
}
