namespace RacingTrader.Web.Services;

internal sealed record ShowMarketPlan(string Source, DateTime ShowUpdatedUtc,
    IReadOnlyList<long> Without, IReadOnlyList<(long A, long B)> Matches, IReadOnlyList<(long A, long B)> Forecasts);

internal static class GreyhoundShowMarketPlan
{
    public static ShowMarketPlan? Build(PricingEvent race, IReadOnlyList<FeedRunner> feed,
        IReadOnlyList<PricingRunner> runners, IReadOnlyList<GeneratedSelection> winner,
        PricingConfiguration config, DateTime now)
    {
        if (race.SportId != 4 || race.Status != "0" || race.StartTimeUnix <= new DateTimeOffset(now).ToUnixTimeSeconds()) return null;
        var source = CompleteShowSource(feed, now);
        if (source is null) return null;
        var field = feed.Where(r => !r.ExplicitNonRunner && !Vacant(r.Name)).ToList();
        var active = runners.Where(r => !r.Scratch && !Vacant(r.Name) && r.Display).ToList();
        if (active.Count != field.Count || active.Any(r => r.Result is not null)) return null;
        var rows = new List<(long Id, double Show, double Win)>();
        foreach (var f in field)
        {
            var stored = active.Where(r => r.CompetitorId == f.CompetitorId &&
                int.TryParse(r.Identifier, out var trap) && trap == f.Identifier &&
                BetfairMarketMatcher.NormalizeRunner(r.Name) == BetfairMarketMatcher.NormalizeRunner(f.Name)).ToList();
            if (stored.Count != 1) return null;
            var quote = winner.SingleOrDefault(s => s.SelectionId == stored[0].SelectionId);
            if (quote is null || quote.Active == 0 || !double.IsFinite(quote.PriceBack) || quote.PriceBack <= 1) return null;
            rows.Add((stored[0].SelectionId, f.EffectivePrice, quote.PriceBack));
        }
        rows = rows.OrderBy(r => r.Show).ThenBy(r => r.Id).ToList();
        var n = rows[1].Show <= rows[0].Show * 1.20 ? 2 : 1;
        if (rows[2].Show <= rows[0].Show * 1.10) n = 3;
        var without = rows.Take(n).Where(r => config.BettingWithoutMarkets.All(x => x.ExcludedSelectionId != r.Id)).Select(r => r.Id).ToList();
        var used = config.MatchBets.SelectMany(p => new[] { p.RunnerASelectionId, p.RunnerBSelectionId }).ToHashSet();
        var available = rows.Where(r => !used.Contains(r.Id)).OrderBy(r => r.Win).ThenBy(r => r.Id).ToList();
        var matches = new List<(long, long)>();
        // Same win-book transform and 8/11--11/8 pairing band as racing's daily sweep.
        var tax = rows.Sum(r => 1 / r.Win) - 1;
        for (var i = 0; i + 1 < available.Count;)
        {
            var a = available[i]; var b = available[i + 1];
            var wa = (1 - tax) / (a.Win - tax); var wb = (1 - tax) / (b.Win - tax);
            var pa = (wa + wb) / wa; var pb = (wa + wb) / wb;
            if (double.IsFinite(pa) && double.IsFinite(pb) && pa >= 1 + 8d / 11 && pb <= 1 + 11d / 8)
            { matches.Add((a.Id, b.Id)); i += 2; }
            else i++;
        }
        var forecasts = new List<(long, long)>();
        foreach (var (a, b) in new[] { (0, 1), (0, 2), (1, 2) })
            if (config.Forecasts.All(p => !(p.RunnerASelectionId == rows[a].Id && p.RunnerBSelectionId == rows[b].Id) &&
                                         !(p.RunnerASelectionId == rows[b].Id && p.RunnerBSelectionId == rows[a].Id)))
                forecasts.Add((rows[a].Id, rows[b].Id));
        return new(source!, field.Min(r => r.SourceUpdatedAtUtc!.Value), without, matches, forecasts);
    }

    internal static string? CompleteShowSource(IReadOnlyList<FeedRunner> feed, DateTime now)
    {
        var field = feed.Where(r => !r.ExplicitNonRunner && !Vacant(r.Name)).ToList();
        if (field.Count < 4 || field.Any(r => !r.HasPrice || !double.IsFinite(r.EffectivePrice) || r.EffectivePrice <= 1 ||
                r.SourceUpdatedAtUtc is not { } updated || updated < now.AddMinutes(-2) || updated > now.AddSeconds(5)) ||
            field.Select(r => r.CompetitorId).Distinct().Count() != field.Count ||
            field.Select(r => r.Identifier).Distinct().Count() != field.Count || field.Any(r => r.Identifier is < 1 or > 6)) return null;
        var source = field[0].PricingSource;
        if (source is not ("BETFRED" or "BETAHOY") || field.Any(r => r.PricingSource != source)) return null;
        return source;
    }

    internal static bool Vacant(string name) => name.Contains("vacant", StringComparison.OrdinalIgnoreCase);
}
