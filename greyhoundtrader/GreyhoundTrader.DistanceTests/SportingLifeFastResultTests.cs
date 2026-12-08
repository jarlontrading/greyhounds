using RacingTrader.Web.Services;

internal static class SportingLifeFastResultTests
{
    public static async Task Run(Action<bool, string> check)
    {
        // Sanitized from the live Sheffield 11:52 fast-result card, 8 Dec 2026.
        const string html = """
            <div class="FastResultCard__FastResultWrapper">
              <span data-testid="header-time-course-text"><span class="time-short">11:52</span> Sheffield</span>
              <a href="/greyhounds/racecards/2026-12-08/sheffield/racecard/529166">Final Result</a>
              <div class="FastResultRide__RideRow"><span class="RidePosition">1</span><img src="/img/greyhound-traps/3.png"><span class="RideGreyhoundName">Coonough Sheila</span></div>
              <div class="FastResultRide__RideRow"><span class="RidePosition">2</span><img src="/img/greyhound-traps/1.png"><span class="RideGreyhoundName">Stouke Lulu</span></div>
              <div class="FastResultRide__RideRow"><span class="RidePosition">3</span><img src="/img/greyhound-traps/4.png"><span class="RideGreyhoundName">Text Roisin</span></div>
            </div>
            """;
        var start = new DateTimeOffset(2026, 12, 8, 11, 52, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var race = new ResultCandidate(205873063, 4, "Sheffield", "Sheffield 11:52", start);
        IReadOnlyList<ResultPage> Parse(string text, ResultCandidate? candidate = null) =>
            RacingResultClient.ParseDogFastResults(text, [candidate ?? race]);
        var result = Parse(html).Single();
        check(result.IsFinal && result.ExpectedRunnerCount is null, "Explicit final top-three card is a partial-field final, not a guessed full field");
        check(result.Runners.Select(r => r.Identifier).SequenceEqual(new[] { "3", "1", "4" }), "Fast-result positions map to traps 3-1-4, not DOM row numbers");
        check(result.Runners.Select(r => r.Name).SequenceEqual(new[] { "Coonough Sheila", "Stouke Lulu", "Text Roisin" }), "Fast result preserves provider runner names");
        check(Parse(html, race with { StartTimeUnix = start - 86400 }).Count == 0, "Fast result rejects the wrong day");
        check(Parse(html, race with { StartTimeUnix = start + 60 }).Count == 0, "Fast result rejects the wrong off time");
        check(Parse(html, race with { Meeting = "Newcastle" }).Count == 0, "Fast result rejects a different meeting");
        check(Parse(html.Replace("Final Result", "Pending")).Count == 0, "Pending cards cannot settle");
        check(Parse(html.Replace("traps/4.png", "traps/3.png")).Count == 0, "Duplicate traps cannot settle");
        check(Parse(html.Replace(">2</span>", ">3</span>")).Count == 0, "An incomplete podium cannot settle");
        check(Parse(html + html).Count == 0, "Ambiguous duplicate result cards cannot select a winner");
        check(Parse(html.Replace(">3</span>", ">2 DH</span>")).Single().Runners.Count == 3, "Second-place dead heat preserves both runners");
        var slow = new TaskCompletionSource<IReadOnlyList<ResultPage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var reader = ResultSourceRace.ReadAsync([
            _ => slow.Task,
            _ => Task.FromResult<IReadOnlyList<ResultPage>>([result])], _ => { }, CancellationToken.None).GetAsyncEnumerator())
        {
            check(await reader.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)), "A ready result publishes before a stalled source finishes");
            check(reader.Current.EventId == race.EventId, "First available result retains the exact event identity");
            slow.SetResult([]);
            check(!await reader.MoveNextAsync(), "The completed source race drains cleanly");
        }
        var failures = 0;
        var received = new List<ResultPage>();
        await foreach (var page in ResultSourceRace.ReadAsync([
            _ => Task.FromException<IReadOnlyList<ResultPage>>(new TimeoutException()),
            _ => Task.FromResult<IReadOnlyList<ResultPage>>([result])], _ => failures++, CancellationToken.None)) received.Add(page);
        check(failures == 1 && received.Count == 1, "One source timeout cannot cancel another source's result");
        var gates = new ResultProcessingGate();
        var first = await gates.EnterAsync(1, default);
        var waiting = gates.EnterAsync(1, default);
        check(!waiting.IsCompleted, "Independent result readers serialize settlement for the same race");
        using var otherRace = await gates.EnterAsync(2, default).WaitAsync(TimeSpan.FromSeconds(2));
        check(!waiting.IsCompleted, "Other races do not wait behind the same-race settlement gate");
        first.Dispose();
        check(RacingResultRepository.IgnoreLateFastResult(true, "https://www.sportinglife.com/greyhounds/fast-results", 3, 3),
            "Late fast snapshots cannot replace an accepted final at the same depth");
        check(!RacingResultRepository.IgnoreLateFastResult(true, "https://www.sportinglife.com/greyhounds/fast-results", 4, 3),
            "A deeper fast snapshot can add missing placings");
        check(!RacingResultRepository.IgnoreLateFastResult(true, "https://www.sportinglife.com/greyhounds/racecards/2026-12-08/sheffield/racecard/529166", 3, 3),
            "Full final-result amendments remain eligible");
        check(!RacingResultRepository.IgnoreLateFastResult(false, "https://www.sportinglife.com/greyhounds/fast-results", 3, 0),
            "The first fast final remains eligible");
        using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        first.Dispose();
    }
}
