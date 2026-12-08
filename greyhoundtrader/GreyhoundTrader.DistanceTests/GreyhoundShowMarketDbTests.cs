using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using RacingTrader.Web.Services;

internal static class GreyhoundShowMarketDbTests
{
    public static async Task Run()
    {
        var configured = Environment.GetEnvironmentVariable("RG_CANCELLATION_TEST_MYSQL")
            ?? throw new InvalidOperationException("Explicit isolated SQL test connection required");
        var name = "rg_show_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(configured) { Database = "mysql" };
        await using var admin = new MySqlConnection(builder.ConnectionString); await admin.OpenAsync();
        await new MySqlCommand($"CREATE DATABASE `{name}`", admin).ExecuteNonQueryAsync();
        try
        {
            builder.Database = name;
            var cs = builder.ConnectionString;
            await using var setup = new MySqlConnection(cs); await setup.OpenAsync();
            await new MySqlCommand("""
                CREATE TABLE spuno_events(event_id BIGINT PRIMARY KEY,status VARCHAR(8)) ENGINE=InnoDB;
                CREATE TABLE web_betting_without_markets(event_id BIGINT,excluded_selection_id BIGINT,market_suffix INT,
                  display_order INT,enabled BOOL,voided BOOL,updated_at_utc DATETIME(6),
                  UNIQUE(event_id,excluded_selection_id),UNIQUE(event_id,market_suffix)) ENGINE=InnoDB;
                CREATE TABLE web_match_bet_pairs(event_id BIGINT,runner_a_selection_id BIGINT,runner_b_selection_id BIGINT,
                  market_suffix INT,display_order INT,enabled BOOL,voided BOOL,updated_at_utc DATETIME(6),
                  UNIQUE(event_id,market_suffix)) ENGINE=InnoDB;
                CREATE TABLE web_forecast_pairs LIKE web_match_bet_pairs;
                CREATE TABLE web_activity_log(activity_type VARCHAR(64),sport_id INT,event_id BIGINT,
                  meeting VARCHAR(240),event_name VARCHAR(240),message TEXT,created_at_utc DATETIME(6)) ENGINE=InnoDB;
                INSERT INTO spuno_events VALUES(501001,'0'),(501002,'0'),(501003,'0');
                """, setup).ExecuteNonQueryAsync();
            var calculator = new RacingMarketCalculator();
            var repository = new RacingFeedRepository(cs, calculator, NullLogger<RacingFeedRepository>.Instance);
            await repository.EnsureShowMarketSchemaAsync(default);
            async Task<bool> Create(long id, bool rollback = false)
            {
                await using var c = new MySqlConnection(cs); await c.OpenAsync();
                await using var t = await c.BeginTransactionAsync();
                await using var row = new MySqlCommand("SELECT status FROM spuno_events WHERE event_id=@id FOR UPDATE", c, t);
                row.Parameters.AddWithValue("@id", id); await row.ExecuteScalarAsync();
                var f = GreyhoundShowMarketTests.Make(id: id);
                var result = await repository.CreateShowMarketsAsync(c, t, f.Race, f.Feed, f.Runners,
                    calculator.Build(f.Race, f.Runners, f.Configuration), f.Configuration, default);
                if (rollback) await t.RollbackAsync(); else await t.CommitAsync();
                return result;
            }
            async Task<long> Count(string table, long id) => Convert.ToInt64(await new MySqlCommand(
                $"SELECT COUNT(*) FROM {table} WHERE event_id={id}", setup).ExecuteScalarAsync());
            void Check(bool value, string message) { if (!value) throw new Exception(message); }
            Check(await Create(501001, rollback: true), "Rollback scenario attempted creation");
            foreach (var table in new[] { "web_betting_without_markets", "web_match_bet_pairs", "web_forecast_pairs",
                "web_greyhound_show_market_creation", "web_activity_log" })
                Check(await Count(table, 501001) == 0, $"Rollback left rows in {table}");
            Check(await Create(501001), "Retry creates after rollback");
            Check(!await Create(501001), "Same show is idempotent");
            Check(await Count("web_activity_log", 501001) == 1, "Retry duplicated activity");
            foreach (var table in new[] { "web_betting_without_markets", "web_match_bet_pairs", "web_forecast_pairs" })
                Check(await Count(table, 501001) == 3, $"Expected three stable rows in {table}");
            var results = await Task.WhenAll(Create(501002), Create(501002));
            Check(results.Count(x => x) == 1 && await Count("web_greyhound_show_market_creation", 501002) == 1,
                "Concurrent sweeps must create exactly once");
            var manual = GreyhoundShowMarketTests.Make(id: 501003);
            var a = manual.Runners[0].SelectionId; var b = manual.Runners[1].SelectionId;
            await new MySqlCommand($"""
                INSERT INTO web_betting_without_markets VALUES(501003,{a},9200,1,0,0,UTC_TIMESTAMP(6));
                INSERT INTO web_match_bet_pairs VALUES(501003,{a},{b},9100,1,0,0,UTC_TIMESTAMP(6));
                INSERT INTO web_forecast_pairs VALUES(501003,{b},{a},9300,1,0,0,UTC_TIMESTAMP(6));
                """, setup).ExecuteNonQueryAsync();
            Check(await Create(501003), "Remaining available markets still create");
            foreach (var table in new[] { "web_betting_without_markets", "web_match_bet_pairs", "web_forecast_pairs" })
                Check(Convert.ToInt64(await new MySqlCommand($"SELECT COUNT(*) FROM {table} WHERE event_id=501003 AND enabled=0", setup)
                    .ExecuteScalarAsync()) == 1, "Manual disabled market must stay disabled");
            Check(await Count("web_match_bet_pairs", 501003) == 3, "Reserved pair was duplicated or prevented other matches");
            Console.WriteLine("PASS: isolated show-market SQL rollback, retry, concurrency and manual-removal checks");
        }
        finally
        {
            MySqlConnection.ClearAllPools();
            await new MySqlCommand($"DROP DATABASE `{name}`", admin).ExecuteNonQueryAsync();
        }
    }
}
