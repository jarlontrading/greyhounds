# Greyhound extra markets at show time

Greyhounds creates extra race markets on the first complete, fresh Betfred or BetAhoy show, using racing's daily-sweep selection rules. This runs inside the ordinary price transaction, not a separate timed task. A show requires at least four real dogs, unique traps and competitors, and numeric prices above 1 for every active dog from the same source, observed within two minutes. SP-only, partial, mixed or stale books do not trigger it. The stored field and names must match. OFF, resulted and past-start races cannot acquire new extras.

- Betting without: favourite; second favourite too when within 20% of the favourite's show odds; third too when within 10%.
- Match betting: adjacent similarly priced dogs, no dog reused, using racing's 8/11–11/8 pairing band.
- Forecasts: the three pairs among the first three favourites, each with A→B, B→A and reverse forecast selections.

The existing market calculator prices these markets. Complete Betfred prices retain priority; a complete BetAhoy show can replace pre-show BetsAPI prices. A partial BetAhoy book cannot replace the field. The ordinary pricing/repricing, publishing and OFF suspension paths include the new markets. No meeting markets are added and no index or fourth-place markets are enabled.

Configuration uses the existing `web_betting_without_markets`, `web_match_bet_pairs` and `web_forecast_pairs` tables. A small `web_greyhound_show_market_creation` row records event, source, observation time and count. It commits with the configuration and market rows under the event lock, so failures roll back and retries/restarts cannot duplicate or change the nominated dogs. Disabled/manual rows reserve their dogs and suffixes. The marker and a `show-markets-created` activity entry provide an audit; markers older than 30 days are removed at schema initialization. No new history archive is created.

## Resulting

The first validated available result still settles markets supported by its placings. Betting-without pays the best remaining finisher; forecasts use the explicit first and second; matches use the known order. A withdrawn match dog voids the match, as does a tied match. Existing manually voided markets stay void.

A top-three result cannot decide a match between two dogs outside the first three. Such a match remains suspended with no result, and remains eligible for full-result polling even after the base race is resulted. Sporting Life full results are read through one dedicated background tab in the existing Chrome session, separate from the fast-result tab and OFF pages. Full finishing order then settles the outstanding match. Explicit non-finishers are distinguished from blank lower placings; blank rows never count as a complete order. Pending matches participate in the existing overdue-result monitoring.

## Verification

The main distance/market suite covers show completeness and freshness, source priority, pairing and favourite rules, all three calculator outputs, forecast directions, betting-without, full-order matches, scratches, ties and partial/non-finisher results. Isolated SQL checks cover rollback/retry, idempotence, concurrent updates and manual removals. The SQL checks create and remove only a unique `rg_show_test_<guid>` database; run with an explicitly supplied `RG_CANCELLATION_TEST_MYSQL` connection and `--show-db-only`. CI runs both suites before packaging.
