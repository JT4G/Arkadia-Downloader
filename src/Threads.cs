using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Arkadia.Downloader
{
    // Native resolver: only public Threads post metadata and Meta's media CDN.
    // No browser cookies, account credentials, external downloader service or plugins.
    internal static class ThreadsResolver
    {
        private const int MaxPageBytes = 16 * 1024 * 1024;
        private const string BrowserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36";
        // Public link-preview HTML is useful when the interactive page is a JS shell.
        // Never download from this preview until the official oEmbed endpoint confirms
        // that the exact canonical post is public. No authenticated access is attempted.
        private const string PreviewAgent = "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";
        private static readonly Regex Script = new Regex(@"<script\b(?<attrs>[^>]*)>(?<body>.*?)</script\s*>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(5));
        private static readonly Regex Tags = new Regex(@"<(?:meta|link|blockquote)\b[^>]*>",
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(5));
        private static readonly Regex Attr = new Regex(@"(?<key>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')",
            RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2));
        private static readonly Regex Handle = new Regex(@"^[A-Za-z0-9._]{1,64}$", RegexOptions.CultureInvariant);

        internal sealed class Video
        {
            public string Url, PostId, Username, Caption;
            public int Width, Height;
            public long Bitrate;
            public bool LinkedInline, QuotedAttachment;
        }

        private sealed class Page
        {
            public string Url, Html;
        }

        private static Dictionary<string, string> Attributes(string html)
        {
            Dictionary<string, string> attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Attr.Matches(html))
                if (!attrs.ContainsKey(m.Groups["key"].Value))
                    attrs.Add(m.Groups["key"].Value, WebUtility.HtmlDecode(m.Groups["value"].Value));
            return attrs;
        }

        private static string Value(Dictionary<string, string> fields, string key)
        {
            string value;
            return fields.TryGetValue(key, out value) ? value : null;
        }

        private static object Field(Dictionary<string, object> fields, string name)
        {
            object value;
            return fields != null && fields.TryGetValue(name, out value) ? value : null;
        }

        private static string Text(Dictionary<string, object> fields, string name)
        {
            return Field(fields, name) as string;
        }

        private static int PositiveInt(object value)
        {
            int n;
            return value != null && Int32.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out n) &&
                n > 0 && n <= 32768 ? n : 0;
        }

        private static long PositiveLong(object value)
        {
            long n;
            return value != null && Int64.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out n) && n > 0 ? n : 0;
        }

        private static bool Secure(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
                uri.IsDefaultPort && uri.UserInfo.Length == 0;
        }

        internal static bool IsMediaUrl(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !Secure(uri)) return false;
            string host = uri.Host.ToLowerInvariant();
            // A suffix match includes the dot; facebook-cdn.example or fbcdn.net.evil
            // must never become a download destination.
            return host == "fbcdn.net" || host.EndsWith(".fbcdn.net", StringComparison.Ordinal) ||
                host == "cdninstagram.com" || host.EndsWith(".cdninstagram.com", StringComparison.Ordinal);
        }

        private static bool IsPostUri(Uri uri)
        {
            string normalized;
            return Secure(uri) && VideoLinks.TryNormalize(uri.AbsoluteUri, out normalized) &&
                VideoLinks.Platform(normalized) == "Threads";
        }

        private static bool IsGraphUri(Uri uri)
        {
            return Secure(uri) && uri.Host.Equals("graph.threads.com", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(uri.AbsolutePath, @"^/(?:v[0-9]+\.[0-9]+/)?oembed/?$");
        }

        // Only approved hosts are contacted, including after every HTTP redirect.
        private static T Fetch<T>(string url, Func<Uri, bool> permit, string agent, CancellationToken token,
            Func<HttpWebResponse, T> read)
        {
            Uri uri = new Uri(url);
            for (int hop = 0; hop <= 5; hop++)
            {
                token.ThrowIfCancellationRequested();
                if (!permit(uri)) throw new InvalidDataException("Threads returned a redirect outside the approved public service.");
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                request.Timeout = 25000;
                request.ReadWriteTimeout = 25000;
                request.UserAgent = agent;
                request.Accept = "*/*";
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                using (token.Register(() => request.Abort()))
                {
                    try
                    {
                        using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                        {
                            int code = (int)response.StatusCode;
                            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                            {
                                string location = response.Headers["Location"];
                                Uri next;
                                if (String.IsNullOrEmpty(location) || !Uri.TryCreate(uri, location, out next))
                                    throw new InvalidDataException("Threads returned an invalid redirect.");
                                uri = next;
                                continue;
                            }
                            if (code != 200) throw new InvalidDataException("Threads returned HTTP " + code + ".");
                            T result = read(response);
                            token.ThrowIfCancellationRequested();
                            return result;
                        }
                    }
                    catch (WebException ex)
                    {
                        token.ThrowIfCancellationRequested();
                        HttpWebResponse error = ex.Response as HttpWebResponse;
                        if (error != null)
                        {
                            int code = (int)error.StatusCode;
                            error.Close();
                            throw new InvalidDataException("Threads returned HTTP " + code +
                                ". The post may be unavailable, private, blocked or rate-limited.");
                        }
                        throw new IOException("Could not connect to Threads or its media CDN. " + ex.Status);
                    }
                    catch (IOException) { token.ThrowIfCancellationRequested(); throw; }
                    catch (ObjectDisposedException) { token.ThrowIfCancellationRequested(); throw; }
                }
            }
            throw new InvalidDataException("Too many Threads redirects.");
        }

        private static string ReadText(HttpWebResponse response, int maxBytes, CancellationToken token)
        {
            if (response.ContentLength > maxBytes) throw new InvalidDataException("Threads metadata is too large.");
            using (Stream stream = response.GetResponseStream())
            using (MemoryStream memory = new MemoryStream())
            {
                byte[] buffer = new byte[32768];
                int count;
                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (memory.Length + count > maxBytes) throw new InvalidDataException("Threads metadata is too large.");
                    memory.Write(buffer, 0, count);
                }
                return Encoding.UTF8.GetString(memory.ToArray());
            }
        }

        private static Page FetchPage(string url, string agent, CancellationToken token)
        {
            return Fetch(url, IsPostUri, agent, token, response => new Page {
                Url = response.ResponseUri.AbsoluteUri, Html = ReadText(response, MaxPageBytes, token)
            });
        }

        internal static string CanonicalUrl(string requested, string finalUrl, string html)
        {
            string normalized;
            if (!VideoLinks.TryNormalize(requested, out normalized) || VideoLinks.Platform(normalized) != "Threads")
                throw new InvalidDataException("Invalid Threads post.");
            string id = VideoLinks.ThreadsPostId(normalized);
            string canonical = null;
            if (VideoLinks.TryNormalize(finalUrl, out canonical) && VideoLinks.Platform(canonical) == "Threads")
            {
                string redirected = VideoLinks.ThreadsPostId(canonical);
                if (id != null && redirected != null && id != redirected)
                    throw new InvalidDataException("Threads redirected to a different post.");
                if (redirected == null) canonical = null;
            }
            else canonical = null;

            foreach (Match match in Tags.Matches(html ?? ""))
            {
                Dictionary<string, string> a = Attributes(match.Value);
                string candidate = String.Equals(Value(a, "property"), "og:url", StringComparison.OrdinalIgnoreCase)
                    ? Value(a, "content")
                    : String.Equals(Value(a, "rel"), "canonical", StringComparison.OrdinalIgnoreCase) ? Value(a, "href") : null;
                string parsed;
                if (!VideoLinks.TryNormalize(candidate, out parsed) || VideoLinks.Platform(parsed) != "Threads") continue;
                string found = VideoLinks.ThreadsPostId(parsed);
                if (found == null) continue;
                string existing = canonical == null ? id : VideoLinks.ThreadsPostId(canonical);
                if (existing != null && found != existing)
                    throw new InvalidDataException("Threads page metadata refers to a different post.");
                canonical = parsed;
            }
            if (canonical == null && id != null) canonical = normalized;
            if (canonical == null || VideoLinks.ThreadsPostId(canonical) == null)
                throw new InvalidDataException("Could not resolve this Threads share link to an individual public post.");
            return canonical;
        }

        private static string UsernameFromUrl(string canonical)
        {
            Match m = Regex.Match(canonical, @"/@(?<user>[A-Za-z0-9._]{1,64})/post/");
            return m.Success ? m.Groups["user"].Value : "threads";
        }

        private static Video BestVersion(Dictionary<string, object> media)
        {
            object[] versions = Field(media, "video_versions") as object[];
            Video best = null;
            if (versions == null) return null;
            foreach (object version in versions)
            {
                Dictionary<string, object> d = version as Dictionary<string, object>;
                string url = Text(d, "url");
                if (!IsMediaUrl(url)) continue;
                Video candidate = new Video {
                    Url = url, Width = PositiveInt(Field(d, "width")), Height = PositiveInt(Field(d, "height")),
                    Bitrate = PositiveLong(Field(d, "bitrate"))
                };
                if (best == null || (long)candidate.Width * candidate.Height > (long)best.Width * best.Height ||
                    ((long)candidate.Width * candidate.Height == (long)best.Width * best.Height && candidate.Bitrate > best.Bitrate))
                    best = candidate;
            }
            return best;
        }

        private static Video FirstAttachedVideo(Dictionary<string, object> media)
        {
            Video best = BestVersion(media);
            if (best != null) return best;
            object[] carousel = Field(media, "carousel_media") as object[];
            if (carousel != null)
                foreach (object item in carousel)
                    if ((best = BestVersion(item as Dictionary<string, object>)) != null) return best;
            return null;
        }

        private static Video VideoForPost(Dictionary<string, object> post, string canonical)
        {
            // Prefer the post's own first attached video. Some public posts have
            // null video_versions/carousel_media and expose their actual inline
            // attachment under text_post_app_info.linked_inline_media instead.
            // Follow only explicit attachment edges, never arbitrary nested
            // videos, replies or unrelated recommendations.
            Dictionary<string, object> info = Field(post, "text_post_app_info") as Dictionary<string, object>;
            if (Object.Equals(Field(info, "is_post_unavailable"), true)) return null;
            Video best = FirstAttachedVideo(post);
            if (best == null)
            {
                Dictionary<string, object> inline = Field(info, "linked_inline_media") as Dictionary<string, object>;
                Dictionary<string, object> inlineInfo = Field(inline, "text_post_app_info") as Dictionary<string, object>;
                if (inline != null && !Object.Equals(Field(inlineInfo, "is_post_unavailable"), true))
                {
                    best = FirstAttachedVideo(inline);
                    if (best != null) best.LinkedInline = true;
                }
            }
            // A public quote may display a video from a different post. Only
            // accept the precise explicit quoted attachment exposed on the
            // requested post; never search arbitrary quoted/recommended objects.
            if (best == null)
            {
                Dictionary<string, object> share = Field(info, "share_info") as Dictionary<string, object>;
                Dictionary<string, object> quoted = Field(share, "quoted_attachment_post") as Dictionary<string, object>;
                Dictionary<string, object> quotedInfo = Field(quoted, "text_post_app_info") as Dictionary<string, object>;
                if (quoted != null && !Object.Equals(Field(quotedInfo, "is_post_unavailable"), true))
                {
                    best = FirstAttachedVideo(quoted);
                    if (best != null) best.QuotedAttachment = true;
                }
            }
            if (best == null) return null;
            best.PostId = VideoLinks.ThreadsPostId(canonical);
            best.Username = UsernameFromUrl(canonical);
            string username = Text(Field(post, "user") as Dictionary<string, object>, "username");
            if (!String.IsNullOrEmpty(username) && Handle.IsMatch(username)) best.Username = username;
            best.Caption = Text(Field(post, "caption") as Dictionary<string, object>, "text");
            return best;
        }

        private static Video SearchJson(object value, string canonical, string id, ref int budget, int depth)
        {
            if (--budget < 0 || depth > 128) return null;
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                string code = Text(map, "code") ?? Text(map, "shortcode");
                if (String.Equals(code, id, StringComparison.Ordinal))
                {
                    Video result = VideoForPost(map, canonical);
                    if (result != null) return result;
                }
                foreach (object child in map.Values)
                {
                    Video result = SearchJson(child, canonical, id, ref budget, depth + 1);
                    if (result != null) return result;
                    if (budget < 0) break;
                }
            }
            else
            {
                object[] array = value as object[];
                if (array != null)
                    foreach (object child in array)
                    {
                        Video result = SearchJson(child, canonical, id, ref budget, depth + 1);
                        if (result != null) return result;
                        if (budget < 0) break;
                    }
            }
            return null;
        }

        internal static Video ParsePost(string canonical, string html)
        {
            string id = VideoLinks.ThreadsPostId(canonical);
            if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(html)) return null;
            JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaxPageBytes, RecursionLimit = 128 };
            int budget = 500000;
            foreach (Match script in Script.Matches(html))
            {
                Dictionary<string, string> attrs = Attributes(script.Groups["attrs"].Value);
                if (!String.Equals(Value(attrs, "type"), "application/json", StringComparison.OrdinalIgnoreCase)) continue;
                string data = script.Groups["body"].Value.Trim();
                if (data.IndexOf(id, StringComparison.Ordinal) < 0) continue;
                object parsed;
                try { parsed = json.DeserializeObject(data); }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                Video result = SearchJson(parsed, canonical, id, ref budget, 0);
                if (result != null) return result;
                if (budget < 0) break;
            }
            // Open Graph's direct video is only accepted when OG URL explicitly
            // identifies the same post. Never scrape arbitrary MP4s from page text.
            string ogUrl = null, video = null, secureVideo = null, type = null;
            int width = 0, height = 0;
            foreach (Match match in Tags.Matches(html))
            {
                Dictionary<string, string> a = Attributes(match.Value);
                string property = Value(a, "property"), content = Value(a, "content");
                if (property == "og:url") ogUrl = content;
                if (property == "og:video" || property == "og:video:url") video = content;
                if (property == "og:video:secure_url") secureVideo = content;
                if (property == "og:video:type") type = content;
                if (property == "og:video:width") width = PositiveInt(content);
                if (property == "og:video:height") height = PositiveInt(content);
            }
            string normalizedOg;
            string mediaUrl = IsMediaUrl(secureVideo) ? secureVideo : video;
            if (VideoLinks.TryNormalize(ogUrl, out normalizedOg) && VideoLinks.ThreadsPostId(normalizedOg) == id &&
                IsMediaUrl(mediaUrl) && (type == null || type == "video/mp4"))
                return new Video { Url = mediaUrl, PostId = id, Username = UsernameFromUrl(canonical), Width = width, Height = height };
            return null;
        }

        internal static bool IsPublicEmbed(string canonical, string payload)
        {
            Dictionary<string, object> response = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024 }
                .DeserializeObject(payload) as Dictionary<string, object>;
            if (!String.Equals(Text(response, "provider_name"), "Threads", StringComparison.OrdinalIgnoreCase) ||
                Field(response, "error") != null || Text(response, "html") == null) return false;
            foreach (Match tag in Tags.Matches(Text(response, "html")))
            {
                string href = Value(Attributes(tag.Value), "data-text-post-permalink");
                string normalized;
                if (VideoLinks.TryNormalize(href, out normalized) &&
                    VideoLinks.ThreadsPostId(normalized) == VideoLinks.ThreadsPostId(canonical)) return true;
            }
            return false;
        }

        private static void ConfirmPublic(string canonical, CancellationToken token)
        {
            string endpoint = "https://graph.threads.com/oembed?url=" + Uri.EscapeDataString(canonical);
            string result = Fetch(endpoint, IsGraphUri, BrowserAgent, token, response => ReadText(response, 2 * 1024 * 1024, token));
            bool confirmed = false;
            try { confirmed = IsPublicEmbed(canonical, result); }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            if (!confirmed)
                throw new InvalidDataException("Threads could not confirm that this exact post is publicly embeddable.");
        }

        private static Video Resolve(string url, IProgress<string> status, CancellationToken token)
        {
            status.Report(Engine.ResolvePrefix + "Resolving public Threads post…");
            Page page = null;
            try
            {
                page = FetchPage(url, BrowserAgent, token);
                string canonical = CanonicalUrl(url, page.Url, page.Html);
                Video video = ParsePost(canonical, page.Html);
                if (video != null) return video;
            }
            catch (InvalidDataException) { token.ThrowIfCancellationRequested(); }
            catch (IOException) { token.ThrowIfCancellationRequested(); }

            // Only public preview metadata. Confirm the canonical post through
            // Meta's tokenless oEmbed service before accepting any preview media.
            status.Report(Engine.ResolvePrefix + "Checking public Threads link preview…");
            Page preview = FetchPage(url, PreviewAgent, token);
            string target = CanonicalUrl(url, preview.Url, preview.Html);
            ConfirmPublic(target, token);
            Video result = ParsePost(target, preview.Html);
            if (result == null) throw new InvalidDataException("No supported video attachment was exposed for this public Threads post. Photo-only or external embedded videos may not be supported.");
            return result;
        }

        internal static string FileName(Video media)
        {
            string user = Handle.IsMatch(media.Username ?? "") ? media.Username : "threads";
            string caption = Regex.Replace(media.Caption ?? "", @"[\x00-\x1f<>:""/\\|?*]", " ").Trim().TrimEnd('.');
            caption = Regex.Replace(caption, @"\s+", " ");
            if (caption.Length > 70) caption = caption.Substring(0, 70).TrimEnd(' ', '.');
            return "Threads - @" + user + (caption.Length == 0 ? "" : " - " + caption) + " [" + media.PostId + "].mp4";
        }

        internal static Task<DownloadResult> DownloadAsync(string url, string staging, IProgress<string> status, CancellationToken token, Dictionary<string, string> completedThreads)
        {
            return Task.Run(() => {
                string partial = Path.Combine(staging, "threads-source.part");
                try
                {
                    Video video = Resolve(url, status, token);
                    string existing;
                    if (completedThreads != null && completedThreads.TryGetValue(video.PostId, out existing) && File.Exists(existing))
                        return new DownloadResult { Success = true, AlreadySaved = true, FilePath = existing, ThreadsPostId = video.PostId };
                    string target = Path.Combine(staging, FileName(video));
                    status.Report((video.LinkedInline ? "Threads linked inline video selected: " :
                        video.QuotedAttachment ? "Threads quoted attachment video selected: " : "Threads video selected: ") + (video.Width > 0 && video.Height > 0 ?
                        video.Width + "x" + video.Height : "best available public MP4") + ".");
                    status.Report(Engine.ResolvePrefix + "Downloading Threads video…");
                    Fetch(video.Url, uri => IsMediaUrl(uri.AbsoluteUri), BrowserAgent, token, response => {
                        string contentType = (response.ContentType ?? "").Split(';')[0].Trim();
                        if (!contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
                            contentType != "application/octet-stream")
                            throw new InvalidDataException("Threads CDN did not return video data.");
                        long length = response.ContentLength;
                        long total = 0;
                        Stopwatch timer = Stopwatch.StartNew();
                        long lastReport = -500;
                        using (Stream stream = response.GetResponseStream())
                        using (FileStream file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[128 * 1024];
                            int count;
                            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                file.Write(buffer, 0, count); total += count;
                                if (length > 0 && timer.ElapsedMilliseconds - lastReport >= 350)
                                {
                                    lastReport = timer.ElapsedMilliseconds;
                                    double percent = Math.Min(100, 100.0 * total / length);
                                    double speed = total / Math.Max(0.001, timer.Elapsed.TotalSeconds) / 1048576.0;
                                    status.Report(Engine.ProgressPrefix + percent.ToString("0.0", CultureInfo.InvariantCulture) +
                                        "%|" + speed.ToString("0.00", CultureInfo.InvariantCulture) + "MiB/s|NA");
                                }
                            }
                        }
                        if (total == 0 || (length > 0 && total != length))
                            throw new InvalidDataException("Threads video transfer was empty or incomplete.");
                        return total;
                    });
                    token.ThrowIfCancellationRequested();
                    if (File.Exists(target)) File.Delete(target); // staging only
                    File.Move(partial, target);
                    status.Report(Engine.ProgressPrefix + "100%|NA|NA");
                    status.Report(Engine.FilePrefix + target);
                    return new DownloadResult { Success = true, FilePath = target, ThreadsPostId = video.PostId };
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (!(ex is IOException || ex is InvalidDataException || ex is ArgumentException ||
                        ex is InvalidOperationException || ex is RegexMatchTimeoutException)) throw;
                    // Do not log signed CDN URLs or response bodies.
                    return new DownloadResult { Error = "Threads: " + ex.Message };
                }
                finally { try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }, token);
        }
    }
}
