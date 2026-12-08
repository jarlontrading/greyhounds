# First validated result policy — racing and greyhounds

Horse racing already parsed Sporting Life fast results and ran its fast, full and Spreadex readers independently. This release adds the same browser-backed Sporting Life capture proven on greyhounds, avoiding a dependency on direct HTTP requests that timed out on this machine. The existing fast reader polls on its own five-second cycle; full results and Spreadex do not block it.

Greyhound Sporting Life fast results now also run on an independent five-second cycle, while Sporting Life full, Betfred and BetsAPI continue independently. Race settlement/publishing is serialized per event; other events remain independent. Race results publish before the follow-up meeting update. Replay state uses concurrent collections because readers operate simultaneously.

The first trustworthy available result is processed immediately. Horse fast results retain their existing provisional/final safeguards; later fuller/final results can add placings. Greyhound late fast snapshots cannot overwrite an accepted final of equal or greater depth, while deeper data and full-result amendments remain eligible. No runner order is inferred, no result source bypasses identity/settlement validation, and no place model changes are included.

The shared monitoring report additionally distinguishes a stalled greyhound fast polling loop from a provider that is currently unreadable. The result queue still alerts on overdue races independently of source health.

Validation includes the horse result/source suite (including fast/full independence and same-race serialization), greyhound protocol/result checks (including source isolation, same-race locking and late-fast-result protection), and the shared restart-policy checks.
