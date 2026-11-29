"""Offline tests for auto-post: python tests/test_metapost.py"""
import contextlib
from datetime import datetime, timezone
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "clipper"))
import metapost

CFG = {"daily_cap": 4, "gap_hours": 3, "token": "fixture", "page_id": "1", "ig_user_id": "2"}


class Scan(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base = Path(temp.name)
        self.folder = self.base / "to-reels"
        self.folder.mkdir()
        self.sent = []
        settle = patch.object(metapost, "SETTLE_SECONDS", 0, create=True)
        settle.start()
        self.addCleanup(settle.stop)
        guard = patch.object(metapost.requests, "request", side_effect=AssertionError("network used"))
        guard.start()
        self.addCleanup(guard.stop)

    def clip(self, name):
        video = self.folder / f"{name}.mp4"
        video.parent.mkdir(parents=True, exist_ok=True)
        video.write_text(name)
        video.with_suffix(".txt").write_text("caption")
        return video

    def record(self, video, state):
        rows = [dict(file=video.name, platform=p, sha256=metapost.digest(video), state=state, remote_id="3",
                     time=datetime.now(timezone.utc).isoformat()) for p in metapost.PLATFORMS]
        (self.folder / "posted.json").write_text(json.dumps(rows))

    def scan(self, failure=None):
        def publish(cfg, video, text, row, save):
            if failure:
                raise failure
            self.sent.append(video.stem)
        with patch.object(metapost, "publish", publish), contextlib.redirect_stdout(io.StringIO()):
            return metapost.scan(self.folder, CFG, False)

    def test_best_score_first_for_ranked_and_freshly_staged_names(self):
        self.clip("10 - 3.03 - kai - Old")
        self.clip("emiru - 4.40 - Fresh (2)")
        self.clip("01 - 4.24 - kai - Ranked")
        self.assertTrue(self.scan())
        self.assertEqual(set(self.sent), {"emiru - 4.40 - Fresh (2)"})

    def test_equal_scores_follow_rank(self):
        self.clip("08 - 3.14 - kai - Later")
        self.clip("07 - 3.14 - kai - Earlier")
        self.scan()
        self.assertEqual(set(self.sent), {"07 - 3.14 - kai - Earlier"})

    def test_unscored_clip_goes_last(self):
        self.clip("A clip without a score")
        self.clip("kai - 2.50 - Scored")
        self.scan()
        self.assertEqual(set(self.sent), {"kai - 2.50 - Scored"})

    def test_started_upload_finishes_before_a_better_new_clip(self):
        started = self.clip("kai - 3.00 - Started")
        self.record(started, "uploaded")
        self.clip("kai - 4.00 - Better")
        self.scan()
        self.assertEqual(set(self.sent), {started.stem})

    def test_held_rows_do_not_fail_every_pass(self):
        for state in ("rejected", "review"):
            with self.subTest(state):
                self.record(self.clip("kai - 3.00 - Held"), state)
                self.assertTrue(self.scan())
                self.assertEqual(self.sent, [])

    def test_new_rejection_fails_only_the_pass_that_found_it(self):
        self.clip("kai - 3.00 - Rejected")
        self.assertFalse(self.scan(metapost.MetaError("copyright", "rejected")))
        self.assertTrue(self.scan())
        self.assertEqual(self.sent, [])

    def test_hold_folder_is_never_posted(self):
        self.clip("_hold/kai - 5.00 - Blocked")
        self.assertTrue(self.scan())
        self.assertEqual(self.sent, [])

    def staged(self, name):
        staged = self.base / "to-upload"
        staged.mkdir(exist_ok=True)
        (staged / f"{name}.mp4").write_text(name)
        (staged / f"{name}.txt").write_text("staged caption")
        return staged

    def test_staged_clip_waits_for_approval(self):
        self.staged("kai - 5.00 - Not approved")
        self.assertTrue(self.scan())
        self.assertEqual(self.sent, [])

    def test_approving_only_the_video_borrows_the_staged_caption(self):
        name = "kai - 4.00 - Approved"
        staged = self.staged(name)
        (self.folder / f"{name}.mp4").write_text(name)
        self.assertTrue(self.scan())
        self.assertEqual(set(self.sent), {name})
        self.assertEqual((self.folder / f"{name}.txt").read_text(), "staged caption")
        self.assertTrue((staged / f"{name}.txt").exists())

    def test_dry_run_borrows_without_writing(self):
        name = "kai - 4.00 - Preview"
        self.staged(name)
        (self.folder / f"{name}.mp4").write_text(name)
        shown = io.StringIO()
        with contextlib.redirect_stdout(shown):
            self.assertTrue(metapost.scan(self.folder, CFG, True))
        self.assertIn("staged caption", shown.getvalue())
        self.assertEqual([p.suffix for p in self.folder.iterdir()], [".mp4"])

    def test_missing_caption_is_reported_without_blocking_others(self):
        (self.folder / "kai - 5.00 - No caption.mp4").write_text("no caption")
        self.clip("kai - 3.00 - Has caption")
        self.assertFalse(self.scan())
        self.assertEqual(set(self.sent), {"kai - 3.00 - Has caption"})

    def test_clip_still_being_copied_waits(self):
        self.clip("kai - 4.00 - Copying")
        with patch.object(metapost, "SETTLE_SECONDS", 30, create=True):
            self.assertTrue(self.scan())
        self.assertEqual(self.sent, [])

    def test_default_folder_is_the_approved_one(self):
        with patch.object(sys, "argv", ["metapost.py", "--dry-run"]), patch.object(metapost, "scan", return_value=True) as scan:
            metapost.main()
        self.assertEqual(scan.call_args.args[0].name, "to-reels")


if __name__ == "__main__":
    unittest.main()
