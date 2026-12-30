namespace SilverDasher;

internal static class TriggerMessages
{
    // LogMessage 1350 carries TerritoryType and the public instance as integers.
    public static bool AcceptInstance(uint territory, uint instance, int reportedTerritory, int line) =>
        instance == 0 && territory != 0 && reportedTerritory == territory && line is >= 1 and <= 9;

    // LogKind is the channel, independent of the source and target relationship bits.
    // ErrorMessage (60) also carries the "bag full" notice after a catch.
    public static bool IsChannel(int kind) => kind is 0x39 or 0x42 or 0x43 or 0x3e or 0x3c;

    public static bool Matches(int kind, string mode, bool own, string text)
    {
        return kind switch
        {
            0x39 when text.StartsWith("感觉到了强大的恶名精英的气息") => true,
            0x39 when mode == "discard" => text.StartsWith("舍弃了“"),
            0x39 when mode == "leve" => text.StartsWith("理符任务“") && text.EndsWith("”开始。"),
            0x39 when mode == "chest" => text is "发现隐藏的宝箱！" or "成功打开了宝箱的锁！" or "将陷阱引来的魔物全部打倒了！",
            0x3e when mode == "chest" => text.Length > 6 && text.StartsWith("获得了") && text.EndsWith("金币。")
                && text.AsSpan(3, text.Length - 6).IndexOfAnyExcept("0123456789,") < 0,
            0x42 when mode == "craft" => text.Contains("制作") && text.EndsWith("成功！"),
            0x43 when mode == "gather" && own => text.Contains("获得了“"),
            0x43 when mode == "fish" => (own && text.Contains("成功钓上了")) ||
                text.Contains("放生了。") || text.Contains("放回到了钓场中。"),
            0x3c when mode == "fish" => text.StartsWith("背包已满，无法获得"),
            _ => false
        };
    }
}
