using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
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

        /// <summary>
        /// 先问 API;API 被墙/解析失败时,改看发布页的 302 跳转推断 tag,
        /// 再按命名规则拼出资产地址。两条链路互不依赖,避免一条不通就完全不能更新。
        /// </summary>
        private static bool Resolve()
        {
            string json = "";
            string apiError = "";
            for (int i = 0; i < 3 && json.Length == 0; i++)
            {
                try { json = Get(Api); }
                catch (Exception ex)
                {
                    apiError = ex.Message;
                    Thread.Sleep(500 * (i + 1));
                }
            }

            string tag = json.Length > 0 ? Fix(Field(json, "tag_name")).Trim() : "";
            if (tag.Length > 0)
            {
                string url = Fix(Field(json, "html_url"));
                lock (Gate)
                {
                    latestTag = tag.TrimStart('v', 'V');
                    latestUrl = url.Length > 0 ? url : FallbackUrl;
                    exeUrl = Asset(json, "FrameForge.exe");
                    shaUrl = Asset(json, "FrameForge.exe.sha256");
                }
                return Compare(LatestTag, CurrentVersion) > 0;
            }

            string htmlTag = LatestTagFromRedirect();
            if (htmlTag.Length == 0)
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
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { }
            }
            catch (WebException we)
            {
                HttpWebResponse resp = we.Response as HttpWebResponse;
                if (resp == null) return "";
                if ((int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400)
                {
                    string loc = resp.Headers["Location"] ?? "";
                    int i = loc.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
                    if (i >= 0) return loc.Substring(i + "/releases/tag/".Length).Trim('/');
                }
            }
            catch (Exception) { }
            return "";
        }

        public static void OpenDownloadPage()
        {
            string url = LatestUrl;
            if (string.IsNullOrEmpty(url)) url = FallbackUrl;
            try { Process.Start(url); }
            catch (Exception ex) { Log.Write("open update page failed: " + ex.Message); }
        }

        /// <summary>
        /// 下载新版 exe,用发布里的 .sha256 校验,再交给一个等待本进程退出的脚本替换并重启。
        /// 返回空字符串表示脚本已启动;否则返回给用户看的原因。必须在后台线程调用。
        /// </summary>
        public static string DownloadAndInstall(Action<int> progress)
        {
            // 随机文件名:固定的 %TEMP%\FrameForge.update.exe 可被本地程序预放置/替换。
            string tmp = Path.Combine(Path.GetTempPath(),
                "FrameForge.update." + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                string currentExeUrl;
                string currentShaUrl;
                lock (Gate)
                {
                    currentExeUrl = exeUrl;
                    currentShaUrl = shaUrl;
                }
                if (currentExeUrl.Length == 0) return I18n.T("upd.err.asset");
                if (currentShaUrl.Length == 0) return I18n.T("upd.err.sha");
                if (!Trusted(currentExeUrl) || !Trusted(currentShaUrl)) return I18n.T("upd.err.url");

                TryEnableTls12();
                string want = FirstHash(Get(currentShaUrl));
                if (want.Length != 64) return I18n.T("upd.err.sha");

                if (progress != null) progress(0);
                DownloadFile(currentExeUrl, tmp, progress);

                if (!string.Equals(HashFile(tmp), want, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tmp); } catch (Exception) { }
                    return I18n.T("upd.err.hash");
                }

                // 属性页的版本必须真的换新；历史上出现过界面 1.7.0、文件属性仍 1.6.5 的包。
                string fileVer = "";
                try { fileVer = FileVersionInfo.GetVersionInfo(tmp).FileVersion ?? ""; } catch (Exception) { }
                if (fileVer.Length > 0 && !SameVersion(fileVer, LatestTag))
                {
                    try { File.Delete(tmp); } catch (Exception) { }
                    return I18n.T("upd.err.ver", fileVer);
                }

                string err;
                return LaunchInstaller(tmp, want, out err) ? "" : err;
            }
            catch (Exception ex)
            {
                Log.Write("update install failed: " + ex.Message);
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                return ex.Message;
            }
        }

        /// <summary>只信任 GitHub 的 https 地址,避免被改过的更新地址骗去下别的程序。</summary>
        private static bool Trusted(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttps) return false;
            return string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        private static void DownloadFile(string url, string path, Action<int> progress)
        {
            Exception last = null;
            // 国内到 GitHub 的连接经常在握手阶段断,单次失败不代表地址失效,重试三次。
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (var wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "FrameForge/" + CurrentVersion);
                        if (progress != null)
                            wc.DownloadProgressChanged += delegate(object sender, DownloadProgressChangedEventArgs e)
                            {
                                try { progress(e.ProgressPercentage); }
                                catch (Exception) { }
                            };
                        wc.DownloadFile(new Uri(url), path);
                    }
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
                    if (attempt < 2) Thread.Sleep(700 * (attempt + 1));
                }
            }
            throw last;
        }

        /// <summary>安装目录必须可写,否则脚本会静默复制失败、重启旧版。</summary>
        private static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".ff_write_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception) { return false; }
        }

        private static string HashFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
                return Hex(sha.ComputeHash(fs));
        }

        private static string Hex(byte[] data)
        {
            var sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++)
                sb.Append(data[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>校验文件里既有纯 hash,也有「hash  文件名」两种写法,取前 64 位十六进制。</summary>
        private static string FirstHash(string text)
        {
            Match m = Regex.Match(text ?? "", "[0-9a-fA-F]{64}");
            return m.Success ? m.Value.ToLowerInvariant() : "";
        }

        /// <summary>只比前三段,兼容 1.7.0 与文件属性里的 1.7.0.0。</summary>
        private static bool SameVersion(string fileVer, string tag)
        {
            string a = VersionKey(fileVer), b = VersionKey(tag);
            return a.Length > 0 && b.Length > 0 && a == b;
        }

        private static string VersionKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim().TrimStart('v', 'V');
            string[] parts = s.Split('.');
            string r = "";
            for (int i = 0; i < parts.Length && i < 3; i++)
            {
                int n;
                if (!int.TryParse(parts[i], out n)) return "";
                if (i > 0) r += ".";
                r += n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return r;
        }

        /// <summary>写一个临时脚本:等本进程退出 -> 覆盖 exe -> 启动新版,失败时保留旧版。</summary>
        private static bool LaunchInstaller(string file, string wantHash, out string error)
        {
            error = "";
            try
            {
                // 校验完成到脚本真正复制之间还有一个窗口:启动前再算一次哈希。
                if (!string.Equals(HashFile(file), wantHash, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(file); } catch (Exception) { }
                    error = I18n.T("upd.err.hash");
                    return false;
                }

                int pid = Process.GetCurrentProcess().Id;
                string exe = Native.ProcessPath(pid);
                if (exe.Length == 0) exe = Process.GetCurrentProcess().MainModule.FileName;
                string exeDir = Path.GetDirectoryName(exe);
                if (exeDir.Length > 0 && !CanWrite(exeDir))
                {
                    try { File.Delete(file); } catch (Exception) { }
                    error = I18n.T("upd.err.perm");
                    return false;
                }
                // 如果当前程序本身是签名发布的,新包也必须通过同样的签名链与同发布者校验。
                // 未签名构建(本地 csc 编译)不做此要求,否则自更新会被自己拦住。
                if (FpsEngine.HasTrustedSignature(exe))
                {
                    if (!FpsEngine.HasTrustedSignature(file) || !SamePublisher(exe, file))
                    {
                        try { File.Delete(file); } catch (Exception) { }
                        error = I18n.T("err.sign");
                        return false;
                    }
                }
                string script = Path.Combine(Path.GetTempPath(),
                    "frameforge_update_" + Guid.NewGuid().ToString("N") + ".cmd");

                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("setlocal enableextensions");
                sb.AppendLine("for /l %%i in (1,1,150) do (");
                sb.AppendLine("  tasklist /fi \"PID eq " + pid + "\" 2>nul | find \"" + pid + "\" >nul");
                sb.AppendLine("  if errorlevel 1 goto copy");
                sb.AppendLine("  ping -n 2 127.0.0.1 >nul");
                sb.AppendLine(")");
                sb.AppendLine(":copy");
                sb.AppendLine("for /l %%i in (1,1,30) do (");
                sb.AppendLine("  copy /y \"" + file + "\" \"" + exe + "\" >nul 2>&1");
                sb.AppendLine("  if not errorlevel 1 goto run");
                sb.AppendLine("  ping -n 2 127.0.0.1 >nul");
                sb.AppendLine(")");
                sb.AppendLine(":run");
                sb.AppendLine("start \"\" \"" + exe + "\"");
                sb.AppendLine("del \"%~f0\"");
                using (var fs = new FileStream(script, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var sw = new StreamWriter(fs, Encoding.Default))
                    sw.Write(sb.ToString());

                var psi = new ProcessStartInfo(Native.System32("cmd.exe"), "/c \"\"" + script + "\"\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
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

        /// <summary>在 releases JSON 里找某个资产名的下载地址。</summary>
        private static string Asset(string json, string name)
        {
            Match m = Regex.Match(json,
                "\"name\"\\s*:\\s*\"" + Regex.Escape(name) +
                "\"[\\s\\S]{0,2000}?\"browser_download_url\"\\s*:\\s*\"([^\"]+)\"");
            return m.Success ? Fix(m.Groups[1].Value) : "";
        }

        /// <summary>比较 a.b.c 形式的主版本号,a 更大返回正数。</summary>
        public static int Compare(string a, string b)
        {
            string[] x = (a ?? "").Split('.');
            string[] y = (b ?? "").Split('.');
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                int xi = i < x.Length ? Num(x[i]) : 0;
                int yi = i < y.Length ? Num(y[i]) : 0;
                if (xi != yi) return xi > yi ? 1 : -1;
            }
            return 0;
        }

        private static int Num(string s)
        {
            int v;
            return int.TryParse(s.Trim(), out v) ? v : 0;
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
                return sr.ReadToEnd();
        }

        private static void TryEnableTls12()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            }
            catch (Exception) { }
        }

        private static string Field(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        /// <summary>还原 JSON 里最常见的转义。</summary>
        private static string Fix(string s)
        {
            return s.Replace("\\/", "/").Replace("\\\"", "\"").Replace("\\n", " ");
        }
    }
}