"""Offline tests for the live watch's Ollama review: python tests/test_livewatch_ai.py"""
from pathlib import Path
import sys
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "clipper"))
import livewatch

MOMENT = SimpleNamespace(start=1000.0, chat=[livewatch.ChatLine(1010.0, "a", "LMAO")],
                         spike=livewatch.Spike(1010.0, 15.0, 3.0, 70, 20))
GOOD = {"keep": True, "title": "CaseOh Wrecks A TRUCK", "reason": "Big laugh.", "start": 10, "end": 80,
        "description": "CaseOh crashes.", "tags": ["caseoh"]}


def pick(*replies):
    with patch.object(livewatch, "live_ollama", side_effect=list(replies)) as call:
        result = livewatch.ai_pick("m", MOMENT, [], 0, 90, minimum=60)
    return result, call.call_count


class AiPick(unittest.TestCase):
    def test_good_reply_is_used(self):
        (keep, title, _, left, right, _), calls = pick(GOOD)
        self.assertEqual((keep, title, left, right, calls), (True, "CaseOh Wrecks A TRUCK", 10, 80, 1))

    def test_trim_past_window_is_pulled_inside(self):
        (keep, title, _, left, right, _), _ = pick({**GOOD, "start": -5, "end": 140})
        self.assertEqual((keep, title, left, right), (True, "CaseOh Wrecks A TRUCK", 0, 90))

    def test_text_numbers_are_accepted(self):
        (_, _, _, left, right, _), _ = pick({**GOOD, "start": "12.5", "end": "85"})
        self.assertEqual((left, right), (12.5, 85))

    def test_unusable_trim_falls_back_to_whole_window(self):
        (keep, title, _, left, right, _), _ = pick({**GOOD, "start": None, "end": "end"})
        self.assertEqual((keep, title, left, right), (True, "CaseOh Wrecks A TRUCK", 0, 90))

    def test_reversed_trim_falls_back_to_whole_window(self):
        (_, _, _, left, right, _), _ = pick({**GOOD, "start": 80, "end": 20})
        self.assertEqual((left, right), (0, 90))

    def test_blank_title_asks_again(self):
        (keep, title, *_), calls = pick({**GOOD, "title": " "}, GOOD)
        self.assertEqual((keep, title, calls), (True, "CaseOh Wrecks A TRUCK", 2))

    def test_second_blank_title_raises_with_raw_reply(self):
        with self.assertRaises(ValueError) as error:
            pick({**GOOD, "title": ""}, {**GOOD, "title": ""})
        self.assertIn("Ollama reply:", str(error.exception))
        self.assertIn('"title": ""', str(error.exception))

    def test_missing_keep_raises_with_raw_reply(self):
        with self.assertRaises(ValueError) as error:
            pick({"title": "x"})
        self.assertIn("Ollama reply:", str(error.exception))

    def test_reject_is_not_retried(self):
        (keep, _, reason, *_), calls = pick({"keep": False, "title": "", "reason": "Spam."})
        self.assertEqual((keep, reason, calls), (False, "Spam.", 1))


if __name__ == "__main__":
    unittest.main()
