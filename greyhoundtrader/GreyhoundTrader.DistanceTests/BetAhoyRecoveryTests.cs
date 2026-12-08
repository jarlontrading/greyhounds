using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using RacingTrader.Web.Services;
using System.Text.Json;

internal static class BetAhoyRecoveryTests
{
    public static void Run(Action<bool, string> check)
    {
        var now = DateTime.UtcNow;
        check(BetAhoyFeed.RecoveryReason(now, now.AddSeconds(-30), null, 0) is null,
            "BetAhoy cold start gets time to receive its first card");
        check(BetAhoyFeed.RecoveryReason(now, now.AddSeconds(-91), now, 0) is not null,
            "Heartbeats without a race card trigger recovery");
        check(BetAhoyFeed.RecoveryReason(now, now.AddMinutes(-5), now.AddSeconds(-121), 6) is not null,
            "A silently stalled socket triggers recovery even with cached races");
        check(BetAhoyFeed.RecoveryReason(now, now.AddMinutes(-5), now.AddSeconds(-10), 6) is null,
            "Fresh websocket traffic keeps a loaded card connected");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BetAhoy:Enabled"] = "true", ["BetAhoy:UseOff"] = "true"
        }).Build();
        using var feed = new BetAhoyFeed(config, NullLogger<BetAhoyFeed>.Instance);
        check(!JsonSerializer.SerializeToElement(feed.Status).GetProperty("healthy").GetBoolean(),
            "Enabled alone cannot report a healthy BetAhoy feed");
        var start = DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds();
        var snapshot = JsonSerializer.Serialize(new object[] { 50, 1, 2, new object[] {
            new { _type = "TOURNAMENT", sportId = "27", id = "test-race", name = "11:01 Sheffield",
                startTime = start * 1000, statusName = "Pending" } } });
        feed.ObserveFrame(snapshot);
        check(JsonSerializer.SerializeToElement(feed.Status).GetProperty("healthy").GetBoolean(),
            "Fresh captured race data reports healthy");
        var race = new PricingEvent(123, 4, "Sheffield", "Sheffield 11:01", start, "0", 0);
        check(!feed.TryGetOff(race, out _), "Pending race never produces an OFF");
        feed.ObserveFrame("[68,1,2,3,{\"entityType\":\"TOURNAMENT\",\"changeType\":\"UPDATE\",\"id\":\"test-race\",\"changedProperties\":{\"statusName\":\"In Progress\",\"statusId\":\"2\"}}]");
        check(feed.TryGetOff(race, out var reason) && reason.StartsWith("BetAhoy"),
            "A captured Pending to In Progress transition still produces an OFF");
        check(JsonSerializer.SerializeToElement(feed.Status).GetProperty("offSignalsObserved").GetInt32() == 1,
            "Health endpoint records the actual observed OFF");
        check(!feed.TryGetOff(race with { StartTimeUnix = start + 60 }, out _),
            "OFF matching remains restricted to the exact race time");
        var pricingConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["BetAhoy:Enabled"] = "true", ["BetAhoy:UseFallbackPrices"] = "true" }).Build();
        using var pricing = new BetAhoyFeed(pricingConfig, NullLogger<BetAhoyFeed>.Instance);
        var f = GreyhoundShowMarketTests.Make(source: "BETSAPI");
        var time = DateTimeOffset.FromUnixTimeSeconds(f.Race.StartTimeUnix).ToString("HH:mm");
        var nodes = new List<object> { new { _type="TOURNAMENT", sportId="27", id="show", name=$"{time} Test",
            startTime=f.Race.StartTimeUnix*1000, statusName="Pending" } };
        for (var i=1;i<=6;i++) {
            nodes.Add(new { _type="OUTCOME", typeName="Race Winner", eventId="show", id=$"dog{i}", paramParticipantName1=$"Dog {i}" });
            nodes.Add(new { _type="BETTING_OFFER", id=$"offer{i}", outcomeId=$"dog{i}", isAvailable=true, odds=6 });
        }
        pricing.ObserveFrame(JsonSerializer.Serialize(new object[] {50,1,2,nodes}));
        check(pricing.ApplyFallback(f.Race,f.Feed).All(r=>r.PricingSource=="BETSAPI"), "Advisory fallback retains prior default behaviour");
        check(pricing.ApplyFallback(f.Race,f.Feed,true).All(r=>r.PricingSource=="BETAHOY"), "Complete live BetAhoy show takes over pre-show BetsAPI prices");
        var bf=f.Feed.Select(r=>r with { PricingSource="BETFRED" }).ToList();
        check(pricing.ApplyFallback(f.Race,bf,true).All(r=>r.PricingSource=="BETFRED"), "Complete Betfred show retains priority");
        pricing.ObserveFrame("[68,1,2,3,{\"entityType\":\"BETTING_OFFER\",\"changeType\":\"DELETE\",\"id\":\"offer6\"}]");
        check(pricing.ApplyFallback(f.Race,f.Feed,true).All(r=>r.PricingSource=="BETSAPI"), "Partial BetAhoy show cannot replace the field");
    }
}
