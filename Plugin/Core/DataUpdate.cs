namespace SilverDasher;

// At the start and every six hours: are there newer lists or rules (OnlineData)?
internal sealed partial class ClientSession
{
    private const int DataMs = 6 * 3600_000, DataRetryMs = 10 * 60_000;
    private long nextData;

    private void UpdateData(long now)
    {
        nextData = now + DataMs;
        var current = catalog.Copy();
        _ = Fetch(async () => await online.Newer(current, stop.Token).ConfigureAwait(false) is { } lists ? () => Take(lists) : null);
        _ = Fetch(async () => await online.NewerRules(stop.Token).ConfigureAwait(false) is { } rules ? () => TakeRules(rules) : null);
        async Task Fetch(Func<Task<Action?>> get)
        {
            try { if (await get().ConfigureAwait(false) is { } apply) Send(apply); }
            catch (Exception) when (stop.IsCancellationRequested) { }
            // The old ones stay in use.
            catch (Exception e) { Send((Action)(() => { nextData = Math.Min(nextData, Json.Now + DataRetryMs); log(e); })); }
        }
    }
    private void Take(Catalog lists)
    {
        // Who has every S and SS so far gets the new ones too.
        var had = catalog.Default.Selected;
        foreach (var name in lists.Versions.Keys.ToArray()) catalog.Take(name, lists);
        catalog.Publish();
        menu = catalog.BuildMenu();
        var added = catalog.Default.Selected.Except(had).ToArray();
        if (added.Length > 0 && had.IsSubsetOf(options.Selected))
        {
            options = options with { Selected = [.. options.Selected, .. added] };
            Save();
        }
        Subscribe();
        nextView = 0;
    }
    private void TakeRules(IslandRule[] rules)
    {
        Islands.Use(rules);
        nextView = 0;
    }
}
