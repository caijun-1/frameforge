using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FrameForge.Sys
{
    // 已选游戏的身份以规范化安装路径为准。不用 Win64、Project 等共享目录名，
    // 也不把运行时 PID 缺少可验证路径解释成“所有同名程序”。
    internal static class GameIdentity
    {
        internal static string FullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string s = path.Trim().Replace('/', '\\');
                if (!(s.StartsWith(@"\\", StringComparison.Ordinal) || (s.Length > 2 && s[1] == ':' && s[2] == '\\'))) return "";
                if (s.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
                    s = s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + s.Substring(8) : s.Substring(4);
                if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "";
                return Path.GetFullPath(s).ToLowerInvariant();
            }
            catch { return ""; }
        }

        internal static string FileStem(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            try
            {
                string s = Path.GetFileName(value.Trim().Replace('/', '\\'));
                if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
                return s.ToLowerInvariant();
            }
            catch { return ""; }
        }

        internal static string Key(string path)
        {
            string full = FullPath(path);
            if (full.Length == 0) return "";
            using (SHA256 sha = SHA256.Create())
            {
                byte[] chars = sha.ComputeHash(Encoding.UTF8.GetBytes(full));
                // 只生成安全 INI 节名：大小写归一化、方括号等合法路径字符不会破坏存档。
                return "path:" + BitConverter.ToString(chars).Replace("-", "").ToLowerInvariant();
            }
        }

        internal sealed class Index
        {
            private readonly Dictionary<string, InstalledGame> paths =
                new Dictionary<string, InstalledGame>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, InstalledGame> names =
                new Dictionary<string, InstalledGame>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, List<InstalledGame>> roots =
                new Dictionary<string, List<InstalledGame>>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> legacy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal int Count { get { return paths.Count + legacy.Count; } }

            internal Index(InstalledGame[] games)
            {
                if (games == null) return;
                foreach (InstalledGame g in games)
                {
                    if (g == null) continue;
                    string entry = FullPath(g.ExePath);
                    string name = FileStem(g.ProcName);
                    if (entry.Length == 0)
                    {
                        if (name.Length > 0) legacy.Add(name);
                        continue;
                    }
                    if (paths.ContainsKey(entry)) continue;
                    paths[entry] = g;
                    if (names.ContainsKey(name)) names[name] = null;
                    else names[name] = g;
                    string root = GameDb.InferGameRoot(entry);
                    if (root.Length == 0) continue;
                    List<InstalledGame> group;
                    if (!roots.TryGetValue(root, out group)) roots[root] = group = new List<InstalledGame>();
                    group.Add(g);
                }
            }

            internal bool LegacyName(string proc) { return legacy.Contains(FileStem(proc)); }

            internal InstalledGame Find(string path)
            {
                string full = FullPath(path);
                if (full.Length == 0) return null;
                InstalledGame direct;
                if (paths.TryGetValue(full, out direct)) return direct;
                if (roots.Count == 0) return null;
                string proc = FileStem(full);
                bool shipping = IsShipping(proc);
                string parent = Path.GetDirectoryName(full);
                while (!string.IsNullOrEmpty(parent))
                {
                    List<InstalledGame> group;
                    if (roots.TryGetValue(parent, out group))
                    {
                        InstalledGame found = null;
                        foreach (InstalledGame g in group)
                        {
                            // 同名的另一个位置不能通过根目录兜底。
                            if (FileStem(g.ProcName) == proc || (!shipping && !Platform(g.Source))) continue;
                            if (found != null) return null;
                            found = g;
                        }
                        if (found != null) return found;
                    }
                    parent = Path.GetDirectoryName(parent);
                }
                return null;
            }

            internal string PinPath(string pin)
            {
                string path = FullPath(pin);
                if (path.Length > 0) return path;
                InstalledGame g;
                return names.TryGetValue(FileStem(pin), out g) && g != null ? FullPath(g.ExePath) : "";
            }

            internal bool MatchPin(string pin, string path)
            {
                string candidate = FullPath(path), chosen = PinPath(pin);
                if (candidate.Length == 0 || chosen.Length == 0) return false;
                if (candidate == chosen) return true;
                InstalledGame match = Find(candidate);
                return match != null && FullPath(match.ExePath) == chosen;
            }
        }

        internal static InstalledGame Registered(string path, InstalledGame[] games)
        {
            string full = FullPath(path);
            if (full.Length == 0 || games == null) return null;
            foreach (InstalledGame g in games)
                if (g != null && FullPath(g.ExePath) == full) return g;
            return new Index(games).Find(full);
        }

        private static bool Platform(string v)
        {
            return v == "steam" || v == "epic" || v == "gog" || v == "xbox" || v == "hoyoplay"
                || v == "riot" || v == "battlenet" || v == "ea" || v == "ubisoft" || v == "wegame";
        }

        private static bool IsShipping(string s)
        {
            return s.EndsWith("-win64-shipping", StringComparison.Ordinal)
                || s.EndsWith("-win32-shipping", StringComparison.Ordinal)
                || s.EndsWith("-wingdk-shipping", StringComparison.Ordinal);
        }

        internal static InstalledGame UniqueNamed(string name, InstalledGame[] games)
        {
            if (games == null) return null;
            string stem = FileStem(name);
            if (stem.Length == 0) return null;
            InstalledGame found = null;
            string path = "";
            foreach (InstalledGame game in games)
            {
                if (game == null || stem != FileStem(game.ProcName)) continue;
                string candidate = FullPath(game.ExePath);
                if (candidate.Length == 0) continue;
                if (found != null && candidate != path) return null;
                path = candidate;
                found = game;
            }
            return found;
        }

        internal static bool SameRegistered(InstalledGame first, InstalledGame second)
        {
            if (first == null || second == null) return false;
            string a = FullPath(first.ExePath);
            return a.Length > 0 && a == FullPath(second.ExePath);
        }

        internal static bool MatchPin(string pin, string name, string path, InstalledGame[] games)
        {
            string candidate = FullPath(path);
            if (candidate.Length == 0 || string.IsNullOrWhiteSpace(pin)) return false;
            string lockPath = FullPath(pin);
            if (lockPath.Length == 0)
            {
                // 旧版仅保存进程名：仅能从用户游戏库唯一确定安装位置时继续使用。
                InstalledGame unique = UniqueNamed(pin, games);
                if (unique == null) return false;
                lockPath = FullPath(unique.ExePath);
            }
            if (candidate == lockPath) return true;
            InstalledGame g = Registered(candidate, games);
            return g != null && FullPath(g.ExePath) == lockPath;
        }

        internal static bool SelfTest(out string note)
        {
            const string a = @"X:\Fixture\Aurora\Project\Binaries\Win64\Client-Win64-Shipping.exe";
            const string b = @"Y:\Fixture\Borealis\Project\Binaries\Win64\Client-Win64-Shipping.exe";
            var aurora = new InstalledGame { ExePath = a, Name = "Aurora", Source = "manual" };
            var borealis = new InstalledGame { ExePath = b, Name = "Borealis", Source = "manual" };
            InstalledGame[] both = { aurora, borealis };
            string proc = aurora.ProcName;
            var store = new ProfileStore();
            var old = new GameProfile { Name = ProfileStore.CompositeKey(proc, a), DisplayName = aurora.Name, OverlayMode = 0 };
            var pa = new GameProfile { Name = Key(a), OverlayMode = 1 };
            var pb = new GameProfile { Name = Key(b), OverlayMode = 0 };
            store.All.Add(old);
            bool ok = pa.Name != pb.Name && Registered(a, both) == aurora && Registered(b, both) == borealis
                && Key(a) == Key(a.ToUpperInvariant().Replace('\\', '/'))
                && !MatchPin(a, proc, b, both) && MatchPin(a, proc, a, both)
                && !MatchPin(proc, proc, a, both) && MatchPin(proc, proc, a, new [] { aurora })
                && !MatchPin(a, proc, @"Z:\Unrelated\Client-Win64-Shipping.exe", both)
                && !MatchPin(a, proc, "", both)
                && store.FindForGame(proc, a, aurora.Name, new [] { aurora }) == old
                && store.FindForGame(proc, a, aurora.Name, both) == null;
            store.All.Add(pa);
            store.All.Add(pb);
            ok &= store.FindForGame(proc, a, aurora.Name, both) == pa
                && store.FindForGame(proc, b, borealis.Name, both) == pb
                && store.FindForGame(proc, @"Z:\Unrelated\Client-Win64-Shipping.exe", "", both) == null;
            var index = new Index(both);
            ok &= index.MatchPin(a, a) && !index.MatchPin(a, b) && !index.MatchPin(proc, a)
                && new Index(new [] { aurora }).MatchPin(proc, a)
                && new Index(new [] { aurora }).Find(b) == null;
            note = "same executable / shared Project folder isolated by installation path; legacy lookup only when unique";
            return ok;
        }
    }
}
