using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LockMonitor
{
    /// <summary>Eine neuere Version auf GitHub.</summary>
    internal sealed class UpdateInfo
    {
        public Version Version;
        public string AssetUrl;
        public long Size;
        public string Sha256;
        public string Summary;
    }

    /// <summary>Fehler mit einer Meldung, die so dem Benutzer gezeigt werden kann.</summary>
    internal sealed class UpdateException : Exception
    {
        public readonly bool NoWriteAccess;

        public UpdateException(string message, bool noWriteAccess = false) : base(message)
        {
            NoWriteAccess = noWriteAccess;
        }
    }

    /// <summary>
    /// Aktualisiert Lock Monitor aus den GitHub-Releases. Die neue exe wird neben die laufende geladen, gegen die
    /// SHA-256-Prüfsumme aus der GitHub-API geprüft und muss eine LockMonitor-Assembly mit genau der angekündigten
    /// Version sein. Dann wird die laufende exe in .old umbenannt (das erlaubt Windows) und die neue an ihre Stelle
    /// gesetzt. Der Pfad bleibt gleich, Autostart und Einstellungen gelten weiter.
    /// </summary>
    internal static class Updater
    {
        public const string ReleasesPage = "https://github.com/gomble/Lock-Monitor/releases/latest";
        private const string LatestApi = "https://api.github.com/repos/gomble/Lock-Monitor/releases/latest";
        private const string DownloadPrefix = "https://github.com/gomble/Lock-Monitor/releases/download/";
        private const string AssetName = "LockMonitor.exe";
        private const long MaxSize = 10L * 1024 * 1024;
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        /// <summary>Nur für Tests: anderer Feed statt der GitHub-API (https, file oder http auf 127.0.0.1).</summary>
        private static string TestFeed => Environment.GetEnvironmentVariable("LOCKMONITOR_UPDATE_FEED");

        public static Version Current => Normalize(typeof(Updater).Assembly.GetName().Version);

        public static string ExePath => typeof(Updater).Assembly.Location;

        // ---------------------------------------------------------------- Suchen

        /// <summary>Die neuere Version auf GitHub oder null, wenn die installierte aktuell ist.</summary>
        public static async Task<UpdateInfo> FindNewerAsync()
        {
            string feed = TestFeed;
            if (feed != null && !IsAllowedTestUrl(feed)) feed = null;

            var release = Parse(await DownloadStringAsync(feed ?? LatestApi));
            if (release == null || release.Draft || release.Prerelease) return null;

            var match = Regex.Match(release.TagName ?? "", @"^v?(\d+(?:\.\d+){1,3})$");
            if (!match.Success) return null;
            var version = Normalize(new Version(match.Groups[1].Value));
            if (version <= Current) return null;

            var asset = release.Assets?.FirstOrDefault(a => a.Name == AssetName);
            if (asset == null || string.IsNullOrEmpty(asset.Url)) return null;
            if (feed == null && !asset.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal))
                throw new UpdateException("Die Download-Adresse der neuen Version ist unerwartet – Update abgebrochen.");
            if (asset.Size <= 0 || asset.Size > MaxSize)
                throw new UpdateException("Die neue Version hat eine unerwartete Größe – Update abgebrochen.");

            var digest = Regex.Match(asset.Digest ?? "", "^sha256:([0-9a-fA-F]{64})$");
            if (!digest.Success)
                throw new UpdateException("GitHub liefert keine Prüfsumme für die neue Version – Update abgebrochen.");

            return new UpdateInfo
            {
                Version = version,
                AssetUrl = asset.Url,
                Size = asset.Size,
                Sha256 = digest.Groups[1].Value.ToLowerInvariant(),
                Summary = Summarize(release.Body),
            };
        }

        // ---------------------------------------------------------------- Installieren

        /// <summary>Lädt die neue Version, prüft sie und tauscht die exe aus. Danach muss Lock Monitor neu starten.</summary>
        public static async Task InstallAsync(UpdateInfo info)
        {
            string exe = ExePath, fresh = exe + ".new", old = exe + ".old";

            try
            {
                DeleteIfExists(fresh);
                await DownloadFileAsync(info.AssetUrl, fresh);
            }
            catch (Exception ex) when (IsAccessDenied(ex))
            {
                throw new UpdateException("Lock Monitor darf in seinem Ordner keine Dateien ändern:\n" + Path.GetDirectoryName(exe),
                    noWriteAccess: true);
            }

            try
            {
                Verify(fresh, info);
            }
            catch
            {
                TryDelete(fresh);
                throw;
            }

            // .old einer früheren Aktualisierung kann noch gesperrt sein, wenn die alte Version noch läuft
            if (!TryDelete(old)) old = exe + ".old-" + DateTime.Now.Ticks;
            try
            {
                File.Move(exe, old);
            }
            catch (Exception ex)
            {
                TryDelete(fresh);
                throw new UpdateException("Die laufende Version konnte nicht beiseitegelegt werden: " + ex.Message,
                    noWriteAccess: IsAccessDenied(ex));
            }
            try
            {
                File.Move(fresh, exe);
            }
            catch (Exception ex)
            {
                File.Move(old, exe);
                TryDelete(fresh);
                throw new UpdateException("Die neue Version konnte nicht eingesetzt werden: " + ex.Message);
            }
            _replaced = old;
        }

        private static string _replaced;

        /// <summary>Macht den Austausch rückgängig, falls die neue Version nicht startet.</summary>
        public static void Revert()
        {
            if (_replaced == null || !File.Exists(_replaced)) return;
            string exe = ExePath;
            TryDelete(exe);
            File.Move(_replaced, exe);
            _replaced = null;
        }

        /// <summary>Reste einer Aktualisierung löschen. Direkt nach dem Update läuft die alte Version evtl. noch kurz.</summary>
        public static void CleanupLeftovers(bool justUpdated)
        {
            Task.Run(async () =>
            {
                string exe = ExePath, dir = Path.GetDirectoryName(exe), name = Path.GetFileName(exe);
                for (int attempt = 0; attempt < (justUpdated ? 20 : 1); attempt++)
                {
                    bool done = true;
                    try
                    {
                        foreach (var f in Directory.GetFiles(dir, name + ".old*").Concat(Directory.GetFiles(dir, name + ".new")))
                            done &= TryDelete(f);
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    if (done) return;
                    await Task.Delay(500);
                }
            });
        }

        private static void Verify(string path, UpdateInfo info)
        {
            if (new FileInfo(path).Length != info.Size)
                throw new UpdateException("Der Download ist unvollständig – Update abgebrochen.");

            string hash;
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                hash = string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
            if (hash != info.Sha256)
                throw new UpdateException("Die heruntergeladene Datei ist beschädigt (Prüfsumme stimmt nicht) – Update abgebrochen.");

            AssemblyName name;
            try
            {
                name = AssemblyName.GetAssemblyName(path); // liest nur die Metadaten, führt nichts aus
            }
            catch (Exception)
            {
                throw new UpdateException("Die heruntergeladene Datei ist kein Lock Monitor – Update abgebrochen.");
            }
            if (name.Name != "LockMonitor" || Normalize(name.Version) != info.Version)
                throw new UpdateException("Die heruntergeladene Datei passt nicht zu Version " + info.Version.ToString(3)
                                          + " – Update abgebrochen.");
        }

        // ---------------------------------------------------------------- Netz

        private static WebClient CreateClient()
        {
            var web = new WebClient { Encoding = Encoding.UTF8 };
            web.Headers[HttpRequestHeader.UserAgent] = "LockMonitor/" + Current.ToString(3);
            // Firmen-Proxy mit Windows-Anmeldung
            var proxy = WebRequest.DefaultWebProxy;
            if (proxy != null)
            {
                proxy.Credentials = CredentialCache.DefaultCredentials;
                web.Proxy = proxy;
            }
            return web;
        }

        private static async Task<string> DownloadStringAsync(string url)
        {
            using (var web = CreateClient())
            {
                web.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                var task = web.DownloadStringTaskAsync(new Uri(url));
                return await WithTimeout(task, web);
            }
        }

        private static async Task DownloadFileAsync(string url, string path)
        {
            using (var web = CreateClient())
            {
                var task = web.DownloadFileTaskAsync(new Uri(url), path);
                await WithTimeout(task.ContinueWith(t =>
                {
                    t.GetAwaiter().GetResult();
                    return true;
                }, TaskScheduler.Default), web);
            }
        }

        private static async Task<T> WithTimeout<T>(Task<T> task, WebClient web)
        {
            if (await Task.WhenAny(task, Task.Delay(Timeout)) != task)
            {
                web.CancelAsync();
                throw new UpdateException("GitHub antwortet nicht. Später noch einmal versuchen.");
            }
            try
            {
                return await task;
            }
            catch (WebException ex) when (!IsAccessDenied(ex))
            {
                throw new UpdateException(Describe(ex));
            }
        }

        private static string Describe(WebException ex)
        {
            if (ex.Response is HttpWebResponse response)
            {
                int code = (int)response.StatusCode;
                if (code == 403 || code == 429) return "GitHub lässt gerade keine weiteren Anfragen zu. Später noch einmal versuchen.";
                if (code == 404) return "Auf GitHub ist kein Release zu finden.";
                return $"GitHub meldet einen Fehler ({code}).";
            }
            switch (ex.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.ConnectFailure:
                case WebExceptionStatus.ProxyNameResolutionFailure:
                    return "Keine Verbindung zu GitHub. Ist der Rechner online?";
                case WebExceptionStatus.TrustFailure:
                case WebExceptionStatus.SecureChannelFailure:
                    return "Die sichere Verbindung zu GitHub ist fehlgeschlagen.";
                default:
                    return "Verbindung zu GitHub fehlgeschlagen: " + ex.Message;
            }
        }

        private static bool IsAllowedTestUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile
                   || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
        }

        // ---------------------------------------------------------------- Hilfen

#pragma warning disable CS0649 // werden vom JSON-Serializer gesetzt
        [DataContract]
        internal sealed class Release
        {
            [DataMember(Name = "tag_name")] public string TagName;
            [DataMember(Name = "body")] public string Body;
            [DataMember(Name = "draft")] public bool Draft;
            [DataMember(Name = "prerelease")] public bool Prerelease;
            [DataMember(Name = "assets")] public Asset[] Assets;
        }

        [DataContract]
        internal sealed class Asset
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "size")] public long Size;
            [DataMember(Name = "digest")] public string Digest;
            [DataMember(Name = "browser_download_url")] public string Url;
        }
#pragma warning restore CS0649

        private static Release Parse(string json)
        {
            try
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                    return (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            }
            catch (Exception)
            {
                throw new UpdateException("Die Antwort von GitHub ist unverständlich.");
            }
        }

        /// <summary>Erste Zeile der Release-Notes ohne Markdown, als kurze Beschreibung.</summary>
        private static string Summarize(string body)
        {
            var line = (body ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#")) ?? "";
            line = Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");
            line = Regex.Replace(line, @"</?kbd>|\*\*|`", "");
            return line.Length > 300 ? line.Substring(0, 297) + "…" : line;
        }

        private static Version Normalize(Version v) => new Version(v.Major, v.Minor, Math.Max(v.Build, 0));

        private static bool IsAccessDenied(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (e is UnauthorizedAccessException) return true;
            return false;
        }

        private static void DeleteIfExists(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        private static bool TryDelete(string path)
        {
            try
            {
                DeleteIfExists(path);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
