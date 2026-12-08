# BetAhoy greyhound feed recovery — 8 December 2026

The morning startup logged a 20-second timeout waiting for DOMContentLoaded. Its existing retry recovered: live BetAhoy runner quotes were subsequently visible. The old implementation offered no health endpoint and could keep a silently stalled socket for up to the 30-minute browser refresh interval.

The feed now:

- waits for navigation commit, then gives the actual websocket/race card 90 seconds to initialise;
- reconnects if no race card arrives, the browser/page/socket closes, or websocket messages stop for more than two minutes;
- retries after ten seconds and retains the existing 30-minute refresh;
- exposes `/api/betahoy/status` with enabled/useOff, health, socket connection, last frame/data/OFF, race/outcome/fresh-price counts, observed OFF count, recoveries and last error.

Health requires fresh received websocket traffic and a loaded race card; being enabled is insufficient. OFF matching still requires an observed Pending → In Progress transition, statusId 2, the exact matched race time/meeting, and a signal no older than two minutes. The existing Betfred/BetsAPI/scheduled-off safeguards remain unchanged.

Deterministic checks cover startup grace, silent transport, heartbeats without a card, healthy reception, a real protocol-shaped OFF transition, and wrong-time rejection. No Betfred service/browser configuration changes are included.
