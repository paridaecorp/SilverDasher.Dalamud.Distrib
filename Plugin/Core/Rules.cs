using System.Text.Json;

namespace SilverDasher;

// The overlay's triggerRules.ts: texts for the actions that trigger an S.
internal static class Rules
{
    private const double EtMinute = 35000.0 / 12;
    public static readonly uint[] Colors = [0xb91c1c, 0x1d4ed8, 0x7e22ce, 0x047857, 0xc2410c, 0x0e7490, 0xbe185d, 0x4d7c0f];
    public static uint Color(int index) => Colors[index % Colors.Length];

    private static (string Name, string Verb) Words(string action) => action switch
    {
        "craft" => ("制作", "做"),
        "cast" => ("施放", "放"),
        "gather" => ("采集", "采"),
        "eat" => ("进食", "吃"),
        "die" => ("死亡", "倒下"),
        "chest" => ("开宝箱", "开"),
        "leve" => ("开理符", "开"),
        "fish" => ("钓鱼", "钓"),
        "fall" => ("摔落", "摔"),
        "porter" => ("陆行鸟运输", "坐"),
        "minion" => ("带宠物", "靠近"),
        "kill" => ("击杀", "打"),
        _ => ("丢弃", "丢")
    };
    public static string Name(string action) => Words(action).Name;
    public static string Verb(string action) => Words(action).Verb;

    public static string Text(JsonElement rule, string action)
    {
        var item = rule.Text("itemName");
        var others = rule.Rows("others").Select(x => x.ToString()).ToArray();
        var any = string.Join("或", others.Prepend(item == "" ? "任意物品" : item));
        int required = rule.Num("required", 1), least = rule.Num("minPerLine", 1), crowd = rule.Num("crowd");
        var times = required > 1 ? $"，共 {required} 次" : "";
        var needs = rule.Text("needs") is { Length: > 0 } n ? "，需要" + n : "";
        var weather = rule.Rows("weather");
        return action switch
        {
            "craft" => $"制作{(rule.Flag("hq") ? " HQ " : "")}{any}{times}",
            "cast" => $"在候选点位施放{any}{times}",
            "minion" => $"{(crowd > 0 ? crowd + " 人同时" : "")}带{(item == "" ? "任意宠物" : item)}到候选点位" +
                (weather.Length > 0 ? "，天气" + string.Join("或", weather.Select(w => w.ToString())) : ""),
            "fall" => "在本图摔到只剩 1 点血" + times,
            "porter" => "坐陆行鸟运输穿过地图南北分界线" + times,
            "fish" => $"钓上{any}并放进背包{times}",
            "gather" when rule.Flag("each") => $"采集{string.Join("和", others.Prepend(item))}，各 {required} 次",
            "gather" => $"采集{any}{times}",
            "eat" or "die" => (rule.Field("radius").Number() > 0 ? "在候选点位" : "在本图任意位置") + (action == "eat" ? "吃任意食物" : "死亡") + times + needs,
            "chest" => "在本图挖宝图并打开宝箱" + times,
            "leve" => "在本图开始佣兵或军队理符" + times,
            _ => (least > 1 ? $"一次丢至少 {least} 个{any}" : "丢" + any) + times
        };
    }

    // Real ms until the rule's Eorzea time begins; 0 = it is on, or it works at any time.
    public static long UntilHours(JsonElement rule, long now)
    {
        if (rule.Rows("hours") is not { Length: 2 } hours) return 0;
        int start = hours[0].GetInt32(), end = hours[1].GetInt32();
        var minute = now / EtMinute % 1440;
        var on = start == end || (start < end ? start <= (int)minute && (int)minute < end : (int)minute >= start || (int)minute < end);
        return on ? 0 : (long)((start - minute + 1440) % 1440 * EtMinute);
    }
    public static string Hours(JsonElement rule) => rule.Rows("hours") is { Length: 2 } h
        ? "ET " + string.Join("–", h.Select(m => $"{m.GetInt32() / 60:00}:{m.GetInt32() % 60:00}")) : "";

    // Past a finished attempt whose outcome is unknown, the count starts over.
    public static int Shown(int count, int required) =>
        required <= 1 ? count : count > 0 && count % required == 0 ? required : count % required;

    // 破裂的隆卡人偶, 破裂的隆卡器皿 → 人偶, 器皿
    public static string[] Short(string[] names)
    {
        var shared = 0;
        if (names.Length > 1) while (names.All(n => n.Length > shared && n[shared] == names[0][shared])) shared++;
        return names.Any(n => n.Length <= shared) ? names : names.Select(n => n[shared..]).ToArray();
    }
    public static double Distance(IEnumerable<(double X, double Y)> points, float x, float y) =>
        points.Select(p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y))).DefaultIfEmpty(double.PositiveInfinity).Min();
    public static (double X, double Y)[] Points(JsonElement rows) => rows.Rows().Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2)
        .Select(p => (p[0].Number(), p[1].Number())).ToArray();
}
