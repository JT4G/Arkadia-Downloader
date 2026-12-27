using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Arkadia.Downloader
{
    // Checks only the public, stable releases of our own repository. No credentials,
    // background service, elevation or execution of updates without user consent.
    internal static class AppUpdates
    {
        internal const string ReleasesPage = "https://github.com/JT4G/Arkadia-Downloader/releases";
        internal const string AssetName = "Arkadia-Downloader-Setup-x64.msi";
        private const string Api = "https://api.github.com/repos/JT4G/Arkadia-Downloader/releases/latest";
        private const int MaxMetadata = 2 * 1024 * 1024;
        private const long MaxInstaller = 50 * 1024 * 1024;
        private const string Agent = "Arkadia-Downloader-AppUpdater";

        internal sealed class Release
        {
            public Version Version;
            public string Url, Sha256;
            public long Size;
        }

        internal sealed class Ready
        {
            public Release Release;
            public string Path;
        }

        // Surface each verified release once per app session, without
        // interrupting downloads or stealing focus from another application.
        internal static bool ShouldNotify(Version ready, Version prompted, bool busy, bool active)
        {
            return ready != null && ready != prompted && !busy && active;
        }

        internal static bool IsInstalled(string directory)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\JT4G\Arkadia Downloader"))
                {
                    string location = key == null ? null : key.GetValue("InstallDirectory") as string;
                    return !String.IsNullOrEmpty(location) &&
                        String.Equals(System.IO.Path.GetFullPath(location).TrimEnd('\\'),
                            System.IO.Path.GetFullPath(directory).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        private static object Field(Dictionary<string, object> d, string name)
        {
            object value;
            return d != null && d.TryGetValue(name, out value) ? value : null;
        }

        internal static Release ParseLatest(string json, Version current)
        {
            Dictionary<string, object> data = new JavaScriptSerializer { MaxJsonLength = MaxMetadata }
                .DeserializeObject(json) as Dictionary<string, object>;
            string tag = Field(data, "tag_name") as string;
            if (tag == null || !Regex.IsMatch(tag, @"^v[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$") ||
                !Object.Equals(Field(data, "draft"), false) || !Object.Equals(Field(data, "prerelease"), false))
                throw new InvalidDataException("No valid stable Arkadia release was found.");
            Version version;
            if (!Version.TryParse(tag.Substring(1) + ".0", out version))
                throw new InvalidDataException("Invalid Arkadia release version.");
            if (version <= current) return null;
            object[] assets = Field(data, "assets") as object[];
            Release result = null;
            if (assets != null)
                foreach (object item in assets)
                {
                    var asset = item as Dictionary<string, object>;
                    if (!String.Equals(Field(asset, "name") as string, AssetName, StringComparison.Ordinal)) continue;
                    string url = Field(asset, "browser_download_url") as string;
                    string digest = Field(asset, "digest") as string;
                    long size;
                    string expected = ReleasesPage + "/download/" + tag + "/" + AssetName;
                    if (result != null || url != expected || digest == null || !Regex.IsMatch(digest, @"^sha256:[a-fA-F0-9]{64}$") ||
                        !Int64.TryParse(Convert.ToString(Field(asset, "size"), CultureInfo.InvariantCulture), out size) ||
                        size <= 0 || size > MaxInstaller || !Object.Equals(Field(asset, "state"), "uploaded"))
                        throw new InvalidDataException("The Arkadia release installer metadata did not pass verification.");
                    result = new Release { Version = version, Url = url, Sha256 = digest.Substring(7).ToLowerInvariant(), Size = size };
                }
            if (result == null) throw new InvalidDataException("The latest Arkadia release has no verified installer.");
            return result;
        }

        internal static bool IsReleaseAssetHost(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
                return false;
            string host = uri.Host.ToLowerInvariant();
            if (host == "github.com")
                return Regex.IsMatch(uri.AbsolutePath, @"^/JT4G/Arkadia-Downloader/releases/download/v[0-9]+\.[0-9]+\.[0-9]+/Arkadia-Downloader-Setup-x64\.msi$");
            return host == "release-assets.githubusercontent.com" || host == "objects.githubusercontent.com" ||
                host == "github-releases.githubusercontent.com";
        }

        private static T Fetch<T>(string url, bool metadata, CancellationToken token, Func<HttpWebResponse, T> consume)
        {
            Uri uri = new Uri(url);
            for (int hop = 0; hop < 6; hop++)
            {
                token.ThrowIfCancellationRequested();
                if (metadata ? uri.AbsoluteUri != Api : !IsReleaseAssetHost(uri))
                    throw new InvalidDataException("The Arkadia update service returned an unexpected download location.");
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                request.UserAgent = Agent;
                request.Accept = metadata ? "application/vnd.github+json" : "application/octet-stream";
                request.AllowAutoRedirect = false;
                request.Timeout = 20000;
                request.ReadWriteTimeout = 20000;
                using (token.Register(() => request.Abort()))
                {
                    try
                    {
                        using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                        {
                            int code = (int)response.StatusCode;
                            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                            {
                                Uri next;
                                if (metadata || !Uri.TryCreate(uri, response.Headers["Location"], out next))
                                    throw new InvalidDataException("Unexpected Arkadia update redirect.");
                                uri = next;
                                continue;
                            }
                            if (code != 200) throw new InvalidDataException("Unexpected HTTP response from the update service.");
                            T result = consume(response);
                            token.ThrowIfCancellationRequested();
                            return result;
                        }
                    }
                    catch (WebException ex)
                    {
                        token.ThrowIfCancellationRequested();
                        var response = ex.Response as HttpWebResponse;
                        if (response != null)
                        {
                            int code = (int)response.StatusCode;
                            response.Close();
                            throw new IOException("GitHub update service returned HTTP " + code + ".");
                        }
                        throw new IOException("Could not contact the GitHub update service: " + ex.Status + ".");
                    }
                    catch (IOException) { token.ThrowIfCancellationRequested(); throw; }
                    catch (ObjectDisposedException) { token.ThrowIfCancellationRequested(); throw; }
                }
            }
            throw new InvalidDataException("Too many Arkadia update redirects.");
        }

        internal static bool VerifyFile(Release release, string path)
        {
            return release != null && File.Exists(path) && new FileInfo(path).Length == release.Size &&
                String.Equals(Engine.Sha256(path), release.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        internal static Task<Ready> CheckAndDownloadAsync(Version current, IProgress<string> status, CancellationToken token)
        {
            return Task.Run(() => {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromMinutes(3));
                    CancellationToken ct = deadline.Token;
                    status.Report("Checking app updates…");
                    string json = Fetch(Api, true, ct, response => {
                        using (var stream = response.GetResponseStream())
                        using (var memory = new MemoryStream())
                        {
                            byte[] buffer = new byte[16384];
                            int count;
                            while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (memory.Length + count > MaxMetadata) throw new InvalidDataException("Update metadata is too large.");
                                memory.Write(buffer, 0, count);
                            }
                            return Encoding.UTF8.GetString(memory.ToArray());
                        }
                    });
                    Release release = ParseLatest(json, current);
                    if (release == null) return null;
                    string root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Arkadia Downloader", "updates", release.Version.ToString(3));
                    Directory.CreateDirectory(root);
                    string path = System.IO.Path.Combine(root, AssetName);
                    if (VerifyFile(release, path)) return new Ready { Release = release, Path = path };
                    string partial = path + "." + Guid.NewGuid().ToString("N") + ".part";
                    try
                    {
                        status.Report("Downloading app v" + release.Version.ToString(3) + "…");
                        Fetch(release.Url, false, ct, response => {
                            long total = 0;
                            if (response.ContentLength >= 0 && response.ContentLength != release.Size)
                                throw new InvalidDataException("The installer size does not match the release.");
                            using (var stream = response.GetResponseStream())
                            using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                byte[] buffer = new byte[65536];
                                int count;
                                while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    total += count;
                                    if (total > release.Size) throw new InvalidDataException("The installer exceeds its published size.");
                                    file.Write(buffer, 0, count);
                                }
                            }
                            return total;
                        });
                        ct.ThrowIfCancellationRequested();
                        if (!VerifyFile(release, partial)) throw new InvalidDataException("The installer SHA-256 or size did not match GitHub.");
                        if (File.Exists(path))
                        {
                            if (VerifyFile(release, path)) return new Ready { Release = release, Path = path };
                            File.Delete(path);
                        }
                        File.Move(partial, path);
                        // Preserve Internet-zone information where supported. The
                        // Windows installer and any security prompts remain in control.
                        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
                        catch (IOException) { } catch (UnauthorizedAccessException) { } catch (NotSupportedException) { }
                        return new Ready { Release = release, Path = path };
                    }
                    finally { try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                }
            }, token);
        }
    }
}
