// Notifier.cs - alerts: builds and sends the Discord and ntfy messages. (The Windows pop-up itself is shown by the main window.)
// Nothing is hard-coded: the webhook URL, ntfy server and topic all come from the settings, and empty means "off".
using System;                                   // basic .NET types
using System.Collections.Generic;               // lists
using System.IO;                                // the clip picture for Discord
using System.Net.Http;                          // sending web requests
using System.Text;                              // UTF-8
using System.Text.Json;                         // making the Discord message
using System.Threading.Tasks;                   // sending in the background

namespace NightShift
{
    /// The kinds of alert, so each can be switched on or off.
    public enum AlertKind { JobDone, JobFailed, QueueDone, MorningReport, Test, ClipMade }

    /// One web message, ready to send (or to show, for testing).
    public class WebAlert
    {
        public string Service;                                          // "Discord" or "ntfy"
        public string Url;                                              // where it goes
        public string ContentType;                                      // the body's type
        public string Body;                                             // what is sent
        public Dictionary<string, string> Headers = new Dictionary<string, string>();  // extra request headers (ntfy uses these for the title)
        public string Attachment;                                       // Discord only: a picture sent with the message (never a video)

        /// The URL with the secret part hidden, for logs and previews (Discord webhook URLs work like passwords).
        public string SafeUrl
        {
            get
            {
                if (Service != "Discord") return Url;                    // ntfy topics are shown as they are
                int i = Url.LastIndexOf('/');                            // the token is the last part
                return i > 0 ? Url.Substring(0, i + 1) + "<hidden>" : "<hidden>";
            }
        }
    }

    public static class Notifier
    {
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };  // one shared web client

        /// True if this kind of alert is switched on in the settings.
        public static bool Wanted(Config cfg, AlertKind kind)
        {
            switch (kind)
            {
                case AlertKind.JobDone: return cfg.AlertOnJobDone;
                case AlertKind.JobFailed: return cfg.AlertOnJobFailed;
                case AlertKind.QueueDone: return cfg.AlertOnQueueDone;
                case AlertKind.MorningReport: return cfg.AlertMorningReport;  // its own switch, not "queue finished"
                case AlertKind.ClipMade: return cfg.ClipAlertsOn;              // a good new clip
                default: return true;                                    // test alerts always go
            }
        }

        /// The web messages for one alert, from the settings. Empty if no web alerts are set up.
        public static List<WebAlert> Build(Config cfg, string title, string message, string picture = null)
        {
            var list = new List<WebAlert>();
            string hook = (cfg.DiscordWebhook ?? "").Trim();             // the Discord webhook URL
            if (hook != "")
            {
                string json = JsonSerializer.Serialize(new Dictionary<string, string>   // Discord's format: {"username": ..., "content": ...}
                {
                    ["username"] = "NightShift",
                    ["content"] = "**" + title + "**\n" + message,
                });
                list.Add(new WebAlert { Service = "Discord", Url = hook, ContentType = "application/json", Body = json, Attachment = Picture(picture) });
            }
            string topic = (cfg.NtfyTopic ?? "").Trim().Trim('/');       // the ntfy topic
            if (topic != "")
            {
                string server = string.IsNullOrWhiteSpace(cfg.NtfyServer) ? "https://ntfy.sh" : cfg.NtfyServer.Trim().TrimEnd('/');  // the ntfy server
                var a = new WebAlert { Service = "ntfy", Url = server + "/" + Uri.EscapeDataString(topic), ContentType = "text/plain; charset=utf-8", Body = message };
                a.Headers["Title"] = Ascii(title);                       // ntfy reads the title from a header (headers must be plain text)
                a.Headers["Tags"] = "crescent_moon";                     // a little moon icon on the phone
                list.Add(a);
            }
            return list;
        }

        /// A picture small enough for Discord (under 8 MB), or null. Videos are never attached.
        static string Picture(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string type = Path.GetExtension(path).ToLowerInvariant();
            if (type != ".jpg" && type != ".jpeg" && type != ".png") return null;
            try
            {
                var info = new FileInfo(path);
                return info.Exists && info.Length > 0 && info.Length < ClipAlerts.MaxAttachmentBytes ? info.FullName : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }
        }

        static HttpContent Content(WebAlert alert)
        {
            if (alert.Attachment != null && File.Exists(alert.Attachment))
            {
                var form = new MultipartFormDataContent();             // Discord: the message as payload_json, then the file
                var payload = new StringContent(alert.Body, Encoding.UTF8);
                payload.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("application/json");
                form.Add(payload, "payload_json");
                var file = new ByteArrayContent(File.ReadAllBytes(alert.Attachment));
                file.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(
                    Path.GetExtension(alert.Attachment).ToLowerInvariant() == ".png" ? "image/png" : "image/jpeg");
                form.Add(file, "files[0]", Path.GetFileName(alert.Attachment));
                return form;
            }
            var text = new StringContent(alert.Body, Encoding.UTF8);
            text.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(alert.ContentType);
            return text;
        }

        /// Sends the web messages in the background. log gets one line per message (with secrets hidden). The task
        /// finishes true only if every message was accepted, so a caller that must not lose an alert can retry.
        public static async Task<bool> Send(IEnumerable<WebAlert> alerts, Action<string> log)
        {
            var sends = new List<Task<bool>>();
            foreach (var a in alerts)
            {
                var alert = a;                                           // this one (for the background task)
                sends.Add(Task.Run(async () =>
                {
                    try
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Post, alert.Url))
                        {
                            req.Content = Content(alert);                                                   // the body (and picture)
                            foreach (var h in alert.Headers) req.Headers.TryAddWithoutValidation(h.Key, h.Value);  // ntfy's title etc.
                            using (var res = await http.SendAsync(req))                                       // send it
                            {
                                log?.Invoke(alert.Service + " alert " + (res.IsSuccessStatusCode ? "sent." : "failed: " + (int)res.StatusCode + " " + res.ReasonPhrase));
                                return res.IsSuccessStatusCode;
                            }
                        }
                    }
                    catch (Exception ex) { log?.Invoke(alert.Service + " alert failed: " + ex.Message); return false; }  // no internet, bad URL...
                }));
            }
            if (sends.Count == 0) return true;
            var results = await Task.WhenAll(sends);
            foreach (bool ok in results) if (!ok) return false;
            return true;
        }

        /// A readable copy of the messages, for the "Test alerts" preview. Secrets are hidden.
        public static string Preview(IEnumerable<WebAlert> alerts)
        {
            var sb = new StringBuilder();
            foreach (var a in alerts)
            {
                sb.AppendLine(a.Service + ":  POST " + a.SafeUrl);       // where it goes
                foreach (var h in a.Headers) sb.AppendLine("  " + h.Key + ": " + h.Value);  // any headers
                sb.AppendLine("  " + a.Body.Replace("\n", "\n  "));    // what it says
                if (a.Attachment != null) sb.AppendLine("  + picture " + Path.GetFileName(a.Attachment));
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        static string Ascii(string s)                                    // keep only plain characters (for a web header)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "") sb.Append(c >= 32 && c < 127 ? c : '?');
            return sb.ToString();
        }
    }
}
