# Database outage, recovery and next steps

## Evidence and recovery

The scheduled reboot began at 07:00 UTC on 6 December, with Windows booting at
07:01:31. MariaDB logged slow double-write flush waits during shutdown, then
reported InnoDB shutdown complete at 07:01:16. At 07:01:47 the same MariaDB
12.3.2 binary rejected `tc.log` with "Bad magic header in tc log" and stopped.
Both trader web hosts then exited during database-dependent startup. The general
Telegram watchdog also exited at 07:04 (task result 1); its precise exception has
not been established. Betfred OFF browser services stayed running independently.

The damaged log header started `41-23-05-74`; the replacement live log starts
`FE-23-05-74`. This proves the immediate file-header fault. It does not establish
what wrote the bad byte. There was no intervening server version change in the
last four logged starts. D: had about 272 GB free; the log did not report a
disk-full error. A scheduled forced reboot is a risk worth removing from the
database shutdown path, not proof of the precise corruption mechanism.

While MariaDB was stopped, all 886 data files (6.606 GiB) were copied successfully
to `D:\TraderRecovery\20261206-mariadb-offline\data`. Original `tc.log` was hash
checked against that backup and preserved separately. Normal startup, without
heuristic commit/rollback or force-recovery flags, succeeded at 11:41 UTC.

Six overdue Remington races and sixteen overdue greyhound races were held locally
before web startup. Results were not changed by that hold. The normal result
workers subsequently closed the Remington races; application APIs, fresh Betfred
prices, OFF connections and PROD/UAT publishing were checked after restart.
Verify downstream settlement separately; a local close alone is not proof of it.

## Recovery layers

- Windows MariaDB service failure policy: three normal restarts, 60-second delay.
- `Watch-MariaDBService.ps1`: independent SYSTEM task every two minutes and at
  startup, normal starts only, capped at three attempts per hour and at least five
  minutes apart. Atomic state updates. Never deletes, edits or replaces DB logs.
- `cancellation_alerts.py`: continues running when trader SQL or APIs fail. With
  separately approved `healthAlertsEnabled` configuration, after
  a persistent 30-second incident is observed, queues storage/API outage alerts
  and recovery messages in its local SQLite outbox to SPORTUNO ALERT. Detection
  latency also includes bounded query/check times. Recovers each app only after
  storage reads succeed; at most three starts/hour, minimum 60 seconds apart.
- Create `D:\CodexData\cancellation-alerts\PAUSE-APP-RECOVERY` to pause application
  restarts for maintenance; remove it to resume. This does not pause DB service
  recovery. Disable the SYSTEM recovery task for deliberate database maintenance.
- Monitor process is a user sign-in scheduled task. No alerts while this computer,
  its user session or its internet connection is unavailable; external monitoring
  remains a separate requirement.

The administrator installer copies SYSTEM-executed code into the protected
`C:\ProgramData\SportunoRecovery` directory, with administrator ownership and
Users read/execute only. Database recovery requires elevation once at install;
normal monitoring/app startup runs as the existing user. Private credentials stay
outside Git. Startup failures never trigger financial transaction heuristics.

## Controlled future reboot

**Installed and verified on 6 December:** administrator approval completed. The
daily task now runs the protected controlled-shutdown script as SYSTEM. Protected
reboot and service-watchdog script hashes match the reviewed repository sources.
Next scheduled run: **7 December 2026 at 07:00 Europe/London**. Both web APIs
returned HTTP 200 after installation. ObserveOnly was checked; an actual reboot
was not triggered during installation. Review the first real scheduled run.

`Restart-TraderMachine.ps1` now runs as the daily reboot action while
preserving its existing trigger. It marks planned maintenance, stops MariaDB
normally, allows 180 seconds for service stop plus 30 seconds for process exit,
requests an OS flush of the coordinator file if it still exists, and only then
requests the Windows reboot. It never changes recovery-log bytes. A failed stop
or flush aborts reboot and records the error. The normal service watchdog respects
the marker; it resumes on a new boot or after ten minutes if reboot was canceled.

The existing task label says 08:00 but its stored trigger is 07:00 UTC, originally
created during BST. This work preserves that schedule rather than silently
changing the user's reboot time. Configuration checks and ObserveOnly mode do
not prove a real reboot safe; inspect the next scheduled reboot log.

## SQLite assessment

Ocean remains the persistent remote store; live operations must stay independent
of its availability. SQLite is a reasonable replacement for the local working
store, with one local file per trader outside Dropbox/network shares. It removes
the database-service dependency but is not immune to disk/OS faults. Use a pinned
supported SQLite library, WAL with durable commits, explicit foreign keys, bounded
busy waits, short serialized writes, checkpoints and verified backups.

This is a repository migration, not a connection-string switch: provider classes,
MySQL-specific schema creation/upserts/date arithmetic/locks, cancellation
transactions and publication outboxes must be ported and tested. The current
horse database has 37 InnoDB tables; greyhounds has 42 InnoDB plus 19 legacy MyISAM
tables. Inventory used tables before carrying legacy data across.

Suggested migration gates:

1. Identify the required hot tables and schema contract; leave persistent history
   in Ocean and retain the agreed rolling local retention.
2. Add a SQLite repository implementation and migration tools with read-only
   source validation. No live dual settlement or duplicate publication.
3. Replay captured workloads in isolation; compare prices, markets, identities,
   results, cancellations, outbox ordering and sync output. Test process kills,
   interrupted writes, reboot, lock contention, disk-full handling and rollback.
4. Cut over one trader outside racing hours after a verified snapshot; keep the
   previous source read-only and preserve a rollback path. Migrate the other app
   only after live verification. Do not delete MariaDB until all remaining users
   of the service are identified.

No SQLite cutover has been performed during this incident.

To reinstall the controlled-reboot procedure, from an administrator PowerShell:

```powershell
& 'D:\Codex\racing\racingtrader\Monitoring\Install-MariaDBNormalRecovery.ps1' -ConfigureControlledReboot
```

It updates the next scheduled action; the installer does not request an immediate
reboot. The original scheduled task XML is preserved in the protected recovery
directory for rollback.

Recovery follow-up: six Remington races are closed and inactive but still have
unsettled winner selections. Their closure was not final settlement. Ocean sync
was healthy with zero pending records/conflicts after recovery.

References: [MariaDB coordinator logs](https://mariadb.com/docs/server/server-management/server-monitoring-logs/transaction-coordinator-log/transaction-coordinator-log-overview),
[SQLite WAL](https://sqlite.org/wal.html), [SQLite corruption guidance](https://sqlite.org/howtocorrupt.html).
