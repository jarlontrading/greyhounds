using MySqlConnector;

namespace RacingTrader.Web.Services;

internal sealed partial class RacingFeedRepository
{
    private readonly SemaphoreSlim _showSchemaLock = new(1, 1);
    private bool _showSchemaReady;

    internal async Task EnsureShowMarketSchemaAsync(CancellationToken ct)
    {
        if (_showSchemaReady) return;
        await _showSchemaLock.WaitAsync(ct);
        try
        {
            if (_showSchemaReady) return;
            await using var connection = OpenConnection(); await connection.OpenAsync(ct);
            await using var command = new MySqlCommand("""
                CREATE TABLE IF NOT EXISTS web_greyhound_show_market_creation (
                  event_id BIGINT NOT NULL PRIMARY KEY, source_name VARCHAR(16) NOT NULL,
                  source_updated_at_utc DATETIME(6) NOT NULL, created_at_utc DATETIME(6) NOT NULL,
                  markets_added INT NOT NULL) ENGINE=InnoDB;
                DELETE FROM web_greyhound_show_market_creation
                  WHERE created_at_utc<UTC_TIMESTAMP()-INTERVAL 30 DAY LIMIT 1000;
                """, connection);
            await command.ExecuteNonQueryAsync(ct);
            _showSchemaReady = true;
        }
        finally { _showSchemaLock.Release(); }
    }

    // The caller already holds the race row lock. Configuration, market rows and
    // the once-only marker commit together; publication retries reuse those IDs.
    internal async Task<bool> CreateShowMarketsAsync(MySqlConnection connection, MySqlTransaction transaction,
        PricingEvent race, IReadOnlyList<FeedRunner> feed, IReadOnlyList<PricingRunner> runners,
        IReadOnlyList<GeneratedMarket> markets, PricingConfiguration configuration, CancellationToken ct)
    {
        if (race.SportId != 4 || race.Status != "0" || race.StartTimeUnix <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            GreyhoundShowMarketPlan.CompleteShowSource(feed, DateTime.UtcNow) is null) return false;
        await using (var existing = new MySqlCommand("SELECT 1 FROM web_greyhound_show_market_creation WHERE event_id=@id;", connection, transaction))
        {
            existing.Parameters.AddWithValue("@id", race.EventId);
            if (await existing.ExecuteScalarAsync(ct) is not null) return false;
        }
        // Include disabled rows: manual removals reserve their IDs/slots and must
        // never be silently re-enabled by the automatic show sweep.
        var without = new List<PricingBettingWithout>();
        var matches = new List<PricingMatchBet>();
        var forecasts = new List<PricingForecast>();
        await using (var query = new MySqlCommand("""
            SELECT excluded_selection_id,market_suffix,display_order,enabled,voided FROM web_betting_without_markets WHERE event_id=@id;
            SELECT runner_a_selection_id,runner_b_selection_id,market_suffix,enabled,voided FROM web_match_bet_pairs WHERE event_id=@id;
            SELECT runner_a_selection_id,runner_b_selection_id,market_suffix,enabled,voided FROM web_forecast_pairs WHERE event_id=@id;
            """, connection, transaction))
        {
            query.Parameters.AddWithValue("@id", race.EventId);
            await using var reader = await query.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) without.Add(new(reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetBoolean(3), reader.GetBoolean(4)));
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) matches.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetBoolean(3), reader.GetBoolean(4)));
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) forecasts.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetBoolean(3), reader.GetBoolean(4)));
        }
        var reserved = configuration with { BettingWithoutMarkets = without, MatchBets = matches, Forecasts = forecasts };
        var winner = markets.FirstOrDefault(m => m.Name == "Race Winner");
        if (winner is null) return false;
        var plan = GreyhoundShowMarketPlan.Build(race, feed, runners, winner.Selections, reserved, DateTime.UtcNow);
        if (plan is null) return false;
        var added = 0;
        var usedWithout = without.Select(m => m.MarketSuffix).ToHashSet();
        var usedMatches = matches.Select(m => m.MarketSuffix).ToHashSet();
        var usedForecasts = forecasts.Select(m => m.MarketSuffix).ToHashSet();
        foreach (var id in plan.Without)
        {
            var suffix = Allocate(usedWithout, 9200); if (suffix is null) continue;
            await using var insert = new MySqlCommand("""
                INSERT INTO web_betting_without_markets(event_id,excluded_selection_id,market_suffix,display_order,enabled,voided,updated_at_utc)
                VALUES(@id,@a,@suffix,@order,1,0,UTC_TIMESTAMP(6));
                """, connection, transaction);
            Bind(insert, id, 0, suffix.Value, RacingMarketCalculator.BettingWithoutDisplayOrderStart + suffix.Value - 9200);
            added += await insert.ExecuteNonQueryAsync(ct);
        }
        foreach (var (table, pairs, slots, first, order) in new[] {
            ("web_match_bet_pairs", plan.Matches, usedMatches, 9100, RacingMarketCalculator.MatchBetDisplayOrderStart),
            ("web_forecast_pairs", plan.Forecasts, usedForecasts, 9300, RacingMarketCalculator.ReservedNewMarketDisplayOrderStart) })
        {
            foreach (var pair in pairs)
            {
                var suffix = Allocate(slots, first); if (suffix is null) continue;
                await using var insert = new MySqlCommand($"""
                    INSERT INTO {table}(event_id,runner_a_selection_id,runner_b_selection_id,market_suffix,display_order,enabled,voided,updated_at_utc)
                    VALUES(@id,@a,@b,@suffix,@order,1,0,UTC_TIMESTAMP(6));
                    """, connection, transaction);
                Bind(insert, pair.A, pair.B, suffix.Value, order + suffix.Value - first);
                added += await insert.ExecuteNonQueryAsync(ct);
            }
        }
        await using (var marker = new MySqlCommand("""
            INSERT INTO web_greyhound_show_market_creation(event_id,source_name,source_updated_at_utc,created_at_utc,markets_added)
            VALUES(@id,@source,@updated,UTC_TIMESTAMP(6),@added);
            INSERT INTO web_activity_log(activity_type,sport_id,event_id,meeting,event_name,message,created_at_utc)
            VALUES('show-markets-created',4,@id,@meeting,@name,@message,UTC_TIMESTAMP(6));
            """, connection, transaction))
        {
            marker.Parameters.AddWithValue("@id", race.EventId); marker.Parameters.AddWithValue("@source", plan.Source);
            marker.Parameters.AddWithValue("@updated", plan.ShowUpdatedUtc); marker.Parameters.AddWithValue("@added", added);
            marker.Parameters.AddWithValue("@meeting", race.Meeting); marker.Parameters.AddWithValue("@name", race.Name);
            marker.Parameters.AddWithValue("@message", $"Complete {plan.Source} show: created {added} match/without/forecast markets using racing selection rules.");
            await marker.ExecuteNonQueryAsync(ct);
        }
        return added > 0;

        void Bind(MySqlCommand command, long a, long b, int suffix, int order)
        {
            command.Parameters.AddWithValue("@id", race.EventId); command.Parameters.AddWithValue("@a", a);
            command.Parameters.AddWithValue("@b", b); command.Parameters.AddWithValue("@suffix", suffix); command.Parameters.AddWithValue("@order", order);
        }
    }

    private static int? Allocate(HashSet<int> used, int first)
    {
        for (var suffix = first; suffix < first + 20; suffix++) if (used.Add(suffix)) return suffix;
        return null;
    }
}
