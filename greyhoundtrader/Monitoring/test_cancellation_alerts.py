import tempfile
import json
import unittest
from pathlib import Path

import cancellation_alerts as alerts


class CancellationAlertsTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.path = Path(self.directory.name) / "state.sqlite"
        self.db = alerts.open_state(self.path)
        self.row = dict(sport=2, meeting_key="FAKENHAM", meeting="Fakenham",
                        date="2026-11-27", operation="test-operation", source="SPORTINGLIFE",
                        confirmed_utc="2026-11-27 10:00:00", events=7, jobs=14,
                        pending=14, revision="payload-v1", voided=140,
                        oldest_pending_seconds=0)

    def tearDown(self):
        self.db.close()
        self.directory.cleanup()

    def pending(self):
        return self.db.execute("SELECT body FROM notices WHERE sent_utc IS NULL ORDER BY id").fetchall()

    def test_only_committed_confirmation_is_observed_and_polls_do_not_repeat(self):
        for _ in range(10):
            alerts.observe(self.db, "Racing", self.row)
        self.assertEqual(len(self.pending()), 1)
        self.assertIn("LOCAL VOID COMPLETE", self.pending()[0][0])
        self.assertNotIn("BROKER ACKNOWLEDGED", self.pending()[0][0])

    def test_delivery_ack_is_separate_and_deduplicated(self):
        alerts.observe(self.db, "Racing", self.row)
        self.row["pending"] = 0
        alerts.observe(self.db, "Racing", self.row)
        alerts.observe(self.db, "Racing", self.row)
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("downstream application receipt is not exposed", self.pending()[1][0])

    def test_failed_send_retries_after_restart_and_keeps_notice_order(self):
        self.row["pending"] = 0
        alerts.observe(self.db, "Racing", self.row)

        def fail(text):
            raise TimeoutError("Do not store exception message or token")

        alerts.deliver(self.db, fail, now=100)
        self.db.close()
        self.db = alerts.open_state(self.path)
        delivered = []
        alerts.deliver(self.db, delivered.append, now=101)
        self.assertEqual(delivered, [])
        self.assertEqual(self.db.execute("SELECT last_error FROM notices ORDER BY id LIMIT 1").fetchone()[0], "TimeoutError")
        alerts.deliver(self.db, delivered.append, now=115)
        alerts.deliver(self.db, delivered.append, now=116)
        self.assertEqual(len(delivered), 2)
        self.assertIn("LOCAL VOID COMPLETE", delivered[0])
        self.assertIn("BROKER ACKNOWLEDGED", delivered[1])
        self.assertEqual(self.pending(), [])

    def test_pending_delivery_warns_once_then_reports_recovery(self):
        self.row["oldest_pending_seconds"] = 121
        for _ in range(10):
            alerts.observe(self.db, "Greyhounds", self.row | {"sport": 4})
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("NEEDS ATTENTION", self.pending()[1][0])
        alerts.observe(self.db, "Greyhounds", self.row | {"sport": 4, "pending": 0})
        self.assertEqual(len(self.pending()), 3)

    def test_late_selections_create_new_revision_notice(self):
        alerts.observe(self.db, "Racing", self.row)
        alerts.observe(self.db, "Racing", self.row | {"revision": "payload-v2"})
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("ADDITIONAL CLOSURE WORK", self.pending()[1][0])

    def test_old_channel_is_never_used_as_fallback(self):
        with self.assertRaises(ValueError):
            alerts.send_telegram({"SPRACING_TELEGRAM_BOT_TOKEN": "test",
                                  "SPRACING_TELEGRAM_CHAT_ID": "old-channel"}, "test")

    def test_zero_jobs_is_not_delivery_success(self):
        alerts.observe(self.db, "Racing", self.row | {"jobs": 0, "pending": 0})
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("NEEDS ATTENTION", self.pending()[1][0])

    def test_health_alert_debounce_and_restart_persistence(self):
        alerts.health_incident(self.db, "Racing/storage", True, "Database unavailable", now=100)
        alerts.health_incident(self.db, "Racing/storage", True, "Database unavailable", now=129)
        self.assertEqual(self.pending(), [])
        self.db.close()
        self.db = alerts.open_state(self.path)
        alerts.health_incident(self.db, "Racing/storage", True, "Database unavailable", now=130)
        alerts.health_incident(self.db, "Racing/storage", True, "Database unavailable", now=150)
        self.assertEqual(len(self.pending()), 1)
        alerts.health_incident(self.db, "Racing/storage", False, "Database available", now=160)
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("RECOVERED", self.pending()[1][0])

    def test_short_health_failure_is_silent(self):
        alerts.health_incident(self.db, "test", True, "Unavailable", now=100)
        alerts.health_incident(self.db, "test", False, "Available", now=110)
        self.assertEqual(self.pending(), [])

    def test_app_start_attempts_are_bounded_and_persisted(self):
        self.assertTrue(alerts.reserve_app_start(self.db, "Racing", now=100))
        self.assertFalse(alerts.reserve_app_start(self.db, "Racing", now=101))
        self.assertTrue(alerts.reserve_app_start(self.db, "Racing", now=160))
        self.assertTrue(alerts.reserve_app_start(self.db, "Racing", now=220))
        self.db.close()
        self.db = alerts.open_state(self.path)
        self.assertFalse(alerts.reserve_app_start(self.db, "Racing", now=300))
        self.assertTrue(alerts.reserve_app_start(self.db, "Racing", now=4000))

    def test_no_app_start_when_storage_is_down_or_maintenance_paused(self):
        from unittest.mock import patch
        app = dict(name="Racing", recoverApplication=True, baseUrl="http://127.0.0.1:5187",
                   launcher="unused", pauseFile=str(Path(self.directory.name) / "pause"))
        with patch.object(alerts.urllib.request, "urlopen", side_effect=OSError), patch.object(alerts.subprocess, "Popen") as start:
            alerts.check_app(self.db, app, False)
            start.assert_not_called()
            Path(app["pauseFile"]).touch()
            alerts.check_app(self.db, app, True)
            start.assert_not_called()

    def test_feed_failure_is_deduplicated_and_recovery_is_reported(self):
        path = Path(self.directory.name) / "feed-health.json"
        report = dict(checkedUtc="1970-01-01T00:01:40Z", phase="monitoring", budgetsReadable=True,
                      components={"betahoy": dict(healthy=False, state="unhealthy", detail="Socket stale")})
        path.write_text(json.dumps(report))
        for now in (100, 129, 130, 140):
            alerts.observe_feed_health(self.db, path, True, now)
        self.assertEqual(len(self.pending()), 1)
        report["components"]["betahoy"] = dict(healthy=True, state="healthy", detail="Fresh socket")
        path.write_text(json.dumps(report))
        alerts.observe_feed_health(self.db, path, True, 150)
        self.assertEqual(len(self.pending()), 2)
        self.assertIn("RECOVERED", self.pending()[-1][0])

    def test_feed_alerts_require_opt_in_and_ignore_planned_startup(self):
        path = Path(self.directory.name) / "feed-health.json"
        report = dict(checkedUtc="1970-01-01T00:01:40Z", phase="starting", budgetsReadable=True,
                      components={"betahoy": dict(healthy=False, state="unhealthy")})
        path.write_text(json.dumps(report))
        for now in (100, 140):
            alerts.observe_feed_health(self.db, path, True, now)
        self.assertEqual(self.pending(), [])
        report["phase"] = "monitoring"
        path.write_text(json.dumps(report))
        for now in (100, 140):
            alerts.observe_feed_health(self.db, path, False, now)
        self.assertEqual(self.pending(), [])

    def test_dead_feed_monitor_is_itself_alerted(self):
        path = Path(self.directory.name) / "missing-feed-health.json"
        alerts.observe_feed_health(self.db, path, True, 100)
        alerts.observe_feed_health(self.db, path, True, 131)
        self.assertEqual(len(self.pending()), 1)
        self.assertIn("supervisor heartbeat", self.pending()[0][0])


if __name__ == "__main__":
    unittest.main()
