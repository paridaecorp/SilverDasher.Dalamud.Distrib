using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Fates;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace SilverDasher;

internal sealed class GameFeed(IClientState client, IObjectTable objects, ICondition conditions, IFateTable fates, IDataManager data)
{
    private readonly List<object> events = [];
    private Attribution attribution = new();
    private (uint Player, uint World, uint Map, uint Instance) scope;
    private string mode = "";
    private int visit;
    private int instanceHint;
    private long serial;
    private bool active;
    private long nextScan;
    private uint lastMap;
    private long entered;
    private uint? dummy;
    public int Visit => active ? visit : 0;
    public bool InTransition => conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51];
    public int ActiveVisit => Here() && !InTransition ? visit : 0;

    public void Reset()
    {
        events.Clear();
        attribution = new();
        scope = default;
        instanceHint = 0;
        mode = "";
        active = false;
        nextScan = 0;
        dummy = null;
        entered = 0;
        lastMap = 0;
    }

    private bool Here() => active && scope.Map == client.TerritoryType && scope.Instance == client.Instance
        && objects.LocalPlayer is { } me && me.EntityId == scope.Player && me.CurrentWorld.RowId == scope.World;

    public void OnChat(IHandleableChatMessage msg)
    {
        // Never read Echo, player chat or unrelated channels. Only send potential trigger messages.
        var kind = (int)msg.LogKind;
        if (!TriggerMessages.IsChannel(kind) || mode.Length == 0 || !Here()) return;
        var text = msg.Message.TextValue.Replace('\u202f', ' ').Replace('\u00a0', ' ').Trim();
        var own = msg.SourceKind == XivChatRelationKind.LocalPlayer;
        if (!TriggerMessages.Matches(kind, mode, own, text) || events.Count >= 128) return;
        var code = kind is 0x42 or 0x43 ? kind | ((int)msg.SourceKind << 11) : kind;
        events.Add(new { code = code.ToString("X4"), text, at = Now(), seq = ++serial });
    }

    private IPlayerCharacter? FindPlayer(ILogMessageEntity? entity)
    {
        if (entity is not { IsPlayer: true }) return null;
        var name = entity.Name.ExtractText();
        if (name.Length == 0) return null;
        IPlayerCharacter? match = null;
        foreach (var p in objects.OfType<IPlayerCharacter>())
        {
            if (entity.HomeWorldId is > 0 and < 65535 && p.HomeWorld.RowId != entity.HomeWorldId) continue;
            if (p.Name.TextValue != name) continue;
            if (match != null) return null;
            match = p;
        }
        return match;
    }

    public void OnLog(ILogMessage msg)
    {
        var id = msg.LogMessageId;
        if (id == 1350)
        {
            // /副本区检查 also works on a map with no contribution rule. Never
            // move an in-flight attempt from an old or manually selected line.
            if (Here() && msg.TryGetIntParameter(0, out var map) && msg.TryGetIntParameter(1, out var line)
                && TriggerMessages.AcceptInstance(scope.Map, scope.Instance, map, line) && instanceHint != line)
            {
                instanceHint = line;
                visit = Random.Shared.Next(1, int.MaxValue);
                mode = "";
                events.Clear();
                attribution = new();
            }
            return;
        }
        if (id is not (533 or 534 or 535 or 557 or 558) || mode.Length == 0 || events.Count >= 128 || !Here()) return;
        if (id is 557 or 558)
        {
            if (mode != "kill") return;
            var killer = FindPlayer(id == 557 ? msg.SourceEntity : msg.TargetEntity);
            var victim = id == 557 ? msg.TargetEntity : msg.SourceEntity;
            if (killer == null || victim is not { IsPlayer: false }) return;
            // As the game itself writes it: the sheet's name where there is one.
            var name = victim.ObjStrId == 0 ? "" : data.GetExcelSheet<BNpcName>().GetRowOrDefault(victim.ObjStrId)?.Singular.ExtractText() ?? "";
            if (name == "") name = victim.Name.ExtractText();
            if (name != "") attribution.HitBy(new(name, killer.EntityId, killer.Name.TextValue, killer.HomeWorld.RowId, Now()));
            return;
        }
        if (mode is not ("cast" or "eat" or "chest" or "die")) return;
        // The "began casting" and "interrupted" log messages are different ids.
        string action;
        if (id == 535)
        {
            if (mode != "eat" || !msg.TryGetIntParameter(0, out var item) || item <= 0 ||
                data.GetExcelSheet<Item>().GetRowOrDefault((uint)item % 1_000_000)?.ItemUICategory.RowId != 46) return;
            action = "食物";
        }
        else
        {
            if (!msg.TryGetStringParameter(0, out var label)) return;
            action = label.ExtractText();
            if (mode == "eat" || (mode == "chest" && action != "挖掘") ||
                (mode == "die" && action is not ("自爆" or "终极针"))) return;
        }
        if (FindPlayer(msg.SourceEntity) is not { } p) return;
        events.Add(new
        {
            action,
            actor = p.EntityId,
            name = p.Name.TextValue,
            home = p.HomeWorld.RowId,
            x = p.Position.X,
            y = p.Position.Z,
            at = Now(),
            seq = ++serial
        });
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static unsafe Ce[]? CriticalEngagements()
    {
        var container = DynamicEventContainer.GetInstance();
        if (container == null) return null;
        var rows = new List<Ce>();
        foreach (ref var entry in container->Events)
        {
            if (entry.State is not (DynamicEventState.Register or DynamicEventState.Warmup or DynamicEventState.Battle)) continue;
            rows.Add(new((int)entry.DynamicEventId, (int)entry.State, entry.Participants, entry.Progress, entry.StartTimestamp, entry.SecondsLeft, entry.SecondsDuration));
        }
        return rows.ToArray();
    }

    private static unsafe Travel? Travel()
    {
        var agent = AgentWorldTravel.Instance();
        if (agent == null || (!agent->IsInQueue && !agent->IsReady)) return null;
        return new((int)agent->DestinationWorldId, agent->IsReady ? 2 : 1, (int)agent->QueuePosition, (int)agent->QueueEstimatedWait);
    }

    public object Sample(string requested, bool debugMinions)
    {
        var me = objects.LocalPlayer;
        if (!client.IsLoggedIn || me == null || client.TerritoryType == 0 || me.CurrentWorld.RowId == 0 ||
            conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51])
        {
            var prior = lastMap;
            Reset();
            if (client.IsLoggedIn) lastMap = prior;
            return new Away(client.IsLoggedIn);
        }
        var here = (me.EntityId, me.CurrentWorld.RowId, client.TerritoryType, client.Instance);
        if (scope != here)
        {
            var prior = lastMap;
            Reset();
            scope = here;
            lastMap = scope.Map;
            if (prior != 0 && prior != scope.Map) entered = Now();
            visit = Random.Shared.Next(1, int.MaxValue);
        }
        active = true;
        // Do not continue collecting the old zone's events while the page switches rules.
        var prefix = visit + ":";
        var selected = requested.StartsWith(prefix, StringComparison.Ordinal) ? requested[prefix.Length..] : "";
        if (mode != selected) { mode = selected; events.Clear(); attribution = new(); }
        var players = new List<Player>();
        var mobs = new Dictionary<uint, (string, uint)>();
        var now = Now();
        var scan = now >= nextScan;
        var dynamicZone = scope.Map is 920 or 975 or 1252 or 1346;
        var nearby = scan ? new List<Mob>() : null;
        if (scan) nextScan = now + 1000;
        if (scan || debugMinions || mode is "kill" or "die" or "fall" or "minion" or "craft")
        {
            foreach (var obj in objects)
            {
                if (obj is IPlayerCharacter p && (debugMinions || mode is "die" or "fall" or "minion" or "craft"))
                    players.Add(new(p.EntityId, p.Name.TextValue, p.HomeWorld.RowId, p.CurrentHp, p.Position.X, p.Position.Z,
                        debugMinions || mode == "minion" ? p.CurrentMinion?.RowId ?? 0 : 0));
                else if (obj.ObjectKind == ObjectKind.BattleNpc && obj is IBattleNpc mob)
                {
                    if (mode == "kill") mobs[obj.EntityId] = (obj.Name.TextValue, mob.CurrentHp);
                    if (!scan || mob.MaxHp == 0 || obj.OwnerId is not (0 or 0xE0000000) || obj.EntityId is 0 or 0xE0000000) continue;
                    if (dynamicZone && entered != 0 && now - entered <= 90000 && mob.NameId == 541 &&
                        mob.EntityId is > 0x40000000 and < 0x50000000)
                    {
                        var candidate = mob.EntityId - 0x40000000;
                        if (dummy == null || candidate < dummy) dummy = candidate;
                    }
                    nearby!.Add(new(obj.EntityId, (int)mob.NameId, mob.BaseId, mob.CurrentHp, mob.MaxHp, mob.Level,
                        mob.Position.X, mob.Position.Z, mob.Position.Y));
                }
            }
        }
        if (mode == "kill")
        {
            attribution.Observe(mobs, now);
            foreach (var (hit, death) in attribution.Matches(now))
                events.Add(new { victim = hit.Victim, actor = death.Actor, killer = hit.Killer, name = hit.Name, home = hit.Home, at = death.At });
        }
        var localFates = fates.Where(f => f.State is FateState.Running or FateState.Preparing or FateState.Ending or FateState.Ended or FateState.Failed)
            .Select(f => new Fate((int)f.FateId, f.StartTimeEpoch, f.Progress, f.Name.TextValue,
                (int)f.Duration, f.Position.X, f.Position.Z, f.State is FateState.Ended or FateState.Failed)).ToArray();
        var frame = new Frame(now, visit, (int)scope.World, (int)scope.Map, scope.Instance != 0 ? (int)scope.Instance : instanceHint,
            scope.Player, me.Name.TextValue, me.HomeWorld.RowId, me.HomeWorld.Value.Name.ExtractText(),
            me.Position.X, me.Position.Z, conditions[ConditionFlag.UsingChocoboTaxi], players, localFates, events.ToArray(), nearby, dummy,
            scan && dynamicZone ? CriticalEngagements() : null, scan ? Travel() : null);
        events.Clear();
        return frame;
    }
}
