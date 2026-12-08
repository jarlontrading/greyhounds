using AngleSharp.Html.Parser;
using Microsoft.Extensions.Logging.Abstractions;
using RacingTrader.Web.Services;
using System.Text.Json;

internal static class GreyhoundShowMarketTests
{
    internal sealed record Fixture(PricingEvent Race, List<FeedRunner> Feed, List<PricingRunner> Runners,
        PricingConfiguration Configuration, IReadOnlyList<GeneratedSelection> Winner, DateTime Now);

    internal static Fixture Make(double[]? odds = null, string source = "BETFRED", long id = 501001)
    {
        var now = DateTime.UtcNow;
        var race = new PricingEvent(id, 4, "Test", "Test show", new DateTimeOffset(now.AddHours(1)).ToUnixTimeSeconds(), "0", 0);
        odds ??= [6, 6, 6, 6, 6, 6];
        var market = id * 10000 + 9001;
        var feed = odds.Select((price, i) => new FeedRunner(i + 1, $"Dog {i + 1}", i + 1, "show", price,
            true, false, null, "{}", price, now, source)).ToList();
        var runners = feed.Select(f => new PricingRunner { EventId = id, MarketId = market,
            SelectionId = market * 100 + f.Identifier, CompetitorId = f.CompetitorId, Name = f.Name,
            Identifier = f.Identifier.ToString("00"), Price = f.Price, Active = true, Display = true }).ToList();
        var configuration = new PricingConfiguration(true, true, true, false, false, false, null, null, [], [], []);
        var winner = new RacingMarketCalculator().Build(race, runners, configuration).Single(m => m.Name == "Race Winner").Selections;
        return new(race, feed, runners, configuration, winner, now);
    }

