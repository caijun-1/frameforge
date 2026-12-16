using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace FrameForge.Sys
{
    /// <summary>
    /// 版本检查。只有用户在设置里打开"检查更新"才会联网,
    /// 请求的是 GitHub 公开的 releases/latest 接口,不带任何本机信息。
    /// </summary>
    public static class UpdateCheck
    {
        private const string Repo = "caijun-1/frameforge";
        private const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
        private const string FallbackUrl = "https://github.com/" + Repo + "/releases/latest";

        private static readonly object Gate = new object();
        private static string latestTag = "";
        private static string latestUrl = "";
        private static string exeUrl = "";
        private static string shaUrl = "";
        private static string lastError = "";
        private static int busy;

        public static string LatestTag { get { lock (Gate) { return latestTag; } } }
        public static string LatestUrl { get { lock (Gate) { return latestUrl; } } }
        public static string ExeUrl { get { lock (Gate) { return exeUrl; } } }
        public static string ShaUrl { get { lock (Gate) { return shaUrl; } } }
        public static bool Busy { get { return Volatile.Read(ref busy) != 0; } }
        /// <summary>最近一次检查失败的原因;为空表示成功。界面靠它区分“已是最新”和“没连上”。</summary>
        public static string LastError { get { lock (Gate) { return lastError; } } }

        public static string CurrentVersion
        {
            get
            {
                Version v = typeof(UpdateCheck).Assembly.GetName().Version;
                string s = v.Major + "." + v.Minor + "." + v.Build;
                // 四段版本(如 1.4.1.1)必须带上修订号,否则 1.4.1.1 会被当成 1.4.1,
                // 导致已是最新也一直提示"发现新版本"。
                if (v.Revision > 0) s += "." + v.Revision;
                return s;
            }
        }

        /// <summary>后台请求最新版本,回调参数为"是否有更新"。回调在后台线程执行。</summary>
        public static void Start(Action<bool> done)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            Thread t = new Thread(delegate()
            {
                bool newer = false;
                lock (Gate) { lastError = ""; }
                try
                {
                    TryEnableTls12();
                    newer = Resolve();
                }
                catch (Exception ex)
                {
                    lock (Gate) { lastError = ex.Message; }
                    Log.Write("update check failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
                if (done != null)
                {
                    try { done(newer); }
                    catch (Exception ex) { Log.Write("update callback failed: " + ex.Message); }
                }
            });
            t.IsBackground = true;
            t.Name = "update-check";
            t.Start();
        }

        [DataContract]
        private sealed class ReleaseInfo
        {
            [DataMember(Name = "tag_name")] internal string Tag { get; set; }
            [DataMember(Name = "assets")] internal ReleaseAsset[] Assets { get; set; }

            internal string Find(string name)
            {
                if (Assets != null)
                    foreach (ReleaseAsset asset in Assets)
                        if (asset != null && asset.Name == name && TrustedAsset(asset.Url, Tag, name)) return asset.Url;
                return "";
            }
        }

        [DataContract]
        private sealed class ReleaseAsset
        {
            [DataMember(Name = "name")] internal string Name { get; set; }
            [DataMember(Name = "browser_download_url")] internal string Url { get; set; }
        }

        private static ReleaseInfo ParseRelease(string json)
        {
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (ReleaseInfo)new DataContractJsonSerializer(typeof(ReleaseInfo)).ReadObject(stream);
        }

        private static bool Resolve()
        {
            ReleaseInfo release = null;
            string apiError = "";
            // Use the independent redirect immediately when the API is offline or rate-limited.
            try { release = ParseRelease(Get(Api)); }
            catch (Exception ex) { apiError = ex.Message; }
            string tag = release == null ? "" : (release.Tag ?? "").Trim();
            Version tagVersion;
            if (TryVersion(tag, out tagVersion))
            {
                string url = "https://github.com/" + Repo + "/releases/tag/" + Uri.EscapeDataString(tag);
                lock (Gate)
                {
                    latestTag = tag.TrimStart('v', 'V');
                    latestUrl = url.Length > 0 ? url : FallbackUrl;
                    exeUrl = release.Find("FrameForge.exe");
                    shaUrl = release.Find("FrameForge.exe.sha256");
                }
                return Compare(LatestTag, CurrentVersion) > 0;
            }

            string htmlTag = LatestTagFromRedirect();
            Version redirectVersion;
            if (!TryVersion(htmlTag, out redirectVersion))
                throw new Exception(apiError.Length > 0 ? apiError : "release lookup failed");

            lock (Gate)
            {
                latestTag = htmlTag.TrimStart('v', 'V');
                latestUrl = "https://github.com/" + Repo + "/releases/tag/" + htmlTag;
                exeUrl = "https://github.com/" + Repo + "/releases/download/" + htmlTag + "/FrameForge.exe";
                shaUrl = "https://github.com/" + Repo + "/releases/download/" + htmlTag + "/FrameForge.exe.sha256";
            }
            Log.Write("update check used release redirect: " + htmlTag);
            return Compare(LatestTag, CurrentVersion) > 0;
        }

        /// <summary>GET /releases/latest 会 302 到 /releases/tag/vX.Y.Z,只读响应头,不下载页面。</summary>
        private static string LatestTagFromRedirect()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(FallbackUrl);
                req.UserAgent = "FrameForge/" + CurrentVersion;
                req.AllowAutoRedirect = false;
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) return TagFromRedirect(resp);
            }
            catch (WebException we)
            {
                using (HttpWebResponse resp = we.Response as HttpWebResponse) return TagFromRedirect(resp);
            }
            catch (Exception) { return ""; }
        }

        private static string TagFromRedirect(HttpWebResponse resp)
        {
            if (resp == null || (int)resp.StatusCode < 300 || (int)resp.StatusCode >= 400) return "";
            Uri url;
            if (!Uri.TryCreate(new Uri(FallbackUrl), resp.Headers["Location"] ?? "", out url)
                || url.Scheme != Uri.UriSchemeHttps || !string.Equals(url.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                return "";
            string prefix = "/" + Repo + "/releases/tag/";
            if (!url.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal)) return "";
            return Uri.UnescapeDataString(url.AbsolutePath.Substring(prefix.Length).Trim('/'));
        }

        public static void OpenDownloadPage()
        {
            string url = LatestUrl;
            if (string.IsNullOrEmpty(url)) url = FallbackUrl;
            try { Process.Start(url); }
            catch (Exception ex) { Log.Write("open update page failed: " + ex.Message); }
        }

        /// <summary>
        /// 下载并验证新版 EXE，再交给等待本进程正常退出的原子替换助手。
        /// 返回空字符串表示助手已确认接管；否则返回错误。必须在后台线程调用。
        /// </summary>
        public static string DownloadAndInstall(Action<int> progress, string approvedTag)
        {
            // 随机文件名:固定的 %TEMP%\FrameForge.update.exe 可被本地程序预放置/替换。
            string tmp = Path.Combine(Path.GetTempPath(),
                "FrameForge.update." + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                string currentExeUrl;
                string currentShaUrl;
                string tag;
                lock (Gate)
                {
                    currentExeUrl = exeUrl;
                    currentShaUrl = shaUrl;
                    tag = latestTag;
                }
                if (!SameVersion(tag, approvedTag) || Compare(tag, CurrentVersion) <= 0)
                    return I18n.T("upd.err.ver", tag);
                if (currentExeUrl.Length == 0) return I18n.T("upd.err.asset");
                if (currentShaUrl.Length == 0) return I18n.T("upd.err.sha");
                if (!TrustedAsset(currentExeUrl, tag, "FrameForge.exe")
                    || !TrustedAsset(currentShaUrl, tag, "FrameForge.exe.sha256")) return I18n.T("upd.err.url");

                TryEnableTls12();
                string want = FirstHash(Get(currentShaUrl));
                if (want.Length != 64) return I18n.T("upd.err.sha");

                if (progress != null) progress(0);
                DownloadFile(currentExeUrl, tmp, progress);

                if (!string.Equals(UpdateInstaller.Hash(tmp), want, StringComparison.OrdinalIgnoreCase))
                    return I18n.T("upd.err.hash");

                string fileVer;
                if (!PackageMatches(tmp, tag, out fileVer)) return I18n.T("upd.err.ver", fileVer);
                string exe = Process.GetCurrentProcess().MainModule.FileName;
                if (FpsEngine.HasTrustedSignature(exe)
                    && (!FpsEngine.HasTrustedSignature(tmp) || !SamePublisher(exe, tmp))) return I18n.T("err.sign");

                string err;
                return UpdateInstaller.Launch(tmp, tag, want, out err) ? "" : err;
            }
            catch (Exception ex)
            {
                Log.Warn("update install failed: " + ex.Message);
                return ex.Message;
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        private static bool TrustedAsset(string url, string tag, string name)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps
                || !u.IsDefaultPort || u.UserInfo.Length != 0
                || !string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
            string[] fields = u.AbsolutePath.Split('/');
            return fields.Length == 7 && fields[0] == "" && fields[1] == "caijun-1" && fields[2] == "frameforge"
                && fields[3] == "releases" && fields[4] == "download" && fields[6] == name
                && SameVersion(fields[5], tag);
        }

        private static void DownloadFile(string url, string path, Action<int> progress)
        {
            Exception last = null;
            // 国内到 GitHub 的连接经常在握手阶段断,单次失败不代表地址失效,重试三次。
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.UserAgent = "FrameForge/" + CurrentVersion;
                    request.Timeout = 12000;
                    request.ReadWriteTimeout = 20000;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (Stream input = response.GetResponseStream())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        CopyDownload(input, output, response.ContentLength, progress);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
                    if (ex is InvalidDataException || ex is UnauthorizedAccessException) throw;
                    if (attempt < 2) Thread.Sleep(700 * (attempt + 1));
                }
            }
            throw last;
        }

        // Accept the two release guide formats, not a 64-hex substring in an error response.
        private static string FirstHash(string text)
        {
            Match m = Regex.Match(text ?? "", @"\A\s*([0-9a-fA-F]{64})(?:[ \t]+\*?FrameForge\.exe)?[ \t\r\n]*\z",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
        }

        internal static bool IsHash(string text)
        {
            return text != null && Regex.IsMatch(text, @"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
        }

        // 1.7.4 and 1.7.4.0 are the same release. Never discard a nonzero revision,
        // and don't treat missing, prerelease, or malformed metadata as a valid binary.
        private static bool TryVersion(string text, out Version parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();
            if (text[0] == 'v' || text[0] == 'V') text = text.Substring(1);
            string[] parts = text.Split('.');
            if (parts.Length < 3 || parts.Length > 4) return false;
            var fields = new int[4];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out fields[i]) || fields[i] > 65535)
                    return false;
            parsed = new Version(fields[0], fields[1], fields[2], fields[3]);
            return true;
        }

        private static bool SameVersion(string left, string right)
        {
            Version a, b;
            return TryVersion(left, out a) && TryVersion(right, out b) && a.Equals(b);
        }

        internal static bool PackageMatches(string path, string tag, out string found)
        {
            found = "";
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
                Version assembly = AssemblyName.GetAssemblyName(path).Version;
                found = (info.FileVersion ?? "?") + " / " + (info.ProductVersion ?? "?")
                    + " / " + (assembly == null ? "?" : assembly.ToString());
                return assembly != null && SameVersion(assembly.ToString(), tag)
                    && SameVersion(info.FileVersion, tag) && SameVersion(info.ProductVersion, tag);
            }
            catch (Exception ex) { found = ex.Message; return false; }
        }

        internal static bool SelfTestVersion(out string note)
        {
            string path = typeof(UpdateCheck).Assembly.Location;
            string found;
            string hash = new string('a', 64);
            bool ok = SameVersion("1.7.4.0", "v1.7.4") && !SameVersion("1.7.4.1", "1.7.4.2")
                && !SameVersion("1.7.4.1", "1.7.4") && !SameVersion(null, "1.7.4")
                && !SameVersion("1.7.4.0-beta", "1.7.4")
                && PackageMatches(path, CurrentVersion, out found)
                && !PackageMatches(path, "1.7.4.99", out found)
                && FirstHash(hash + "  FrameForge.exe\r\n") == hash && FirstHash(hash + "\n") == hash
                && FirstHash("error " + hash).Length == 0;
            note = "four-component normalization, strict release SHA, verified assembly/file/product metadata";
            return ok;
        }

        private static bool SamePublisher(string exe, string file)
        {
            try
            {
                X509Certificate cur = X509Certificate.CreateFromSignedFile(exe);
                X509Certificate next = X509Certificate.CreateFromSignedFile(file);
                if (string.Equals(cur.GetCertHashString(), next.GetCertHashString(), StringComparison.OrdinalIgnoreCase))
                    return true;
                return string.Equals(cur.Issuer, next.Issuer, StringComparison.Ordinal)
                    && string.Equals(cur.Subject, next.Subject, StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Synchronous WebClient.DownloadFile does not raise DownloadProgressChanged.
        // Count actual bytes and notify the UI only when the percentage changes.
        private static void CopyDownload(Stream input, Stream output, long total, Action<int> progress)
        {
            const long maxSize = 128L * 1024 * 1024;
            if (total > maxSize || total == 0) throw new InvalidDataException(I18n.T("upd.err.asset"));
            byte[] buffer = new byte[65536];
            int n, sent = 0;
            long bytes = 0;
            var clock = Stopwatch.StartNew();
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (clock.ElapsedMilliseconds > 120000) throw new TimeoutException();
                bytes += n;
                if (bytes > maxSize || (total > 0 && bytes > total)) throw new InvalidDataException(I18n.T("upd.err.asset"));
                output.Write(buffer, 0, n);
                int percent = total > 0 ? (int)(bytes * 100 / total) : 0;
                if (progress != null && percent > sent)
                {
                    sent = percent;
                    try { progress(percent); } catch (Exception) { }
                }
            }
            if (bytes == 0 || (total > 0 && bytes != total)) throw new EndOfStreamException();
            if (progress != null && sent < 100) try { progress(100); } catch (Exception) { }
        }

        /// <summary>比较完整的数字版本；三段按末位 .0 标准化。</summary>
        public static int Compare(string left, string right)
        {
            Version a, b;
            if (!TryVersion(left, out a) || !TryVersion(right, out b)) return 0;
            return a.CompareTo(b);
        }

        private static string Get(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "FrameForge/" + CurrentVersion;
            req.Accept = "application/vnd.github+json";
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                int limit = url == Api ? 2 * 1024 * 1024 : 4096;
                var text = new StringBuilder();
                var part = new char[4096];
                int n;
                while ((n = sr.Read(part, 0, part.Length)) > 0)
                {
                    if (text.Length + n > limit) throw new InvalidDataException(I18n.T("upd.err.asset"));
                    text.Append(part, 0, n);
                }
                return text.ToString();
            }
        }

        private static void TryEnableTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch (Exception) { }
        }

        internal static bool SelfTestDownload(out string note)
        {
            note = "release assets by name/version, independent of order and metadata size";
            const string url = "https://github.com/" + Repo + "/releases/download/v1.7.5/FrameForge.exe";
            string json = "{\"tag_name\":\"v1.7.5\",\"assets\":[" +
                "{\"name\":\"FrameForge.exe\",\"browser_download_url\":\"" + url.Replace("1.7.5", "1.7.4") + "\"}," +
                "{\"name\":\"FrameForge.exe.sha256\",\"label\":\"" + new string('x', 2200) +
                "\",\"browser_download_url\":\"" + url + ".sha256\"}," +
                "{\"browser_download_url\":\"" + url + "\",\"name\":\"FrameForge.exe\"}]}";
            ReleaseInfo info = ParseRelease(json);
            if (info.Find("FrameForge.exe") != url || info.Find("FrameForge.exe.sha256") != url + ".sha256"
                || info.Find("missing") != "" || Compare(info.Tag, "1.7.4") <= 0) return false;
            note = "download progress, unknown size, truncation and oversized response";
            var data = new byte[180000];
            int last = 0, events = 0;
            bool increasing = true;
            using (var output = new MemoryStream())
            {
                CopyDownload(new MemoryStream(data), output, data.Length, delegate(int pct)
                { increasing &= pct > last && pct <= 100; last = pct; events++; });
                if (!increasing || events < 2 || events > 100 || last != 100 || output.Length != data.Length) return false;
            }
            last = 0;
            CopyDownload(new MemoryStream(data), Stream.Null, -1, delegate(int pct) { last = pct; });
            if (last != 100) return false;
            try { CopyDownload(new MemoryStream(data), Stream.Null, data.Length + 1, null); return false; }
            catch (EndOfStreamException) { }
            try { CopyDownload(new MemoryStream(data), Stream.Null, int.MaxValue, null); return false; }
            catch (InvalidDataException) { }
            note = "release asset lookup, progress, unknown size, truncated and oversized download";
            return true;
        }
    }
}
