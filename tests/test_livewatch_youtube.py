"""Offline coverage for the YouTube Live source and public chat response."""
import json
from pathlib import Path
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools" / "clipper"))
import livewatch


HANDLE = "https://www.youtube.com/@ohnepixel"
VIDEO = "https://www.youtube.com/watch?v=AbC_123-xYz"
CHANNEL = "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv/live"
FIXTURE = Path(__file__).with_name("fixtures") / "youtube-live-chat.json"
AT = 1_700_000_000.0


class YouTubeLive(unittest.TestCase):
    def test_channel_formats(self):
        for value, expected in (
            (HANDLE, HANDLE),
            ("https://youtube.com/@OhnePixel/live", HANDLE),
            (CHANNEL, CHANNEL),
            ("https://youtube.com/watch?list=unused&v=AbC_123-xYz&si=ignored", VIDEO),
            ("https://youtu.be/AbC_123-xYz?si=ignored", VIDEO),
            ("https://www.youtube.com/@%E7%8C%AB/live", "https://www.youtube.com/@%E7%8C%AB"),
            ("https://www.twitch.tv/Fanum/", "fanum"),
        ):
            with self.subTest(value=value):
                self.assertEqual(livewatch.channel_names(value), [expected])
        self.assertEqual(livewatch.channel_names(f"fanum, {HANDLE}/live FANUM {HANDLE} {VIDEO}"),
                         ["fanum", HANDLE, VIDEO])

    def test_junk_links(self):
        for value in (
            "https://youtube.com.evil/@ohnepixel", "https://youtube.com@evil.test/@ohnepixel",
            "https://www.youtube.com/watch?list=abc", "https://youtube.com/watch?v=bad",
            "https://youtube.com/watch?v=AbC_123-xYz&v=AbC_123-xYa",
            "https://youtu.be/AbC_123-xYz/extra", "https://youtube.com/@foo%2fbar",
            "https://youtube.com/channel/UCshort/live", "https://youtube.com/@ohnepixel/videos",
            "onee twoo three fourr",
        ):
            with self.subTest(value=value), self.assertRaises(livewatch.ClipperError):
                livewatch.channel_names(value)

    def test_streamlink_source_and_flags(self):
        twitch = livewatch.streamlink_command(livewatch.live_source("fanum"))
        youtube = livewatch.streamlink_command(livewatch.live_source(HANDLE))
        self.assertIn("--twitch-low-latency", twitch)
        self.assertEqual(twitch[-2:], ["https://www.twitch.tv/fanum", "best"])
        self.assertNotIn("--twitch-low-latency", youtube)
        self.assertEqual(youtube[-2:], [HANDLE + "/live", "best"])
        self.assertEqual(livewatch.streamlink_command(livewatch.live_source(VIDEO))[-2:], [VIDEO, "best"])

    def test_chat_fixture_maps_hype_and_deduplicates_on_reconnect(self):
        payload = json.loads(FIXTURE.read_text(encoding="utf-8"))
        data = payload["continuationContents"]["liveChatContinuation"]
        self.assertEqual(livewatch.youtube_continuation(data), ("next-token", 1.5))
        with tempfile.TemporaryDirectory() as folder:
            chat = livewatch.YouTubeChat(livewatch.live_source(VIDEO), Path(folder), threading.Event())
            try:
                chat.record_actions(data, AT - 1, AT)
                chat.record_actions(data, AT - 1, AT + 1)
                lines = chat.between(AT - 1, AT + 1)
            finally:
                chat.log.close()
            self.assertEqual(len(chat.log.path.read_text(encoding="utf-8").splitlines()), 4)
        self.assertEqual(lines[0], livewatch.ChatLine(AT, "Viewer One", "LMAO 😂 :pog: :celebrate:",
                                                     ("LMAO", "😂", ":POG:", ":CELEBRATE:")))
        self.assertEqual(lines[1], livewatch.ChatLine(AT, "Supporter", "Super Chat ($5.00): Great stream!",
                                                     ("SUPER CHAT",)))
        self.assertEqual(lines[2], livewatch.ChatLine(AT, "Sticker Fan", "Super Sticker ($2.00): Dancing fox",
                                                     ("SUPER STICKER",)))
        self.assertEqual(lines[3], livewatch.ChatLine(AT, "Another viewer", "🔥", ("🔥",)))

    def test_youtube_watch_page_checks_live_state(self):
        def page(details, url=VIDEO):
            player = {"videoDetails": details, "playabilityStatus": {"status": "OK"}}
            return SimpleNamespace(status_code=200, url=url, raise_for_status=lambda: None,
                                   text=f"<script>var ytInitialPlayerResponse = {json.dumps(player)};</script>")

        source = livewatch.live_source(VIDEO)
        self.assertIsNone(livewatch.youtube_watch_page(page({"isLiveContent": True}), source))
        response = page({"isLive": True})
        self.assertEqual(livewatch.youtube_watch_page(response, source), response.text)
        offline_channel = SimpleNamespace(status_code=200, url=HANDLE, raise_for_status=lambda: None, text="")
        self.assertIsNone(livewatch.youtube_watch_page(offline_channel, livewatch.live_source(HANDLE)))

    def test_public_chat_poll_and_html_fallback(self):
        welcome = {"continuations": [{"reloadContinuationData": {"continuation": "first-token"}}]}
        watch_data = {"contents": {"twoColumnWatchNextResults": {"conversationBar": {"liveChatRenderer": welcome}}}}
        chat_data = {"continuationContents": {"liveChatContinuation": {
            "continuations": [{"timedContinuationData": {"continuation": "poll-token", "timeoutMs": 500}}]
        }}}
        config = {"INNERTUBE_CONTEXT": {"client": {"clientVersion": "test-version"}}}
        chat_url = "https://www.youtube.com/live_chat"
        watch = Mock(status_code=200, url=VIDEO, text=(
            '<script>var ytInitialPlayerResponse = {"videoDetails":{"isLive":true}};</script>'
            f'<script>window["ytInitialData"] = {json.dumps(watch_data)};</script>'
        ))
        initial = Mock(status_code=200, url=chat_url, text=(
            f'<script>ytcfg.set({json.dumps(config)});</script>'
            f'<script>var ytInitialData = {json.dumps(chat_data)};</script>'
        ))
        fallback = Mock(status_code=200, url=chat_url, text=(
            f'<script>var ytInitialData = {FIXTURE.read_text(encoding="utf-8")};</script>'
        ))
        with tempfile.TemporaryDirectory() as folder, patch("requests.Session") as api:
            session = api.return_value.__enter__.return_value
            session.get.side_effect = [watch, initial, fallback]
            session.post.return_value.status_code = 403
            stop = threading.Event()
            chat = livewatch.YouTubeChat(livewatch.live_source(VIDEO), Path(folder), stop)
            try:
                with patch.object(stop, "wait", side_effect=[False, True]), patch.object(livewatch.time, "time", return_value=AT):
                    chat.listen()
            finally:
                chat.log.close()
            self.assertEqual(len(chat.between(AT - 1, AT)), 4)
            self.assertEqual(session.get.call_args.args, (chat_url,))
            self.assertEqual(session.get.call_args.kwargs["params"]["continuation"], "poll-token")
            self.assertEqual(session.post.call_args.args, ("https://www.youtube.com/youtubei/v1/live_chat/get_live_chat",))
            self.assertEqual(session.post.call_args.kwargs["json"], {"context": config["INNERTUBE_CONTEXT"],
                                                                     "continuation": "poll-token"})

    def test_chat_reconnects_after_a_disconnect(self):
        with tempfile.TemporaryDirectory() as folder:
            stop = threading.Event()
            chat = livewatch.YouTubeChat(livewatch.live_source(VIDEO), Path(folder), stop)
            with patch.object(chat, "listen", side_effect=[ConnectionError("test disconnect"), None]) as listen:
                with patch.object(stop, "wait", side_effect=lambda delay: stop.set() if delay == 2 else None) as wait:
                    chat.run()
            self.assertEqual(listen.call_count, 2)
            self.assertEqual([call.args for call in wait.call_args_list], [(1,), (2,)])

    def test_clip_credit_and_hashtags(self):
        for value, name, platform, url in (
            ("fanum", "fanum", "twitch", "https://twitch.tv/fanum"),
            (HANDLE, "ohnepixel", "youtube", HANDLE),
            (VIDEO, "AbC_123-xYz", "youtube", VIDEO),
        ):
            with self.subTest(value=value), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                (root / "clips").mkdir()
                maker = livewatch.ClipMaker(SimpleNamespace(channel=name, source=livewatch.live_source(value)),
                                            root, None, AT)
                clip = {"title": "A highlight", "start": 0, "end": 10, "score": 3.5, "reason": "A chat spike."}
                if platform == "youtube":
                    clip["hashtags"] = ["#twitch", "#one", "#two", "#three", "#four", "#five", "#six", "#seven"]
                maker.publish(clip)
                path = livewatch.clip_path(root, 1, clip["title"]).with_suffix(".txt")
                self.assertIn(f"🎥 Credit: {name} — {url}", path.read_text(encoding="utf-8"))
                other = "youtube" if platform == "twitch" else "twitch"
                self.assertIn("#" + platform, clip["hashtags"])
                self.assertNotIn("#" + other, clip["hashtags"])
                self.assertIn("#clips", clip["hashtags"])

    def test_ai_prompt_names_platform(self):
        moment = SimpleNamespace(start=0, chat=[], spike=livewatch.Spike(10, 15, 3, 70, 20))
        for value, expected in (("fanum", "Twitch stream"), (HANDLE, "YouTube livestream")):
            with self.subTest(value=value), patch.object(livewatch, "live_ollama", return_value={"keep": False}) as call:
                livewatch.ai_pick("m", moment, [], 0, 40, source=livewatch.live_source(value))
                self.assertIn(expected, call.call_args.args[1])


if __name__ == "__main__":
    unittest.main()