    public static void Run(Action<bool, string> check)
    {
        var f = Make();
        ShowMarketPlan? Plan(Fixture x) => GreyhoundShowMarketPlan.Build(x.Race, x.Feed, x.Runners, x.Winner, x.Configuration, x.Now);
        var plan = Plan(f)!;
        check(plan is not null && plan.Source == "BETFRED", "Complete Betfred show creates a plan");
        check(Plan(Make(source: "BETAHOY"))?.Source == "BETAHOY", "Complete BetAhoy show also creates a plan");
        check(Plan(Make(source: "BETSAPI")) is null, "Pre-show BetsAPI prices do not create extras");
        check(plan!.Without.Count == 3 && plan.Forecasts.Count == 3 && plan.Matches.Count == 3,
            "Equal six-dog show follows racing's co-favourite, top-three forecast and balanced-match rules");
        check(plan.Matches.SelectMany(p => new[] { p.A, p.B }).Distinct().Count() == 6, "Automatic match bets never reuse a dog");
        check(Plan(Make([2, 4, 6, 8, 11, 16]))!.Without.Count == 1, "Clear favourite gets one betting-without market");
        check(Plan(Make([2, 2.3, 5, 7, 11, 21]))!.Without.Count == 2, "Second favourite within twenty percent also gets betting-without");
        check(Plan(Make([3, 3.1, 3.2, 10, 15, 21]))!.Without.Count == 3, "Third favourite within ten percent also gets betting-without");
        var first = f.Feed[0];
        foreach (var bad in new[] { first with { HasPrice = false }, first with { Price = 0, PricingPrice = null },
            first with { PricingPrice = double.PositiveInfinity }, first with { SourceUpdatedAtUtc = f.Now.AddMinutes(-3) },
            first with { SourceUpdatedAtUtc = f.Now.AddMinutes(1) }, first with { PricingSource = "BETAHOY" },
            first with { Name = "Wrong dog" }, first with { Identifier = 6 }, first with { CompetitorId = 6 } })
        {
            var changed = f.Feed.ToList(); changed[0] = bad;
            check(Plan(f with { Feed = changed }) is null, "Partial/stale/mixed/invalid or mismatched shows cannot create markets");
        }
        check(Plan(f with { Race = f.Race with { Status = "2" } }) is null, "OFF races cannot acquire new markets");
        check(Plan(f with { Race = f.Race with { StartTimeUnix = new DateTimeOffset(f.Now.AddSeconds(-1)).ToUnixTimeSeconds() } }) is null,
            "Past-start races cannot acquire new markets");
        check(Plan(Make([3, 3, 3])) is null, "At least four active dogs are required, as in racing's daily sweep");
        var without = new PricingBettingWithout(plan.Without[0], 9205, 50, false, false);
        var match = plan.Matches[0]; var forecast = plan.Forecasts[0];
        var reserved = f.Configuration with {
            BettingWithoutMarkets = [without], MatchBets = [new(match.A, match.B, 9107, false, false)],
            Forecasts = [new(forecast.B, forecast.A, 9308, false, false)] };
        var remaining = Plan(f with { Configuration = reserved })!;
        check(!remaining.Without.Contains(without.ExcludedSelectionId), "Manual betting-without removal is respected");
        check(remaining.Matches.All(p => p.A != match.A && p.B != match.A && p.A != match.B && p.B != match.B),
            "Manual match selections remain reserved");
        check(remaining.Forecasts.Count == 2, "Reverse-order existing forecast pair is not duplicated");

        var config = f.Configuration with {
            BettingWithoutMarkets = plan.Without.Select((id, i) => new PricingBettingWithout(id, 9200 + i, 50 + i, true, false)).ToList(),
            MatchBets = plan.Matches.Select((p, i) => new PricingMatchBet(p.A, p.B, 9100 + i, true, false)).ToList(),
            Forecasts = plan.Forecasts.Select((p, i) => new PricingForecast(p.A, p.B, 9300 + i, true, false)).ToList() };
        var markets = new RacingMarketCalculator().Build(f.Race, f.Runners, config);
        check(markets.Count(m => m.MarketId % 10000 is >= 9100 and <= 9319) == 9, "All nine extra market shells are generated and priced");
        check(markets.Where(m => m.MarketId % 10000 is >= 9100 and <= 9319).All(m => m.Active && m.Display &&
            m.Selections.All(s => s.Active == 1 && double.IsFinite(s.PriceBack) && s.PriceBack > 1)), "Extra markets have usable prices and active selections");
        var all = markets.SelectMany(m => m.Selections).Select(s => new PricingRunner { EventId = s.EventId, MarketId = s.MarketId,
            SelectionId = s.SelectionId, CompetitorId = s.CompetitorId, Name = s.Name, MarketName = s.MarketName,
            Identifier = s.Identifier, Price = s.PriceBack, Active = s.Active != 0, Display = s.Display != 0, Scratch = s.Scratch != 0 }).ToList();
        var podium = new[] { new ResultRunner("Dog 1", 1, "Finished", "1"), new ResultRunner("Dog 2", 2, "Finished", "2"), new ResultRunner("Dog 3", 3, "Finished", "3") };
        var positions = new Dictionary<string, int> { ["trap:1"] = 1, ["trap:2"] = 2, ["trap:3"] = 3 };
        var forecastSelections = all.Where(r => r.MarketId % 10000 == 9300).ToList();
        check(RacingResultRepository.SettleForecast(forecastSelections, podium, all, true), "Forecast settles from an explicit first and second");
        check(forecastSelections.Select(s => s.Result).SequenceEqual(new[] { "1", "0", "1" }), "Straight winner and reverse forecast both win for the nominated pair");
        RacingResultRepository.SettleForecast(forecastSelections, [podium[1] with { Position = 1 }, podium[0] with { Position = 2 }], all, true);
        check(forecastSelections.Select(s => s.Result).SequenceEqual(new[] { "0", "1", "1" }), "Opposite forecast order results correctly");
        var withoutSelections = all.Where(r => r.MarketId % 10000 == 9200).ToList();
        check(RacingResultRepository.SettleWithout(withoutSelections, positions, true), "Betting-without settles from known remaining finishers");
        check(withoutSelections.Single(s => s.Identifier == "02").Result == "1" && withoutSelections.Count(s => s.Result == "1") == 1,
            "Second finisher wins the market excluding the first finisher");
        var tiedPositions = new Dictionary<string,int>(positions) { ["trap:3"] = 2 };
        RacingResultRepository.SettleWithout(withoutSelections, tiedPositions, true);
        check(withoutSelections.Count(s=>s.Result=="1")==2, "Betting-without preserves both joint best remaining finishers");
        var outside = new List<PricingRunner> { f.Runners[3], f.Runners[4] };
        var partial = new ResultPage(f.Race.EventId, 4, "test", podium, null, true);
        check(!RacingResultRepository.SettleMatch(outside, positions), "Two dogs outside the podium are not guessed into an order");
        check(RacingResultRepository.DeferMatchForFullOrder(9102, outside, positions, partial), "Incomplete final podium leaves that match pending");
        var completePositions = new Dictionary<string, int>(positions) { ["trap:4"] = 5, ["trap:5"] = 4 };
        check(RacingResultRepository.SettleMatch(outside, completePositions) && outside[1].Result == "1" && outside[0].Result == "0",
            "Full finishing order settles a match between fourth and fifth correctly");
        outside[0].Scratch = true;
        RacingResultRepository.SettleMatch(outside, completePositions);
        check(outside.All(s => s.Result == RacingResultCodes.Void), "Late non-runner still voids its match");
        outside[0].Scratch = false; foreach (var r in outside) r.Result = null;
        completePositions["trap:4"] = 4;
        RacingResultRepository.SettleMatch(outside, completePositions);
        check(outside.All(s => s.Result == RacingResultCodes.Void), "A tied match is void rather than arbitrarily choosing a winner");
        var fullRuns = Enumerable.Range(1, 6).Select(i => new { run_status = "RUNNER", cloth_number = i,
            finish_position = i <= 3 ? i : 0, run_description = i <= 3 ? "Finished" : "DNF", greyhound = new { name = $"Dog {i}" } });
        var json = JsonSerializer.Serialize(new { props = new { pageProps = new { race = new { runs = fullRuns } } } });
        using var http = new HttpClient();
        var client = new RacingResultClient(http, null!, NullLogger<RacingResultClient>.Instance);
        var dateText = DateTimeOffset.FromUnixTimeSeconds(f.Race.StartTimeUnix).ToLocalTime().ToString("ddd d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var document = new HtmlParser().ParseDocument($"<body>{dateText} Final Result 6 ran<script id='__NEXT_DATA__'>{json}</script></body>");
        var full = client.ParseDogDocument(new(f.Race.EventId, 4, f.Race.Meeting, f.Race.Name, f.Race.StartTimeUnix), "test", document);
        check(full.IsFinal && full.ExpectedRunnerCount == 6 && full.Runners.Count == 6 && full.Runners.Count(r => r.Position is null) == 3,
            "Full results retain explicit non-finishers instead of looking like an incomplete three-dog result");
        check(!RacingResultRepository.DeferMatchForFullOrder(9102, outside, positions, full), "A complete declared field does not defer two non-finishers forever");
        var incompleteDocument = new HtmlParser().ParseDocument($"<body>{dateText} Final Result 6 ran<script id='__NEXT_DATA__'>{json.Replace("DNF", "")}</script></body>");
        var incomplete = client.ParseDogDocument(new(f.Race.EventId, 4, f.Race.Meeting, f.Race.Name, f.Race.StartTimeUnix), "test", incompleteDocument);
        check(incomplete.IsFinal && incomplete.ExpectedRunnerCount is null && incomplete.Runners.Count == 3,
            "Blank lower placings remain incomplete rather than being treated as non-finishers");
    }
}
