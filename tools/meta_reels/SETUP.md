# Facebook and Instagram Reels from Windows

`post_meta.py` uses Meta Graph API v27.0. Facebook gets a native scheduled Reel. For Instagram, Windows sends the publish request at the requested Eastern time. The video uploads directly from your PC to Meta by default. [Graph API version](https://developers.facebook.com/docs/graph-api/changelog/) · [Facebook Reels publishing](https://developers.facebook.com/documentation/video-api/guides/reels-publishing) · [Instagram content publishing](https://developers.facebook.com/documentation/instagram-platform/content-publishing)

## 1. Create and configure the app

1. Sign in to [Meta for Developers](https://developers.facebook.com/apps/) with the Facebook account that controls the Page. Select **Create App** and enter a name and contact email. Add **Manage everything on your Page** and **Manage messaging & content on Instagram**. If Instagram is available as a compatible use case after creation, add it under **Use cases**. Select your business portfolio, finish creating the app, and open its dashboard. The portfolio is required for Instagram's new Unified Login setup. [Create a Meta app](https://developers.facebook.com/documentation/development/create-an-app) · [Unified Login setup](https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login/get-started)
2. Go to **Use cases → Manage everything on your Page → Customize → Permissions and features**. Enable `pages_show_list`, `pages_read_engagement` and `pages_manage_posts` where they are available. The Page role must allow content creation. The Page use case also adds `business_management` and `public_profile` by default. The recorded Reels endpoint uses `pages_manage_posts` for publishing. For the separate custom cover endpoint, also enable `pages_read_user_content` and `pages_manage_engagement`. [Page Reels permissions](https://developers.facebook.com/documentation/video-api/guides/reels-publishing) · [Video Thumbnails permissions](https://developers.facebook.com/docs/graph-api/reference/video/thumbnails#Creating)
3. Go to **Use cases → Manage messaging & content on Instagram → Customize**. If you see **API setup with Unified login**, use that option and follow the Unified Login steps below. If your app offers **API setup with Facebook login**, open its content publishing setup and enable `instagram_basic` and `instagram_content_publish`, along with `pages_read_engagement`. If your Page access was assigned via Business Manager, check the additional `ads_read`/`ads_management` requirements in the Instagram publishing documentation. [Instagram publishing permissions](https://developers.facebook.com/documentation/instagram-platform/content-publishing) · [Unified Login permissions](https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login/permissions)

**Development mode works for testing, including with your own Page and Instagram account.** Use your app-admin Facebook login and accept the Instagram Tester invitation when the dashboard asks for it. Standard Access covers the Instagram account you own or manage. For public posting, Meta says test posts made in Development mode are visible to app-role users, and documents Live mode and App Review for production access. Check **Publish** in your dashboard for your app's requirements before relying on public distribution. App admin access qualifies you to test the integration. Verify your first public Reel from an account with no role in your app. [App modes](https://developers.facebook.com/documentation/development/build-and-test/app-modes) · [Instagram access levels](https://developers.facebook.com/documentation/instagram-platform/overview)

## 2. Get the Page token and account IDs

1. Open [Graph API Explorer](https://developers.facebook.com/tools/explorer/). Select your app and **v27.0**. Under the user/page selector choose **Get User Access Token**. Add the three Page permissions from step 2 and the two cover permissions if you want custom Facebook covers. For the Page-linked **Facebook login** Instagram path, also add `instagram_basic` and `instagram_content_publish`. Click **Generate Access Token**, grant your app access to the selected Page and linked Instagram account, then copy the short-lived **user** token. [Graph API Explorer](https://developers.facebook.com/docs/graph-api/guides/explorer/)
2. In the App Dashboard open **App settings → Basic**. Take the **App ID** and click **Show** by **App secret**. In PowerShell, run the following. The two sensitive prompts are masked and the commands show Page names, IDs and tasks. Use the App ID and secret for the same app you selected in Explorer. [Long-lived access tokens](https://developers.facebook.com/documentation/facebook-login/guides/access-tokens/get-long-lived) · [Page and Instagram account lookup](https://www.postman.com/meta/instagram/collection/5fvo0as/instagram-api-with-facebook-login)

```powershell
function Read-MetaSecret([string]$Prompt) {
    [System.Net.NetworkCredential]::new('', (Read-Host $Prompt -AsSecureString)).Password
}

$metaGraph = 'https://graph.facebook.com/v27.0'
$metaAppId = Read-Host 'App ID'
$metaAppSecret = Read-MetaSecret 'App secret'
$metaShortToken = Read-MetaSecret 'Short-lived Facebook user token'
$metaExchange = @{
    grant_type = 'fb_exchange_token'
    client_id = $metaAppId
    client_secret = $metaAppSecret
    fb_exchange_token = $metaShortToken
}
$metaLong = Invoke-RestMethod -ErrorAction Stop -Method Get -Uri "$metaGraph/oauth/access_token" -Body $metaExchange
Remove-Variable metaAppSecret, metaShortToken, metaExchange

$metaUserAuth = @{ Authorization = "Bearer $($metaLong.access_token)" }
$metaFields = 'id,name,access_token,tasks,instagram_business_account{id,username}'
$metaPages = Invoke-RestMethod -ErrorAction Stop -Headers $metaUserAuth -Uri "$metaGraph/me/accounts?fields=$([uri]::EscapeDataString($metaFields))&limit=100"
$metaPages.data | Select-Object id, name, tasks, instagram_business_account
$metaSelected = @($metaPages.data | Where-Object id -eq (Read-Host 'Enter your Page ID'))
if ($metaSelected.Count -ne 1 -or -not $metaSelected[0].access_token) {
    throw 'Page/token missing. Check the Page grant and the Explorer permissions.'
}
$metaPage = $metaSelected[0]
```

If the account lookup rejects `instagram_business_account` and you're using Unified Login, change `$metaFields` to `'id,name,access_token,tasks'` and repeat the lookup. If the Page is missing, check your Page access and the assets you selected when granting the token. If you manage more than 100 Pages, use Meta's paging cursor. A Page token obtained from a long-lived user token can have no fixed expiry. It can still be revoked or lose access. The long-lived Facebook user token generally lasts about 60 days. You can inspect either token using [Meta's Access Token Debugger](https://developers.facebook.com/tools/debug/accesstoken/). [Meta token lifecycle](https://developers.facebook.com/documentation/facebook-login/guides/access-tokens/get-long-lived)

### When your Instagram setup uses Unified Login

1. Under **API setup with Unified login**, click **Create new configuration**. In **Edit permissions**, make sure `instagram_basic` and `instagram_content_publish` are included. Select **Use this configuration**. Under **Generate access tokens**, click **Add account** and invite your professional account as an **Instagram Tester**. On Instagram's website, go to **Settings → Website permissions → Apps and websites → Tester Invites** and accept. Back in the dashboard, select **Generate token**, complete login and copy the token. Select your own business and Instagram assets if Meta prompts for them. The dashboard shows the token type and expiry. [Meta's Unified Login steps](https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login/get-started)
2. In the same PowerShell session, run these lines. The ID is the numeric ID associated with your Instagram username. If the assigned accounts list is empty, check the asset grant and assign the Instagram account to the configuration. If the dashboard requires `business_management` for the asset connection, edit the same configuration under **Facebook Login for Business → Configurations**, then generate a fresh token and try the lookup again. [Unified Login account IDs](https://developers.facebook.com/documentation/instagram-platform/instagram-api-with-unified-login/get-started#instagram-account-ids)

```powershell
$metaIgToken = Read-MetaSecret 'Unified Login Instagram access token'
$metaIgAuth = @{ Authorization = "Bearer $metaIgToken" }
$metaIgAccounts = Invoke-RestMethod -ErrorAction Stop -Headers $metaIgAuth -Uri "$metaGraph/me/assigned_instagram_accounts?fields=id,username"
$metaIgAccounts.data | Select-Object id, username
$metaIgId = Read-Host 'Enter your Instagram account ID'
if ($metaIgId -notin $metaIgAccounts.data.id) { throw 'Instagram ID is absent from the assigned account list.' }
```

### When your Instagram setup uses Facebook Login

Use the numeric `instagram_business_account.id` from your selected Page. The current publishing guide lists a Page token for this flow, while the endpoint reference also documents a Facebook user token. Start with the Page token. If the authenticated dry run rejects its Instagram calls even though the scopes and linkage are correct, test with `$metaLong.access_token` as `$metaIgToken` and use the token that passes the checks. Store separate token values when the two platforms require them. [Publishing guide](https://developers.facebook.com/documentation/instagram-platform/content-publishing) · [IG media reference](https://developers.facebook.com/documentation/instagram-platform/instagram-graph-api/reference/ig-user/media)

```powershell
$metaIgId = [string]$metaPage.instagram_business_account.id
if (-not $metaIgId) { throw 'The linked professional Instagram account is missing from the Page lookup.' }
$metaIgToken = $metaPage.access_token
```

### Save `.env` locally

From the same PowerShell session, once all four values are ready, run the following. If `.env` already exists, update its values in a local text editor so any existing options are preserved. Keep the file under your Windows profile and out of Git and shared folders. Run the queue or Scheduled Task as this Windows user so it finds the same `.env` and state. The script never needs your app secret. Close the setup shell when you're done.

```powershell
$metaHome = Join-Path $env:LOCALAPPDATA 'MetaReels'
New-Item -ItemType Directory -Force -Path $metaHome | Out-Null
$metaEnv = Join-Path $metaHome '.env'
if (Test-Path -LiteralPath $metaEnv) { throw "Update the existing file in your local editor: $metaEnv" }
@"
META_PAGE_ID=$($metaPage.id)
META_PAGE_TOKEN=$($metaPage.access_token)
META_IG_USER_ID=$metaIgId
META_IG_TOKEN=$metaIgToken
"@ | Set-Content -LiteralPath $metaEnv -Encoding utf8
```

Optional settings are `META_VIDEO_DIR`, `META_FFMPEG` and `META_GRAPH_VERSION`. Put one `NAME=value` per line. Your video directory and the existing MoneyPrinter FFmpeg installation are recognized by default. FFmpeg reads local metadata. Python and Meta's endpoints perform the posting. If Python 3.11 on Windows lacks IANA time-zone data, install it once with `py -3.11 -m pip install tzdata`.

## 3. Run a batch

Save a UTF-8 JSON file. Month/day times use the current Eastern year unless you pass `--year`. ISO times with explicit offsets are useful for batches crossing New Year's Day or daylight-saving changes. Each platform uses the time in its field. If the difference is other than four elapsed hours, the script logs a warning.

```json
[
  {
    "fb": "Nov 24, 2:00 PM",
    "ig": "Nov 24, 6:00 PM",
    "file": "Video_Name.mp4",
    "caption": "Your caption goes here 🎬 #shortfilm"
  }
]
```

For a video longer than 90 seconds, add `"fb_file": "Video_Name_FB.mp4"` and put a trimmed 90-seconds-or-shorter version in the same folder. Instagram still uses `file`. A new Facebook edit uses its own matching PNG if present and otherwise inherits the original PNG. The other platform can proceed when a media validation error affects one platform only.

Facebook submits `<stem>-thumbnail.png` as the preferred thumbnail after Meta confirms the Reel is scheduled. Meta documents this cover edge for Reels. Check the result in Business Suite, since a cover can fail separately from a successfully scheduled Reel. Instagram uses `ig_thumb_offset_ms`, which defaults to `0`. Pick the timestamp of an existing frame or add `"ig_cover_url": "https://your-domain.example/Video_Name-thumbnail.jpg"` for your exact design. Convert your PNG to a JPEG of up to 8 MB and host it on a public HTTPS file URL that serves the image directly without credentials. A 9:16 cover avoids cropping on the Reels surface. The script can upload local MP4s through Meta's resumable endpoint. If your token or app is restricted to URL ingestion, use `ig_video_url` with a direct HTTPS URL serving the same bytes as the local MP4. A website or object store you already control can host either file. [Facebook video thumbnail](https://developers.facebook.com/docs/graph-api/reference/video/thumbnails#Creating) · [Instagram covers and resumable video upload](https://developers.facebook.com/documentation/instagram-platform/instagram-graph-api/reference/ig-user/media)

```powershell
py -3.11 D:\NightShift\tools\meta_reels\post_meta.py D:\path\batch.json --dry-run
py -3.11 D:\NightShift\tools\meta_reels\post_meta.py D:\path\batch.json
```

If `py -3.11` is unavailable, use the full path to the Python executable you want the queue to run. `--dry-run` reads the JSON, media, existing state, account IDs, and Instagram quota and checks any supplied media URLs. It sends read-only API requests and uses console output. A successful dry run cannot prove write access, server-side processing, cover application or public visibility.

**Windows Task Scheduler**

1. Run the Facebook scheduling pass with `--platform fb --once`. Meta publishes those slots even while your PC is off. Start with enough time for uploading, since Meta requires over 10 minutes of lead time at submission. Re-run later for any entries more than 29 days ahead.
2. Open **Task Scheduler → Create Task**. Under **General**, select the Windows user that saved `.env`. Under **Triggers → New**, create a repeating trigger every **5 minutes**, for the duration **Indefinitely**. Under **Actions → New → Start a program**, enter the full path to `python.exe` and add the arguments below. Use the real path to your batch. Under **Settings**, choose **Do not start a new instance** if the task is already running. Under **Conditions**, enable **Wake the computer to run this task** if your PC supports it. Your PC needs an internet connection when Instagram publishes.

```text
D:\NightShift\tools\meta_reels\post_meta.py D:\path\batch.json --platform ig --once
```

In the default long-running mode, Instagram preparation starts up to 10 minutes ahead and waits until the specified time to send the publish request. With Task Scheduler, the publish request runs on the first eligible invocation. By default either mode accepts a 15-minute late window. A missed slot outside that window requires a new `ig` time or an explicit `--ig-late-minutes` override. Keep a single publisher using the same state directory. A Windows Task and a long-running NightShift job with that same directory cannot run simultaneously.

The log and `post_meta.sqlite3` go in `%LOCALAPPDATA%\MetaReels`. The database deduplicates by video bytes, destination account and platform. Renaming a video or changing its date or caption will not repost the same bytes. Meta gets a new upload session if a safe transfer retry is needed. On an ambiguous publish response, the script checks the previously saved object ID. A persistent `submitting` record means you should verify the Reel or container in Meta before attempting any manual recovery. Keep the state DB and avoid overwriting the input MP4s after a batch starts. The log contains the API error number, subcode and trace ID when available.

## 4. Limits and reach

| Item | Facebook Page Reels | Instagram Reels |
| --- | --- | --- |
| API quota | 30 API-published Reels per rolling 24 hours. | The publishing guide says 100 API posts per rolling 24 hours. The quota endpoint reference shows 50. Use the live account quota printed by the script when Meta returns it. |
| Duration and size | The dedicated endpoint documents 3–90 seconds, 9:16, a 540×960 minimum and 24–60 fps. Its Reel specification table does not specify a separate file-size ceiling. | The detailed media reference lists 3 seconds–15 minutes, 300 MB, 23–60 fps, and H.264 or HEVC. Your 30–80 MB clips fit that size limit. |
| Caption and hashtags | `description` accepts hashtags. The dedicated Reels reference does not specify a separate description length or hashtag count. | 2,200 characters. Meta's API reference lists 30 hashtags, while Instagram announced a limit of five for posts and Reels. The script uses five and leaves your caption text intact. |

[Facebook Reels API specifications](https://developers.facebook.com/documentation/video-api/guides/reels-publishing) · [Instagram media specifications](https://developers.facebook.com/documentation/instagram-platform/instagram-graph-api/reference/ig-user/media) · [Instagram quota reference](https://developers.facebook.com/documentation/instagram-platform/instagram-graph-api/reference/ig-user/content_publishing_limit) · [Instagram hashtag reporting](https://www.theverge.com/news/847676/instagram-hashtags-limit-spam)

I found no documented reach penalty solely for publishing through the official API. Development-mode visibility is a separate issue. Meta describes ranking through signals including viewer behavior and predicted relevance. [Meta's ranking explanation](https://about.fb.com/news/2023/06/how-ai-ranks-content-on-facebook-and-instagram/)

## 5. Schedule each video after its NightShift render

`schedule_one.py` reads the `meta-batch-*.json` files in the video folder. It can also read a batch elsewhere through `--batch`. It takes the caption from a matching batch entry or uses the title and description from the upload sidecar. The wrapper keeps the first five hashtags and applies Instagram's 2,200-character caption limit. For a video over 90 seconds, add `fb_file` to its caption batch entry to point to a shorter version for Facebook.

New jobs use the first available 2:00 PM or 7:00 PM Eastern Facebook slot with at least 15 minutes of lead time. Instagram follows at 6:00 PM or 11:00 PM. The wrapper checks existing batch reservations, `%LOCALAPPDATA%\MetaReels\schedule-slots.json`, and the local posting database. A video can use its own existing batch slot. Add any manually planned bookings to a batch file so the wrapper can see them. The Instagram worker handles reservations created by `schedule_one.py` after Facebook confirms them.

Try this first. It validates the files and previews both times offline. Exit code `0` also covers a skipped video with a missing MP4 or PNG, or a video already confirmed on Facebook. Other failures return a nonzero exit code.

```powershell
& 'C:\Python314\python.exe' -B -X utf8 'D:\NightShift\tools\meta_reels\schedule_one.py' 'A_61YearOld_Potato_Farmer_Beat_the_Pros_in_an_875_km_Race.mp4' --dry-run
```

Insert this object directly after the Cliff Young render in `Jobs`. Copy it for each additional render and use that job's actual output filename from `DoneIfExists` when available. Add `--dry-run` to `Arguments` if you want NightShift itself to run the preview first.

```json
{
  "Name": "short33 Schedule on Meta",
  "Type": "Command",
  "Run": "C:\\Python314\\python.exe",
  "Arguments": "-B -X utf8 \"D:\\NightShift\\tools\\meta_reels\\schedule_one.py\" \"A_61YearOld_Potato_Farmer_Beat_the_Pros_in_an_875_km_Race.mp4\"",
  "WorkingFolder": "D:\\NightShift\\tools\\meta_reels",
  "Status": "Waiting"
}
```

For Instagram, open **Task Scheduler → Create Task**. Under **General**, use the Windows account holding `.env`. For unattended publishing when signed out, choose **Run whether user is logged on or not**. Under **Triggers → New**, choose a one-time start and enable repetition every **15 minutes**, duration **Indefinitely**. Under **Actions → New → Start a program**, set the program to `C:\Python314\python.exe` and paste these arguments.

```text
-B -X utf8 "D:\NightShift\tools\meta_reels\schedule_one.py" --publish-due
```

Under **Settings**, use **Do not start a new instance** and enable **Run task as soon as possible after a scheduled start is missed**. Under **Conditions**, enable **Wake the computer to run this task** if supported. The worker picks up upcoming jobs before the next tick, waits until the exact `ig` time, and allows up to 45 minutes for a late start or processing. It can run while NightShift renders. The PC needs to be powered on and online for Instagram. [Task repetition](https://learn.microsoft.com/en-us/windows/win32/taskschd/repeating-a-task) · [Task instance policy](https://learn.microsoft.com/en-us/windows/win32/taskschd/taskschedulerschema-multipleinstancespolicy-settingstype-element)
