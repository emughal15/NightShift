# Clipper

Clipper downloads a YouTube video or Twitch VOD and finds highlights using chat replay when available, audio peaks, and an optional pass over the transcript with local Ollama. Each clip is a center-cropped 1080×1920 MP4 with timed captions and normalized audio.

Chat scoring downweights copypasta floods and empty noise, keeps a hype boost for real reactions, and collapses near-duplicate windows so one spike does not fill the shortlist three times. With split/both and a blank facecam box, auto-detect prefers a steady corner webcam over mid-frame faces and writes `facecam-preview.jpg` (also shown on the review page and in Re-cut when present) so you can check the crop before trusting it.

## Windows setup

1. Install Python 3.10 or later. Python 3.12 is a good choice for a fresh environment. From the NightShift project folder, run:

   ```powershell
   python -m venv .\tools\clipper\.venv
   .\tools\clipper\.venv\Scripts\python.exe -m pip install -r .\tools\clipper\requirements.txt
   ```

   With **Settings → Clipper → Python path** left at `python`, NightShift uses this `.venv` automatically. To use a different Python, enter its `python.exe` there, and install the packages with that same interpreter.
2. Get a [full FFmpeg build](https://ffmpeg.org/download.html) with `libass`, `libx264`, and `ffprobe`. Put `ffmpeg.exe` and `ffprobe.exe` on `PATH`, or set **Settings → FFmpeg path** to `ffmpeg.exe`. The command line also accepts `--ffmpeg`.
3. For YouTube, install a [JavaScript runtime supported by yt-dlp](https://github.com/yt-dlp/yt-dlp/wiki/EJS). Clipper enables Node when it finds it on `PATH`. yt-dlp can also use Deno.
4. For NVIDIA transcription, install up-to-date NVIDIA drivers and the [CUDA libraries supported by faster-whisper](https://github.com/SYSTRAN/faster-whisper#gpu) and put their DLL folders on `PATH`. Current CTranslate2 builds use CUDA 12 cuBLAS and cuDNN 9. Whisper downloads its model on first use. Clipper tries `large-v3` on CUDA, then `medium` on CUDA, then `medium` on CPU (using all but one core).
   **AMD and Intel GPUs:** Whisper runs on the CPU (faster-whisper's GPU mode is NVIDIA-only). A multi-hour VOD still finishes overnight. Video encoding uses the GPU on every brand: Clipper tries NVIDIA NVENC, then AMD AMF, then the CPU (libx264).
5. For optional AI titles and sentence trims, install [Ollama](https://ollama.com/download), pull any chat model (for example `ollama pull gemma3`), and leave Ollama running locally. Set **Ollama model** to pick one; if that model isn't installed, Clipper uses the best general model you do have. Clipper sends the candidate transcripts to `localhost:11434` and uses signal scores when Ollama is unavailable or AI is disabled.

## Run

In NightShift, use **From template → Clipper**. Enter a video link, clip count and length range, and choose whether to use AI. Start the queue and open **Open clip review** from the finished job's right-click menu.

```powershell
.\.venv\Scripts\python.exe .\tools\clipper\clipper.py --url "https://www.youtube.com/watch?v=VIDEO_ID" --out ".\private\clipper-output" --clips 8 --min 20 --max 60 --ollama-model llama3.1
```

Use `--no-ai` to skip Ollama. Use a new output folder when you change the link, clip count, clip lengths, or AI settings. With the same arguments and output folder, restarting reuses the downloaded source, available chat replay, transcript, clip plan, completed renders and review page. A source that cannot fit the requested number of non-overlapping clips produces as many as fit. Chat replay availability depends on the VOD and what yt-dlp can retrieve.

Open `review.html` in a browser and keep it beside the `clips` subfolder so its video players can find the MP4s. `result.txt` records the finished clip count for NightShift.

Only clip content you have permission to use, such as your own videos or VODs covered by a streamer's official clipping program.

## Offline self-test

This uses FFmpeg and Python to generate a test pattern, sine audio, and a fake transcript, then verifies two playable vertical clips and the review page.

```powershell
python .\tools\clipper\clipper.py --self-test
```

Add `--ffmpeg "C:\path\to\ffmpeg.exe"` if needed and `--out ".\private\clipper-test"` to keep the test files.

## Live watch

Choose **From template → Live watch** to watch one to three public Twitch or YouTube livestreams. In **Channel**, separate entries with commas or spaces. You can mix platforms, for example `fanum, https://www.youtube.com/@ohnepixel/live`.

- Twitch channel name or link, such as `fanum` or `https://www.twitch.tv/fanum`.
- YouTube handle, such as `https://www.youtube.com/@ohnepixel` or `https://www.youtube.com/@ohnepixel/live`.
- YouTube channel ID link in the form `https://www.youtube.com/channel/UC…/live`.
- YouTube video link in the form `https://www.youtube.com/watch?v=VIDEO_ID` or `https://youtu.be/VIDEO_ID`. Use the link for the livestream you want to watch.

For split or both layouts, enter facecam boxes separated by semicolons in the same order as the channels. YouTube Live reads public chat without a login or API key. The public chat endpoint can change, and chat must be available to signed-out viewers for spike detection.

## Auto-post approved clips to Reels

NightShift uses Graph API v27.0 with Facebook Login for Business. Its Settings → Clipper → Auto-post to Reels switch defaults to off. In Development mode, Meta limits visibility of app-generated test posts to people with app roles.

### Connect your accounts

1. In the Instagram mobile app, open Profile → ☰ → Account type and tools → Switch to professional account. Select a category and choose Business or Creator. In Edit profile → Page → Connect existing Page, sign in with the Facebook profile that manages your Page, select the Page and tap Done. On Facebook, switch into that Page and check Settings → Linked accounts → Instagram.
2. At [Meta for Developers](https://developers.facebook.com/apps/), select My Apps → Create App. Enter the name and contact email. In Use cases choose **Manage messaging & content on Instagram** and **Manage everything on your Page**. Select your business portfolio if prompted, finish creation and open the dashboard. You can also add the second use case under Use cases → Add use cases.
3. Open Use cases → Instagram use case → Customize → API setup with Facebook Login. Enable **Facebook Login for Business**. In each use case's permissions panel, add the scopes below. Under Facebook Login for Business → Configurations → Create configuration, use a User access token, select your Page/Instagram assets where offered, and include the scopes. Dashboard labels vary by app cohort. Keep the app in Development and confirm your Facebook profile under App roles. The Page access granted to that profile must allow creating content.
4. Use these five scopes for an account with direct Page access: `instagram_basic`, `instagram_content_publish`, `pages_show_list`, `pages_read_engagement`, `pages_manage_posts`. The Page Reels guide does not require `publish_video`. For Pages linked to a business account, Meta also requires `business_management` and a business role for discovery through `/me/accounts`. If your Page role comes via Business Manager, consult the Instagram publishing guide's additional ads permissions for that role.
5. Open [Graph API Explorer](https://developers.facebook.com/tools/explorer/). Choose **your app** and **v27.0**. Under User or Page choose **Get User Access Token**, add the same scopes, generate the token and grant access to the intended assets. In [Access Token Debugger](https://developers.facebook.com/tools/debug/accesstoken/), paste that user token → Debug → Extend Access Token. Authenticate if prompted. Copy the extended **user** token. The API equivalent is GET /v27.0/oauth/access_token with grant_type=fb_exchange_token, client_id, client_secret and fb_exchange_token. The app secret is only used for that exchange.
6. Paste the extended user token into Explorer's Access Token box. Submit GET `me/accounts?fields=id,name,tasks,access_token,instagram_business_account{id,username}`. In the row for your Page, copy `id` to `page_id`, the nested Instagram `id` to `ig_user_id`, and that row's `access_token` to `token`. If the Instagram field is missing, check the Page link and the assets selected during login. If the Page is missing, check business permissions and pagination.
7. Debug the **Page** token and confirm the app, Page, scopes, expiry and data access. The extended user token generally lasts about 60 days. The Page token derived from it normally has no fixed expiry. If the debugger shows an upcoming expiry/data-access deadline, repeat steps 5–6 before that date. Repeat them after revocation, loss of Page access or error 190. Replace the token in the JSON. NightShift reloads it each scan.

### Configure and run

Create `metapost.json` beside NightShift's `nightshift.json` (normally `D:\NightShift\bin\Release\metapost.json`). The filename is gitignored. Keep the actual token local.

```json
{
  "page_id": "YOUR_FACEBOOK_PAGE_ID",
  "ig_user_id": "YOUR_INSTAGRAM_PROFESSIONAL_ID",
  "token": "YOUR_LONG_LIVED_PAGE_TOKEN",
  "daily_cap": 4,
  "gap_hours": 3
}
```

From the repository root, preview the next eligible pair without making network calls or writing state:

```powershell
.\tools\clipper\.venv\Scripts\python.exe .\tools\clipper\metapost.py --dry-run --once
```

For one real posting pass, run the same command with only `--once`. Without either flag the script scans every 15 minutes. To use the desktop scheduler instead, build NightShift, open Settings → Clipper → Auto-post to Reels and save. It checks every 15 minutes beside the queue, so renders and live watches do not delay it. It waits while a game is open and ignores Pause and run hours: switch it off to stop posting. It is never a queue job, so it does not close GPU programs or send job and queue alerts. Output goes to `logseels-autopost.log`. An alert is sent for the first failure after a good pass. Each scan attempts up to one eligible clip per platform, highest score first (read from the filename), after finishing any upload already started. The cap uses the PC's local calendar day and the gap uses elapsed time. For a different installation, pass `--stage-dir` and optionally `--config`.

### Approve a clip

Nothing in `to-upload` posts. To approve a clip, copy its .mp4 from `to-upload` into `to-reels`, the folder beside it. The caption comes from the .txt with the same name: copy that too if you want to edit it, otherwise NightShift takes the one in `to-upload`. A clip waits 30 seconds after it lands in case it is still copying. To withdraw it, remove it from `to-reels` before the next check.

NightShift cannot detect copyrighted music. Clips that got a Content ID block on YouTube are kept in `to-upload\_hold`, so don't approve those.

### Posting history and recovery

The worker locks `to-reels` during a real scan. Keep `to-reels\posted.json` with the archive when backing up. Rows are keyed by video SHA-256 and platform, so a rename or re-stage does not republish the same video. Each confirmed row includes the filename, platform, media ID and UTC time. A confirmed Instagram post is skipped if Facebook still needs to finish. Both files move to `_posted` after both destinations confirm.

A `rejected` row includes Meta's error. Inspect the reason and the file, including any copyright or processing rejection. A `publishing` row records the remote container/video ID before the final request. Facebook confirmation may arrive on a later pass. An ambiguous Instagram result moves to `review`. A timeout alone cannot tell you if the post went live.

For manual reconciliation, disable the scheduler, stop any standalone worker and back up the log. Verify the Reel on the corresponding account. For a confirmed publication, set **only that row** to `"state": "posted"`, enter its real Graph `media_id` and ISO 8601 publication `time` with a timezone. If you establish that it never published and have corrected the cause, set the row to `"state": "new"` to allow a fresh upload. Leave uncertain rows on hold. Resume the scheduler after saving. The Instagram container ID is distinct from the published media ID.

Official references: [Instagram content publishing](https://developers.facebook.com/docs/instagram-platform/content-publishing/), [Page Reels publishing](https://developers.facebook.com/docs/video-api/guides/reels-publishing/), [long-lived tokens](https://developers.facebook.com/docs/facebook-login/guides/access-tokens/get-long-lived/), [app modes](https://developers.facebook.com/docs/development/build-and-test/app-modes/).
