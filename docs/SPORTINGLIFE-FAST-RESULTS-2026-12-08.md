# Sporting Life greyhound fast results — 8 December 2026

Sheffield 11:52 was correctly suspended from BetAhoy but remained unresulted. Sporting Life's fast page displayed a final top-three result (3 Coonough Sheila, 1 Stouke Lulu, 4 Text Roisin). The old greyhound client fetched that page only to discover full-card links; unlike the horse client, it never parsed its fast-result placings. Direct Sporting Life HTTP requests were also timing out on the machine, and sequential source polling delayed fallback sources.

The new fast parser requires an explicit Final Result card, an exact dated racecard link, meeting/time identity, explicit finishing positions and trap-image numbers. It rejects duplicate/ambiguous cards, duplicate traps, incomplete podiums and wrong-day/venue/time matches. Existing settlement validation still controls whether a result can be applied. A top-three result does not invent the remaining finishing positions.

Fast results use a separate background Sporting Life tab in the existing Chrome process on its local debugging interface. No bookmaker OFF page is navigated or closed, and no extra browser process is launched. The tab is created when absent and refreshed periodically. Direct HTTP remains a fallback. Browser access has a six-second deadline, HTTP fallback eight seconds, and capture messages a four-MiB limit.

Sporting Life fast/full, Betfred and BetsAPI run independently with a 25-second cycle budget. Ready result batches can settle/publish immediately; a failed source cannot cancel another source's result. Within a cycle, a later fuller result can add placings, while an equal/smaller result cannot replace the first accepted one. Existing replay and settlement controls remain in place.

`/api/results/status` exposes cycle and publication timestamps plus races suspended more than five minutes without a result. The supervisor monitors the result worker and overdue queue separately. Provider-result delays alert without restarting a healthy app. Application restart is also blocked while the OFF schedule is stale, retaining its cached database-independent safety schedule.

Checks include a sanitized live-card fixture, explicit 3-1-4 trap mapping, wrong-date/time/venue rejection, duplicate/incomplete cards, dead heats, first-available publication and source timeout isolation.
