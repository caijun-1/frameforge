using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace FrameForge.Sys
{
    // SCTL v2（system_design.md §3.2/§3.3/§4/§6）：统一系统改动事务日志。
    // 关键不变量：status 只是提示，唯一真相是"系统当前值与 old/new 的比较"。
    // 所有写操作统一走 SafeFile.WriteAllText；还原统一走 Reconcile 三分支对账。

    public enum TxState
    {
        PREPARED = 0,
        APPLYING = 1,
        COMMITTED = 2,
        REVERTING = 3
    }

    public enum ActionKind
    {
        PRIORITY_CLASS = 0,
        IDEAL_CPU = 1,
        AFFINITY_MASK = 2,
        IRQ_AFFINITY = 3,
        POWER_SCHEME = 4,
        TIMER_RESOLUTION = 5,
        REG_DWORD = 6,
        SUSPEND_PROCESS = 7,
        MEMORY_TRIM = 8,
        POWER_OVERLAY = 9,
        CPU_SETS = 10,
        THREAD_CPU = 11,
        ECO_QOS = 12
    }

    public enum ActionStatus
    {
        PENDING = 0,
        APPLIED_CONFIRMED = 1,
        FAILED = 2,
        REVERTED = 3,
        CONFLICT_SKIPPED = 4
    }

    public enum ValueKind
    {
        NONE = 0,
        DWORD = 1,
        QWORD = 2,
        BINARY = 3,
        STRING = 4,
        MULTI_SZ = 5
    }

    /// <summary>进程类动作的 guard。name 是 ProcessName（不含 .exe），用于 PID 复用检测。</summary>
    public class ProcessGuard
    {
        public int Pid = -1;
        public string Name = "";
        public int SessionId = -1;
        public long StartTime;   // A-5：PID 复用双校验，0 表示未记录
        public long ThreadStart;
        public int Tid = -1;     // IDEAL_CPU 专用：被引导的主线程 ID
    }

    /// <summary>事务里的一个可回滚动作。</summary>
    public class JournalAction
    {
        public string ActionId = "0";
        public ActionKind Kind = ActionKind.MEMORY_TRIM;
        public ActionStatus Status = ActionStatus.PENDING;
        public ProcessGuard Target;
        /// <summary>注册表/HKLM 全路径；非注册表类为空。</summary>
        public string Path = "";
        /// <summary>注册表值名；IRQ 动作在此放 "policy=..;hadPolicy=..;hadMask=.." 元信息。</summary>
        public string Name = "";
        public ValueKind KindOfValue = ValueKind.NONE;
        public string Old = "";
        public string New = "";
        public int NewClass = -1;
        public bool Existed;
        public bool CreatedKey;
        public bool RequiresLiveOwner;
        public bool Revertible = true;
        public bool Attempted = true;  // Legacy records have no separate preparation bit.
        public string AppliedUtc = "";
        public string VerifiedUtc = "";
        public string RevertedUtc = "";
        public string Note = "";
        /// <summary>该动作归属的引擎；仅全局资源动作使用。</summary>
        public OwnerKind Owner = OwnerKind.ONE_SHOT;
    }

    public class JournalHost
    {
        public int AppPid;
        public long AppStartUtc;
        public int SessionId;
        public string BootId = "";
        public bool IsAdmin;
        public string ExePath = "";
    }

    public class JournalGame
    {
        public int Pid = -1;
        public string Name = "";
        public int SessionId = -1;
    }

    /// <summary>一次"一键加速"事务的完整落盘结构（schemaVersion=2）。</summary>
    public class Transaction
    {
        public int SchemaVersion = 2;
        public int MigratedFrom;
        public string TxId = "";
        public TxState State = TxState.PREPARED;
        public OwnerKind Owner = OwnerKind.ONE_SHOT;
        public string CreatedUtc = "";
        public string UpdatedUtc = "";
        public JournalHost Host = new JournalHost();
        public JournalGame Game = new JournalGame();
        public ResourceOwnership Res = new ResourceOwnership();
        public readonly List<JournalAction> Actions = new List<JournalAction>();
        public string Checksum = "";
        internal bool JournalWriteFailed;
    }

    public class ReconcileContext
    {
        /// <summary>true = 同进程正常还原（BoostEngine.Restore）；false = 看门狗/启动自愈/--restore。</summary>
        public bool IsSameProcess;
        public bool IsAdmin;
        internal int ExpectedPid;
        internal long ExpectedStartUtc;
    }

    public class ReconcileReport
    {
        public int Reverted;
        public int Noop;
        public int Conflict;
        public int Failed;
        public int Unreadable;
        public int Deferred;
        /// <summary>未决项（FAILED + CONFLICT_SKIPPED）为 0 才允许删日志。</summary>
        public bool Clean { get { return Conflict == 0 && Failed == 0 && Unreadable == 0 && Deferred == 0; } }
    }

    public static partial class BoostJournal
    {
        private const string RecoveryMutexName = "Global\\FrameForge.Recovery";

        public static string FilePath
        {
            get { return FilePathFor(OwnerKind.ONE_SHOT); }
        }

        public static string FilePathFor(OwnerKind owner)
        {
            return Path.Combine(Settings.Dir, owner == OwnerKind.REALTIME ? "boost.realtime.journal" : "boost.journal");
        }

        public static bool Pending
        {
            get
            {
                return JournalPresent(OwnerKind.ONE_SHOT) || JournalPresent(OwnerKind.REALTIME);
            }
        }

        /// <summary>系统启动标识：TickCount 在同一开机周期内稳定可用（§3.2.1 bootId）。</summary>
        public static string CurrentBootId()
        {
            return Environment.TickCount.ToString(CultureInfo.InvariantCulture);
        }

        private static string NowUtc()
        {
            return DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        /// <summary>新建事务：立即捕获 host/game/resourceOwnership 快照。</summary>
        public static Transaction NewTransaction(OwnerKind owner, int gamePid, string gameName, int gameSid)
        {
            var tx = new Transaction();
            tx.TxId = Guid.NewGuid().ToString("N");
            tx.State = TxState.PREPARED;
            tx.Owner = owner;
            tx.CreatedUtc = NowUtc();
            tx.UpdatedUtc = tx.CreatedUtc;
            tx.Host.AppPid = Process.GetCurrentProcess().Id;
            tx.Host.SessionId = Process.GetCurrentProcess().SessionId;
            tx.Host.BootId = CurrentBootId();
            tx.Host.IsAdmin = MemEngine.IsAdmin;
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    tx.Host.AppStartUtc = p.StartTime.ToUniversalTime().Ticks;
                    tx.Host.ExePath = p.MainModule.FileName;
                }
            }
            catch { }
            tx.Game.Pid = gamePid;
            tx.Game.Name = gameName ?? "";
            tx.Game.SessionId = gameSid;
            tx.Res = SystemResourceArbiter.Instance.Snapshot();
            return tx;
        }

        public static JournalAction NewAction(Transaction tx, ActionKind kind, ProcessGuard target,
            string oldValue, string newValue)
        {
            var a = new JournalAction();
            a.ActionId = tx.Actions.Count.ToString(CultureInfo.InvariantCulture);
            a.Kind = kind;
            a.Target = target;
            a.Attempted = false;
            a.Old = oldValue ?? "";
            a.New = newValue ?? "";
            tx.Actions.Add(a);
            return a;
        }

        public static ProcessGuard MakeGuard(int pid, string name, int sid)
        {
            var g = new ProcessGuard();
            g.Pid = pid;
            g.Name = Sanitize(name ?? "");
            g.SessionId = sid;
            try
            {
                if (pid > 0)
                    using (Process p = Process.GetProcessById(pid)) g.StartTime = p.StartTime.Ticks;
            }
            catch { g.StartTime = 0; }
            return g;
        }

        // =================================================================
        //  落盘 / 解析
        // =================================================================

        /// <summary>v2 key=value 文本序列化。调用方在保存前把 state/updated 设好。</summary>
        public static string Serialize(Transaction tx)
        {
            if (tx == null) return "";
            tx.UpdatedUtc = NowUtc();
            var sb = new StringBuilder();
            sb.Append("v=2").Append('\n');
            sb.Append("tx=").Append(Sanitize(tx.TxId)).Append("|state=").Append(tx.State.ToString())
              .Append("|owner=").Append(tx.Owner.ToString())
              .Append("|created=").Append(Sanitize(tx.CreatedUtc))
              .Append("|updated=").Append(Sanitize(tx.UpdatedUtc)).Append('\n');
            sb.Append("host=").Append(tx.Host.AppPid.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(tx.Host.SessionId.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(Sanitize(tx.Host.BootId)).Append('|')
              .Append(tx.Host.IsAdmin ? "1" : "0").Append('|')
              .Append(Sanitize(tx.Host.ExePath)).Append('|').Append(tx.Host.AppStartUtc.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("game=").Append(tx.Game.Pid.ToString(CultureInfo.InvariantCulture)).Append('|')
              .Append(Sanitize(tx.Game.Name)).Append('|')
              .Append(tx.Game.SessionId.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (tx.MigratedFrom > 0) sb.Append("migrated=").Append(tx.MigratedFrom).Append('\n');
            sb.Append("res=pw:").Append(tx.Res.Power.ToString()).Append(",tm:").Append(tx.Res.Timer.ToString()).Append('\n');

            for (int i = 0; i < tx.Actions.Count; i++)
            {
                JournalAction a = tx.Actions[i];
                ProcessGuard g = a.Target ?? new ProcessGuard();
                bool hasPath = a.Kind == ActionKind.REG_DWORD || a.Kind == ActionKind.IRQ_AFFINITY;
                string f3 = hasPath ? a.Path : g.Pid.ToString(CultureInfo.InvariantCulture);
                string f4 = hasPath ? a.Name : g.Name;
                string f5 = hasPath ? (a.Existed ? "1" : "0") : g.SessionId.ToString(CultureInfo.InvariantCulture);
                sb.Append("a=").Append(a.ActionId).Append('|')
                  .Append(a.Kind.ToString()).Append('|')
                  .Append(a.Status.ToString()).Append('|')
                  .Append(Sanitize(f3)).Append('|')
                  .Append(Sanitize(f4)).Append('|')
                  .Append(Sanitize(f5)).Append('|')
                  .Append(Sanitize(a.Old)).Append('|')
                  .Append(Sanitize(a.New)).Append('|')
                  .Append(BuildFlags(a)).Append('|')
                  .Append(EncodeMeta(a)).Append('\n');
            }
            string body = sb.ToString();
            tx.Checksum = Fnv1a(body);
            // 日志放在便携目录,普通用户可改;FNV 只能防手滑不能防伪造。
            // 用管理员侧密钥再做一次 HMAC,阻止伪造事务在下次提权启动时被"还原"。
            // 两个摘要写在同一行(checksum:hmac),加载时共用同一份 body,避免重建偏差。
            byte[] key = MacKey();
            sb.Append("sum=").Append(tx.Checksum);
            if (key != null) sb.Append(':').Append(Hmac(key, body));
            sb.Append('\n');
            return sb.ToString();
        }

        /// <summary>零依赖 FNV-1a 32，返回 8 位小写十六进制。selftest 直接用它验往返。</summary>
        public static string Fnv1a(string text)
        {
            uint hash = 2166136261u;
            if (text == null) text = "";
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                // 高字节先入（UTF-16 低 8 位在前会与 ASCII 行为一致，这里按字节序显式处理）。
                hash ^= (uint)(c >> 8);
                hash *= 16777619u;
                hash ^= (uint)(c & 0xFF);
                hash *= 16777619u;
            }
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        private static byte[] macKey;
        private static bool macTried;
        public static bool HasUnverifiedJournal { get; private set; }
        // P1-2：密钥创建/读取必须串行，且用 CreateNew 原子发布，避免并发读到半成品。
        private static readonly object MacGate = new object();

        private static string MacKeyFile()
        {
            // Self-tests exercise key creation without touching the machine's live journal key.
            string dir = Settings.SelfTestDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FrameForge");
            return Path.Combine(dir, "journal.key");
        }

        /// <summary>读取密钥；文件不存在返回 null。长度不对不算有效密钥。</summary>
        private static byte[] ReadMacKey(string file)
        {
            if (!File.Exists(file)) return null;
            byte[] k = File.ReadAllBytes(file);
            return k.Length == 32 ? k : null;
        }

        /// <summary>
        /// 临时文件 + Move 原子发布；返回 false 表示目标已存在（其它实例抢先创建）。
        /// </summary>
        private static bool WriteMacKeyAtomic(string file, byte[] data)
        {
            if (File.Exists(file)) return false;
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                // Move 在目标已存在时抛 IOException：视为竞争失败，交给调用方读回。
                try { File.Move(tmp, file); }
                catch (IOException) { return false; }
                return true;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        /// <summary>
        /// 日志 HMAC 密钥:首次在 %ProgramData%\FrameForge 下生成(普通用户无写权限),
        /// 之后只读不改。拿不到时返回 null,退回纯 FNV 校验,不阻断自检与受限场景。
        /// P1-2：加锁 + 原子创建 + 回读校验；并发时后到者读回先到者的 key，绝不覆盖。
        /// </summary>
        private static byte[] MacKey()
        {
            lock (MacGate)
            {
                if (macTried) return macKey;
                macTried = true;
                try
                {
                    string file = MacKeyFile();
                    byte[] k = ReadMacKey(file);
                    if (k == null && File.Exists(file))
                    {
                        // 长度异常：隔离坏文件而不是直接覆盖，保留现场供排查。
                        try
                        {
                            string bad = file + ".bad." + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                            File.Move(file, bad);
                            Log.Write("journal key invalid, moved to " + Path.GetFileName(bad));
                        }
                        catch (Exception ex) { Log.Write("journal key invalid: " + ex.Message); }
                    }
                    if (k != null) { macKey = k; return macKey; }

                    byte[] rnd = new byte[32];
                    using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(rnd);
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    if (WriteMacKeyAtomic(file, rnd))
                    {
                        // 回读校验：写入后确认磁盘上就是这份密钥。
                        byte[] back = ReadMacKey(file);
                        if (back != null && MacEquals(Convert.ToBase64String(back), Convert.ToBase64String(rnd)))
                        {
                            macKey = rnd;
                            return macKey;
                        }
                        Log.Write("journal key verify failed after create");
                        macKey = null;
                        return macKey;
                    }

                    // 竞争失败：读回已存在的密钥（对方可能刚建好，允许短暂重试）。
                    for (int i = 0; i < 10 && k == null; i++)
                    {
                        k = ReadMacKey(file);
                        if (k == null) Thread.Sleep(30);
                    }
                    if (k != null) { macKey = k; return macKey; }
                    Log.Write("journal key race: neither created nor readable");
                    macKey = null;
                }
                catch (Exception ex) { Log.Write("journal key: " + ex.Message); macKey = null; }
                return macKey;
            }
        }

        private static string Hmac(byte[] key, string text)
        {
            using (var h = new HMACSHA256(key))
                return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")));
        }

        private static bool MacEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static Transaction Load() { return Load(OwnerKind.ONE_SHOT); }

        public static Transaction Load(OwnerKind owner)
        {
            JournalReadState ignored;
            return ReadCurrent(owner, out ignored);
        }

        // Read failures are not "nothing to recover". Leave the original bytes in place;
        // a new transaction may not erase the only available evidence.
        private static Transaction ReadCurrent(OwnerKind owner, out JournalReadState state)
        {
            state = JournalReadState.Unreadable;
            try
            {
                string text;
                try { text = File.ReadAllText(FilePathFor(owner), Encoding.UTF8); }
                catch (FileNotFoundException) { state = ArchivedOrMissing(owner); return null; }
                catch (DirectoryNotFoundException) { state = JournalReadState.Missing; return null; }

                string[] lines = text.Replace("\r\n", "\n").Split('\n');
                string version = "";
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("v=", StringComparison.Ordinal)) { version = lines[i].Substring(2).Trim(); break; }
                }
                Transaction tx;
                if (version.Length == 0 || version == "1")
                {
                    if (owner != OwnerKind.ONE_SHOT) throw new FormatException("legacy journal in wrong slot");
                    tx = ParseV1(lines);
                    // Stable identifier so the original legacy record can be compared again inside the lock.
                    using (SHA256 sha = SHA256.Create())
                        tx.TxId = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
                }
                else if (version == "2")
                {
                    int sumAt = -1;
                    for (int i = lines.Length - 1; i >= 0; i--)
                    {
                        if (lines[i].StartsWith("sum=", StringComparison.Ordinal)) { sumAt = i; break; }
                    }
                    if (sumAt < 0) throw new FormatException("missing checksum");
                    string sum = lines[sumAt].Substring(4).Trim();
                    int colon = sum.IndexOf(':');
                    if (colon <= 0) throw new FormatException("missing journal authentication");
                    string fnv = sum.Substring(0, colon);
                    var builder = new StringBuilder();
                    // Exclude the digest line and trailing empty line exactly as Serialize does.
                    for (int i = 0; i < lines.Length; i++)
                        if (i != sumAt && (i != lines.Length - 1 || lines[i].Length != 0))
                            builder.Append(lines[i]).Append('\n');
                    string body = builder.ToString();
                    if (!string.Equals(Fnv1a(body), fnv, StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("checksum mismatch");
                    byte[] key = MacKey();
                    if (key == null || !MacEquals(Hmac(key, body), sum.Substring(colon + 1)))
                        throw new FormatException("journal authentication not verified");
                    tx = ParseV2(lines);
                    tx.Checksum = fnv;
                }
                else throw new FormatException("unsupported journal version");

                if (tx.Owner != owner) throw new FormatException("journal owner does not match slot");
                state = JournalReadState.Ready;
                return tx;
            }
            catch (Exception ex)
            {
                HasUnverifiedJournal = true;
                Log.Warn("journal unreadable (" + owner + "), preserved: " + ex.Message);
                return null;
            }
        }

        private static Transaction ParseV2(string[] lines)
        {
            var tx = new Transaction();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || line.StartsWith("v=", StringComparison.Ordinal)
                    || line.StartsWith("sum=", StringComparison.Ordinal)) continue;

                if (line.StartsWith("tx=", StringComparison.Ordinal))
                {
                    string[] p = line.Split('|');
                    for (int k = 0; k < p.Length; k++)
                    {
                        if (p[k].StartsWith("tx=", StringComparison.Ordinal)) tx.TxId = p[k].Substring(3);
                        else if (p[k].StartsWith("state=", StringComparison.Ordinal))
                            tx.State = (TxState)Enum.Parse(typeof(TxState), p[k].Substring(6), true);
                        else if (p[k].StartsWith("owner=", StringComparison.Ordinal))
                            tx.Owner = ParseOwner(p[k].Substring(6));
                        else if (p[k].StartsWith("created=", StringComparison.Ordinal)) tx.CreatedUtc = p[k].Substring(8);
                        else if (p[k].StartsWith("updated=", StringComparison.Ordinal)) tx.UpdatedUtc = p[k].Substring(8);
                    }
                }
                else if (line.StartsWith("host=", StringComparison.Ordinal))
                {
                    string[] p = line.Substring(5).Split('|');
                    if (p.Length < 5) throw new FormatException("bad host line");
                    tx.Host.AppPid = Int(p[0]);
                    tx.Host.SessionId = Int(p[1]);
                    tx.Host.BootId = p[2];
                    tx.Host.IsAdmin = p[3] == "1";
                    tx.Host.ExePath = p[4];
                    if (p.Length > 5) long.TryParse(p[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out tx.Host.AppStartUtc);
                }
                else if (line.StartsWith("game=", StringComparison.Ordinal))
                {
                    string[] p = line.Substring(5).Split('|');
                    if (p.Length < 3) throw new FormatException("bad game line");
                    tx.Game.Pid = Int(p[0]);
                    tx.Game.Name = p[1];
                    tx.Game.SessionId = Int(p[2]);
                }
                else if (line.StartsWith("migrated=", StringComparison.Ordinal))
                {
                    tx.MigratedFrom = Int(line.Substring(9));
                }
                else if (line.StartsWith("res=", StringComparison.Ordinal))
                {
                    string body = line.Substring(4);
                    string[] p = body.Split(',');
                    for (int k = 0; k < p.Length; k++)
                    {
                        if (p[k].StartsWith("pw:", StringComparison.Ordinal)) tx.Res.Power = ParseOwner(p[k].Substring(3));
                        else if (p[k].StartsWith("tm:", StringComparison.Ordinal)) tx.Res.Timer = ParseOwner(p[k].Substring(3));
                    }
                }
                else if (line.StartsWith("a=", StringComparison.Ordinal))
                {
                    JournalAction a = ParseAction(line.Substring(2));
                    if (a != null)
                    {
                        // 早期 realtime v2 的 action 默认写成 ONE_SHOT，按事务 owner 兼容修正。
                        if (tx.Owner == OwnerKind.REALTIME) a.Owner = OwnerKind.REALTIME;
                        tx.Actions.Add(a);
                    }
                }
            }
            if (tx.TxId.Length == 0 || tx.Actions.Count == 0) throw new FormatException("empty transaction");
            return tx;
        }

        private static JournalAction ParseAction(string body)
        {
            string[] p = body.Split('|');
            if (p.Length < 9) throw new FormatException("bad action line");
            var a = new JournalAction();
            a.ActionId = p[0];
            a.Kind = (ActionKind)Enum.Parse(typeof(ActionKind), p[1], true);
            a.Status = (ActionStatus)Enum.Parse(typeof(ActionStatus), p[2], true);
            a.Old = p[6];
            a.New = p[7];
            if (p.Length > 9) DecodeMeta(a, p[9]);

            bool hasPath = a.Kind == ActionKind.REG_DWORD || a.Kind == ActionKind.IRQ_AFFINITY;
            if (hasPath)
            {
                // 兼容早期 v2 错写的 0|path|name 布局；新格式为 path|name|existed。
                if (p[3] == "0" && p[4].Length > 0)
                {
                    a.Path = p[4];
                    a.Name = p[5];
                }
                else
                {
                    a.Path = p[3];
                    a.Name = p[4];
                }
                // Existed 以 flags 的 ex 为准，兼容上述两种布局。
            }
            else
            {
                var g = new ProcessGuard();
                g.Pid = Int(p[3]);
                g.Name = p[4];
                g.SessionId = Int(p[5]);
                a.Target = g;
            }
            ApplyFlags(a, p[8]);
            return a;
        }

        /// <summary>v1 → v2 内存迁移：只构造 POWER_SCHEME + REG_DWORD，不虚构其它 7 类。</summary>
        private static Transaction ParseV1(string[] lines)
        {
            var tx = new Transaction();
            tx.SchemaVersion = 2;
            tx.MigratedFrom = 1;
            tx.State = TxState.COMMITTED;
            tx.Owner = OwnerKind.ONE_SHOT;
            tx.CreatedUtc = NowUtc();
            tx.UpdatedUtc = tx.CreatedUtc;
            // Legacy files never recorded their host process identity.

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.StartsWith("game=", StringComparison.Ordinal))
                {
                    string[] p = line.Substring(5).Split('|');
                    if (p.Length >= 2)
                    {
                        tx.Game.Pid = Int(p[0]);
                        tx.Game.Name = p[1];
                        if (p.Length >= 3) tx.Game.SessionId = Int(p[2]);
                    }
                }
                else if (line.StartsWith("scheme=", StringComparison.Ordinal))
                {
                    string guid = line.Substring(7).Trim();
                    if (guid.Length > 0)
                    {
                        JournalAction a = NewAction(tx, ActionKind.POWER_SCHEME, new ProcessGuard(), guid,
                            BoostEngine.SchemeHigh);
                        a.Status = ActionStatus.APPLIED_CONFIRMED;
                        a.Attempted = true;
                        a.Owner = OwnerKind.ONE_SHOT;
                        a.AppliedUtc = tx.CreatedUtc;
                    }
                }
                else if (line.StartsWith("reg=", StringComparison.Ordinal))
                {
                    string[] p = line.Substring(4).Split('|');
                    if (p.Length < 4) continue;
                    int expected;
                    if (!BoostEngine.JournalDvrExpected(p[0], p[1], out expected))
                        throw new FormatException("unrecognized legacy registry setting");
                    JournalAction a = NewAction(tx, ActionKind.REG_DWORD, new ProcessGuard(),
                        Base64Int(Int(p[3])), Base64Int(expected));
                    a.Path = p[0];
                    a.Name = p[1];
                    a.Existed = p[2] == "1";
                    a.KindOfValue = ValueKind.DWORD;
                    a.Status = ActionStatus.APPLIED_CONFIRMED;
                    a.Attempted = true;
                    a.AppliedUtc = tx.CreatedUtc;
                    // v1 没有"写入值"记录：old==new 表示只按 current==new 分支还原到原 DWORD。
                }
            }
            if (tx.Actions.Count == 0) throw new FormatException("empty v1 journal");
            return tx;
        }

        /// <summary>Test cleanup is separately guarded and cannot clear any production journal.</summary>
        internal static void Clear(OwnerKind owner = OwnerKind.ONE_SHOT)
        {
            if (Settings.SelfTestDir == null) throw new InvalidOperationException("journal fixture cleanup only");
            File.Delete(FilePathFor(owner));
        }

        public static ReconcileReport Reconcile(Transaction tx, ReconcileContext ctx)
        {
            var report = new ReconcileReport();
            if (tx == null || ctx == null) return report;
            if (!WithJournalLock(delegate
            {
                JournalReadState state;
                Transaction current = ReadCurrent(tx.Owner, out state);
                if (state == JournalReadState.Unreadable) { report.Unreadable++; return false; }
                if (!SameTransaction(tx, current)) { report.Deferred++; return false; }
                if (!CanReconcile(current, ctx)) { report.Deferred++; return false; }
                // Re-read under the same lock used by all writers. Never act on an earlier in-memory copy.
                DoReconcile(current, ctx, report);
                return true;
            }) && report.Clean)
                report.Failed++;
            return report;
        }

        private static void DoReconcile(Transaction tx, ReconcileContext ctx, ReconcileReport report)
        {
            if (tx.State == TxState.PREPARED)
            {
                if (!ClearCurrent(tx)) report.Failed++;
                return;
            }
            tx.State = TxState.REVERTING;
            // 逆 actionId 还原（后进先出）。
            for (int i = tx.Actions.Count - 1; i >= 0; i--)
            {
                JournalAction a = tx.Actions[i];
                if (a.Status == ActionStatus.REVERTED || !a.Attempted) continue;
                try
                {
                    ReconcileOne(a, tx, ctx, report);
                }
                catch (Exception ex)
                {
                    a.Status = ActionStatus.FAILED;
                    a.Note = Sanitize(ex.Message);
                    report.Failed++;
                    Log.Write("reconcile " + a.Kind + ": " + ex.Message);
                }
            }
            tx.UpdatedUtc = NowUtc();
            if (report.Clean)
            {
                // The current identifier was verified under the journal lock, which is still held.
                if (!ClearCurrent(tx)) report.Failed++;
            }
            else
            {
                // 保留 journal 下次续做：CONFLICT_SKIPPED/FAILED 项下次会被重试。
                if (!SaveCurrent(tx)) report.Failed++;
                Log.Write("reconcile incomplete: reverted=" + report.Reverted + " noop=" + report.Noop
                    + " conflict=" + report.Conflict + " failed=" + report.Failed);
            }
        }

        private static void ReconcileOne(JournalAction a, Transaction tx, ReconcileContext ctx,
            ReconcileReport report)
        {
            if (!a.Revertible)
            {
                Noop(a, report, "non-revertible: " + a.Kind);
                return;
            }
            switch (a.Kind)
            {
                case ActionKind.PRIORITY_CLASS:
                    ReconcilePriority(a, ctx, report);
                    return;
                case ActionKind.IDEAL_CPU:
                    ReconcileIdeal(a, ctx, report);
                    return;
                case ActionKind.AFFINITY_MASK:
                    ReconcileAffinity(a, report);
                    return;
                case ActionKind.THREAD_CPU:
                    ReconcileThreadCpu(a, report);
                    return;
                case ActionKind.ECO_QOS:
                    ReconcileEco(a, report);
                    return;
                case ActionKind.CPU_SETS:
                    ReconcileCpuSets(a, report);
                    return;
                case ActionKind.IRQ_AFFINITY:
                    ReconcileIrq(a, ctx, report);
                    return;
                case ActionKind.POWER_SCHEME:
                    ReconcilePower(a, tx, ctx, report);
                    return;
                case ActionKind.POWER_OVERLAY:
                    ReconcilePowerOverlay(a, report);
                    return;
                case ActionKind.TIMER_RESOLUTION:
                    ReconcileTimer(a, ctx, report);
                    return;
                case ActionKind.REG_DWORD:
                    ReconcileReg(a, report);
                    return;
                case ActionKind.SUSPEND_PROCESS:
                    ReconcileSuspend(a, report);
                    return;
                default:
                    // MEMORY_TRIM 物理不可逆，仅审计标记。
                    a.Status = ActionStatus.REVERTED;
                    a.RevertedUtc = NowUtc();
                    a.Note = "audit-only: memory trim is not revertible";
                    report.Noop++;
                    return;
            }
        }

        private static void ReconcilePriority(JournalAction a, ReconcileContext ctx, ReconcileReport report)
        {
            ProcessGuard g = a.Target;
            IntPtr h = OpenGuard(g, Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) { OpenFailed(a, report); return; }
            try
            {
                uint cur = Native.GetPriorityClass(h);
                uint oldValue = (uint)UInt(a.Old, (uint)Native.NORMAL_PRIORITY_CLASS);
                uint newValue = (uint)UInt(a.New, (uint)Native.HIGH_PRIORITY_CLASS);
                if (cur == oldValue) { Noop(a, report, "current==old"); return; }
                if (cur != newValue)
                {
                    Conflict(a, report, "current priority changed by other party");
                    return;
                }
                if (!Native.SetPriorityClass(h, oldValue))
                {
                    a.Status = ActionStatus.FAILED;
                    a.Note = "setpriority failed";
                    report.Failed++;
                    return;
                }
                Done(a, report);
            }
            finally { Native.CloseHandle(h); }
        }

        private static void ReconcileIdeal(JournalAction a, ReconcileContext ctx, ReconcileReport report)
        {
            // IdealProcessor 存在游戏线程上，FrameForge 退出并不会自动清除；崩溃恢复同样要还原。
            ProcessGuard g = a.Target;
            IntPtr h = OpenGuard(g, Native.PROCESS_QUERY_LIMITED_INFORMATION);
            if (h == IntPtr.Zero) { OpenFailed(a, report); return; }
            Native.CloseHandle(h);

            int tid = g.Tid > 0 ? g.Tid : BoostEngine.MainThreadIdFor(g.Pid);
            if (tid <= 0) { Fail(a, report, "ideal target thread unavailable"); return; }
            IntPtr thread = Native.OpenThread(Native.THREAD_SET_INFORMATION, false, tid);
            if (thread == IntPtr.Zero) { Fail(a, report, "ideal thread access denied"); return; }
            try
            {
                uint oldValue = UInt(a.Old, Native.MAXIMUM_PROCESSORS);
                uint newValue = UInt(a.New, Native.MAXIMUM_PROCESSORS);
                // 返回值是修改前的 ideal，借此取得 current；随后必须按三分支写回正确值。
                uint current = Native.SetThreadIdealProcessor(thread, Native.MAXIMUM_PROCESSORS);
                if (current == 0xFFFFFFFF) { Fail(a, report, "ideal probe refused"); return; }
                if (current == oldValue)
                {
                    if (oldValue == Native.MAXIMUM_PROCESSORS
                        || Native.SetThreadIdealProcessor(thread, oldValue) != 0xFFFFFFFF)
                        Done(a, report);
                    else Fail(a, report, "ideal old restore refused");
                    return;
                }
                if (current == newValue)
                {
                    if (Native.SetThreadIdealProcessor(thread, oldValue) != 0xFFFFFFFF) Done(a, report);
                    else Fail(a, report, "ideal restore refused");
                    return;
                }

                // 第三方在加速后又改了 ideal：立即复原探测前的值并保留冲突。
                if (Native.SetThreadIdealProcessor(thread, current) == 0xFFFFFFFF)
                    Fail(a, report, "ideal probe rollback failed");
                else Conflict(a, report, "ideal changed by other party");
            }
            finally { Native.CloseHandle(thread); }
        }

        private static void ReconcileAffinity(JournalAction a, ReconcileReport report)
        {
            ProcessGuard g = a.Target;
            IntPtr h = OpenGuard(g, Native.PROCESS_SET_INFORMATION | Native.PROCESS_QUERY_INFORMATION);
            if (h == IntPtr.Zero) { OpenFailed(a, report); return; }
            try
            {
                IntPtr pm, sm;
                if (!Native.GetProcessAffinityMask(h, out pm, out sm))
                { Conflict(a, report, "affinity unreadable"); return; }
                long cur = pm.ToInt64();
                long oldValue = Hex(a.Old);
                long newValue = Hex(a.New);
                if (cur == oldValue) { Noop(a, report, "current==old"); return; }
                if (cur != newValue) { Conflict(a, report, "current affinity changed"); return; }
                if (!Native.SetProcessAffinityMask(h, new IntPtr(oldValue)))
                { a.Status = ActionStatus.FAILED; a.Note = "setaffinity failed"; report.Failed++; return; }
                Done(a, report);
            }
            finally { Native.CloseHandle(h); }
        }

        private static void ReconcileIrq(JournalAction a, ReconcileContext ctx, ReconcileReport report)
        {
            // HKLM 中断项需与写入时同完整性级别；非提权启动一律跳过并告警。
            if (!ctx.IsAdmin) { Conflict(a, report, "admin required for HKLM IRQ restore"); return; }
            if (a.Path.Length == 0) { Noop(a, report, "no registry path"); return; }

            byte[] oldMask = FromBase64(a.Old);
            byte[] newMask = FromBase64(a.New);
            int policy = -1;
            bool hadPolicy = false, hadMask = false;
            string[] meta = a.Name.Split(';');
            for (int i = 0; i < meta.Length; i++)
            {
                if (meta[i].StartsWith("policy=", StringComparison.Ordinal))
                { policy = Int(meta[i].Substring(7)); hadPolicy = policy >= 0; }
                else if (meta[i].StartsWith("hadMask=", StringComparison.Ordinal)) hadMask = meta[i].Substring(8) == "1";
            }

            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(a.Path, true))
                {
                    if (k == null)
                    {
                        if (a.CreatedKey) { Noop(a, report, "created key already gone"); return; }
                        Conflict(a, report, "IRQ key missing");
                        return;
                    }
                    byte[] cur = k.GetValue("AssignmentSetOverride") as byte[];
                    object policyObj = k.GetValue("DevicePolicy", null);
                    bool hasPolicy = policyObj != null;
                    int curPolicy = hasPolicy ? Convert.ToInt32(policyObj, CultureInfo.InvariantCulture) : -1;

                    bool oldPolicyMatches = hadPolicy ? hasPolicy && curPolicy == policy : !hasPolicy;
                    bool oldMaskMatches = hadMask ? cur != null && SameBytes(cur, oldMask) : cur == null;
                    if (oldPolicyMatches && oldMaskMatches) { Noop(a, report, "current==old"); return; }

                    // A crash can happen between the two writes. Compare each value to
                    // our old/new pair; only a value attributable to this transaction is restored.
                    bool maskStillOurs = cur != null && SameBytes(cur, newMask);
                    bool policyStillOurs = hasPolicy && curPolicy == 4;
                    if ((!oldMaskMatches && !maskStillOurs) || (!oldPolicyMatches && !policyStillOurs))
                    { Conflict(a, report, "IRQ settings changed by other party"); return; }
                    if (!oldMaskMatches)
                    {
                        if (hadMask) k.SetValue("AssignmentSetOverride", oldMask, RegistryValueKind.Binary);
                        else k.DeleteValue("AssignmentSetOverride", false);
                    }
                    if (!oldPolicyMatches)
                    {
                        if (hadPolicy) k.SetValue("DevicePolicy", policy, RegistryValueKind.DWord);
                        else k.DeleteValue("DevicePolicy", false);
                    }
                }
                if (a.CreatedKey)
                {
                    try
                    {
                        bool empty;
                        using (RegistryKey k = Registry.LocalMachine.OpenSubKey(a.Path, false))
                            empty = k != null && k.ValueCount == 0 && k.SubKeyCount == 0;
                        if (empty) Registry.LocalMachine.DeleteSubKey(a.Path, false);
                    }
                    catch { }
                }
                Done(a, report);
            }
            catch (Exception ex)
            {
                a.Status = ActionStatus.FAILED;
                a.Note = Sanitize(ex.Message);
                report.Failed++;
            }
        }

        private static void ReconcilePower(JournalAction a, Transaction tx, ReconcileContext ctx,
            ReconcileReport report)
        {
            // 仲裁者仍有 live holder（同进程内另一引擎还在用）：绝不改回去。
            // 跨进程看门狗/启动时仲裁状态为空，此检查天然不影响崩溃恢复。
            OwnerKind live = SystemResourceArbiter.Instance.CurrentHolder(ResourceKind.PowerScheme);
            if (live != OwnerKind.NONE)
            { Noop(a, report, "power still held by live owner " + live); return; }
            // 单一恢复权：只有 holder 是自己（或无人持有）时才还原，避免双引擎互覆。
            if (ctx.IsSameProcess && tx.Res.Power != OwnerKind.NONE && tx.Res.Power != a.Owner)
            { Noop(a, report, "power held by " + tx.Res.Power); return; }
            string cur = BoostEngine.ActiveSchemeGuid();
            if (cur.Length == 0) { Conflict(a, report, "power scheme unreadable"); return; }
            if (string.Equals(cur, a.Old, StringComparison.OrdinalIgnoreCase))
            { Noop(a, report, "current==old"); return; }
            if (!string.Equals(cur, a.New, StringComparison.OrdinalIgnoreCase))
            { Noop(a, report, "power scheme changed externally; kept current choice"); return; }
            Guid original;
            if (!Guid.TryParse(a.Old, out original) || !BoostEngine.SetScheme(a.Old)
                || !string.Equals(BoostEngine.ActiveSchemeGuid(), a.Old, StringComparison.OrdinalIgnoreCase))
            { a.Status = ActionStatus.FAILED; a.Note = "SetScheme failed"; report.Failed++; return; }
            Done(a, report);
        }

        private static void ReconcileTimer(JournalAction a, ReconcileContext ctx, ReconcileReport report)
        {
            // timeBeginPeriod 是进程级资源：崩溃由 OS 清理，正常停止由 Arbiter 的最后持有者 End。
            // 对账仅凭 holder==NONE 无法判断是否已 End，绝不能在这里再次调用 timeEndPeriod。
            if (!ctx.IsSameProcess) { Noop(a, report, "cross-process: timer auto-released by OS"); return; }
            if (SystemResourceArbiter.Instance.CurrentHolder(ResourceKind.TimerResolution) != OwnerKind.NONE)
            { Noop(a, report, "timer still held by live owner"); return; }
            Noop(a, report, "timer already released by arbiter or not applied");
        }

        private static void ReconcileReg(JournalAction a, ReconcileReport report)
        {
            if (a.Path.Length == 0 || a.Name.Length == 0) { Conflict(a, report, "no registry target"); return; }
            if (Settings.SelfTestDir == null)
            {
                int expected;
                if (!BoostEngine.JournalDvrExpected(a.Path, a.Name, out expected) || expected != FromBase64Int(a.New))
                { Conflict(a, report, "registry action is not a known DVR setting"); return; }
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(a.Path, true))
            {
                object current = k == null ? null : k.GetValue(a.Name, null);
                RegistryValueKind? kind = current == null ? (RegistryValueKind?)null : k.GetValueKind(a.Name);
                RestoreDecision choice = CompareDvr(current, kind, a.Existed, FromBase64Int(a.Old), FromBase64Int(a.New));
                if (choice == RestoreDecision.Already) { Noop(a, report, "current matches original"); return; }
                if (choice == RestoreDecision.Preserve)
                {
                    // A value changed by the user is not ours to restore later.
                    Noop(a, report, "DVR setting changed externally; kept current value");
                    return;
                }
                if (a.Existed) k.SetValue(a.Name, FromBase64Int(a.Old), RegistryValueKind.DWord);
                else k.DeleteValue(a.Name, false);
                Done(a, report);
            }
        }

        private static void ReconcileSuspend(JournalAction a, ReconcileReport report)
        {
            // §3.3：不输血游戏存活门控。进程存活且 name 匹配就 resume。
            if (a.Status == ActionStatus.FAILED)
            { Noop(a, report, "suspend operation did not succeed"); return; }
            ProcessGuard g = a.Target;
            IntPtr h = OpenGuard(g, Native.PROCESS_SUSPEND_RESUME);
            if (h == IntPtr.Zero) { OpenFailed(a, report); return; }
            try
            {
                int st = Native.NtResumeProcess(h);
                if (st == 0) Done(a, report);
                else { a.Status = ActionStatus.FAILED; a.Note = "NtResumeProcess=" + st; report.Failed++; }
            }
            finally { Native.CloseHandle(h); }
        }

        /// <summary>快速路径已经完成不可逆状态切换时，先标记再对账，避免重复 End/Restore。</summary>
        public static void MarkReverted(Transaction tx, ActionKind kind)
        {
            if (tx == null) return;
            string now = NowUtc();
            for (int i = 0; i < tx.Actions.Count; i++)
            {
                JournalAction a = tx.Actions[i];
                if (a.Kind != kind || a.Status == ActionStatus.REVERTED) continue;
                a.Status = ActionStatus.REVERTED;
                a.RevertedUtc = now;
            }
        }

        private static void Done(JournalAction a, ReconcileReport report)
        {
            a.Status = ActionStatus.REVERTED;
            a.RevertedUtc = NowUtc();
            report.Reverted++;
        }

        private static void Noop(JournalAction a, ReconcileReport report, string note)
        {
            a.Status = ActionStatus.REVERTED;
            a.RevertedUtc = NowUtc();
            a.Note = Sanitize(note);
            report.Noop++;
        }

        private static void Fail(JournalAction a, ReconcileReport report, string note)
        {
            a.Status = ActionStatus.FAILED;
            a.Note = Sanitize(note);
            report.Failed++;
            Log.Write("reconcile failed " + a.Kind + ": " + note);
        }

        private static void Conflict(JournalAction a, ReconcileReport report, string note)
        {
            a.Status = ActionStatus.CONFLICT_SKIPPED;
            a.Note = Sanitize(note);
            report.Conflict++;
            Log.Write("reconcile conflict " + a.Kind + ": " + note);
        }

        private static IntPtr OpenGuard(ProcessGuard g, uint access)
        {
            if (g == null || g.Pid <= 0) return IntPtr.Zero;
            string actual = Native.ProcessName(g.Pid);
            if (actual.Length == 0 || !string.Equals(actual, g.Name, StringComparison.OrdinalIgnoreCase))
                return IntPtr.Zero;
            if (g.StartTime <= 0) return IntPtr.Zero;
            try
            {
                using (Process p = Process.GetProcessById(g.Pid))
                {
                    if (p.StartTime.Ticks != g.StartTime) return IntPtr.Zero;
                }
            }
            catch { return IntPtr.Zero; }
            if (g.SessionId >= 0)
            {
                try
                {
                    using (Process p = Process.GetProcessById(g.Pid))
                    {
                        if (p.SessionId != g.SessionId) return IntPtr.Zero;
                    }
                }
                catch { return IntPtr.Zero; }
            }
            IntPtr handle = Native.OpenProcess(access | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, g.Pid);
            if (handle != IntPtr.Zero && !BoostNativeState.MatchesHandle(handle, g))
            {
                Native.CloseHandle(handle);
                handle = IntPtr.Zero;
            }
            return handle;
        }

        /// <summary>OpenProcess 失败不能直接等同于进程退出；权限拒绝必须保留日志等待重试。</summary>
        private static void OpenFailed(JournalAction a, ReconcileReport report)
        {
            ProcessGuard g = a.Target;
            bool alive = false;
            if (g == null || g.Pid <= 0) { Fail(a, report, "missing process identity"); return; }
            try
            {
                using (Process p = Process.GetProcessById(g.Pid))
                {
                    alive = true;
                    try
                    {
                        if (!string.Equals(p.ProcessName, g.Name, StringComparison.OrdinalIgnoreCase)) alive = false;
                        if (alive && g.SessionId >= 0 && p.SessionId != g.SessionId) alive = false;
                        if (alive && g.StartTime > 0 && p.StartTime.Ticks != g.StartTime) alive = false;
                    }
                    catch
                    {
                        // 进程对象存在，但属性被权限/保护机制挡住：按仍存活处理。
                        alive = true;
                    }
                }
            }
            catch (ArgumentException) { alive = false; }
            catch { alive = true; }

            if (alive && g.StartTime <= 0) Conflict(a, report, "missing start time; cannot verify pid");
            else if (alive) Fail(a, report, "target exists but cannot be opened");
            else Noop(a, report, "target gone or pid reused");
        }

        public static bool RecoverBeforeNew(OwnerKind owner)
        {
            JournalReadState state, other;
            ReadCurrent(owner == OwnerKind.REALTIME ? OwnerKind.ONE_SHOT : OwnerKind.REALTIME, out other);
            if (other == JournalReadState.Unreadable) return false;
            Transaction tx = ReadCurrent(owner, out state);
            if (state == JournalReadState.Missing) return true;
            if (tx == null) return false;
            // Current and later processes must not take over a live transaction.
            var ctx = new ReconcileContext { IsAdmin = MemEngine.IsAdmin };
            return Reconcile(tx, ctx).Clean;
        }

        public static int RecoverStale() { return RecoverStale(new ReconcileReport()); }
        public static int RecoverStale(ReconcileReport total) { return RecoverStale(total, 0, 0); }

        internal static int RecoverStale(ReconcileReport total, int expectedPid, long expectedStartUtc)
        {
            if (total == null) total = new ReconcileReport();
            OwnerKind[] owners = { OwnerKind.ONE_SHOT, OwnerKind.REALTIME };
            int count = 0;
            for (int i = 0; i < owners.Length; i++)
            {
                JournalReadState state;
                Transaction tx = ReadCurrent(owners[i], out state);
                if (state == JournalReadState.Unreadable) { total.Unreadable++; continue; }
                if (tx == null) continue;
                var ctx = new ReconcileContext
                {
                    IsAdmin = MemEngine.IsAdmin, ExpectedPid = expectedPid, ExpectedStartUtc = expectedStartUtc
                };
                ReconcileReport report = Reconcile(tx, ctx);
                count += report.Reverted;
                total.Reverted += report.Reverted;
                total.Noop += report.Noop;
                total.Conflict += report.Conflict;
                total.Failed += report.Failed;
                total.Unreadable += report.Unreadable;
                total.Deferred += report.Deferred;
            }
            return count;
        }

        /// <summary>--restore 命令行入口：与启动自愈共用同一 Reconcile。</summary>
        public static int RestoreAll()
        {
            return RecoverStale();
        }

        public static int RestoreAll(ReconcileReport total)
        {
            return RecoverStale(total);
        }

        // =================================================================
        //  编码 / 解析辅助
        // =================================================================

        private static string BuildFlags(JournalAction a)
        {
            var sb = new StringBuilder();
            sb.Append("ex:").Append(a.Existed ? '1' : '0')
              .Append(";ck:").Append(a.CreatedKey ? '1' : '0')
              .Append(";live:").Append(a.RequiresLiveOwner ? '1' : '0')
              .Append(";rev:").Append(a.Revertible ? '1' : '0')
              .Append(";try:").Append(a.Attempted ? '1' : '0')
              .Append(";vk:").Append(a.KindOfValue.ToString())
              .Append(";cl:").Append(a.NewClass.ToString(CultureInfo.InvariantCulture))
              .Append(";ow:").Append(a.Owner.ToString())
              .Append(";st:").Append((a.Target == null ? 0 : a.Target.StartTime).ToString(CultureInfo.InvariantCulture))
              .Append(";tid:").Append((a.Target == null ? -1 : a.Target.Tid).ToString(CultureInfo.InvariantCulture))
              .Append(";ts:").Append((a.Target == null ? 0 : a.Target.ThreadStart).ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static void ApplyFlags(JournalAction a, string flags)
        {
            string[] p = (flags ?? "").Split(';');
            for (int i = 0; i < p.Length; i++)
            {
                string[] kv = p[i].Split(new char[] { ':' }, 2);
                if (kv.Length < 2) continue;
                switch (kv[0])
                {
                    case "ex": a.Existed = kv[1] == "1"; break;
                    case "ck": a.CreatedKey = kv[1] == "1"; break;
                    case "live": a.RequiresLiveOwner = kv[1] == "1"; break;
                    case "rev": a.Revertible = kv[1] == "1"; break;
                    case "try": a.Attempted = kv[1] == "1"; break;
                    case "vk": a.KindOfValue = (ValueKind)Enum.Parse(typeof(ValueKind), kv[1], true); break;
                    case "cl": a.NewClass = Int(kv[1]); break;
                    case "ow": a.Owner = ParseOwner(kv[1]); break;
                    case "st": if (a.Target != null) a.Target.StartTime = long.Parse(kv[1], CultureInfo.InvariantCulture); break;
                    case "tid": if (a.Target != null) a.Target.Tid = Int(kv[1]); break;
                    case "ts": if (a.Target != null) long.TryParse(kv[1], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out a.Target.ThreadStart); break;
                }
            }
        }

        private static string EncodeMeta(JournalAction a)
        {
            var sb = new StringBuilder();
            sb.Append("note=").Append(a.Note ?? "")
              .Append("&applied=").Append(a.AppliedUtc ?? "")
              .Append("&verified=").Append(a.VerifiedUtc ?? "")
              .Append("&reverted=").Append(a.RevertedUtc ?? "");
            byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
            return Convert.ToBase64String(bytes).Replace('=', '_');
        }

        private static void DecodeMeta(JournalAction a, string meta)
        {
            if (meta.Length == 0) return;
            try
            {
                string s = meta.Replace('_', '=');
                string text = Encoding.UTF8.GetString(Convert.FromBase64String(s));
                string[] p = text.Split('&');
                for (int i = 0; i < p.Length; i++)
                {
                    int eq = p[i].IndexOf('=');
                    if (eq < 0) continue;
                    string key = p[i].Substring(0, eq);
                    string val = p[i].Substring(eq + 1);
                    if (key == "note") a.Note = val;
                    else if (key == "applied") a.AppliedUtc = val;
                    else if (key == "verified") a.VerifiedUtc = val;
                    else if (key == "reverted") a.RevertedUtc = val;
                }
            }
            catch { }
        }

        private static OwnerKind ParseOwner(string s)
        {
            try { return (OwnerKind)Enum.Parse(typeof(OwnerKind), s, true); }
            catch { return OwnerKind.NONE; }
        }

        private static string Sanitize(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '|' || c == '\r' || c == '\n' || c == '\0') sb.Append('_');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static int Int(string s)
        {
            int v;
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            return v;
        }

        private static uint UInt(string s, uint def)
        {
            uint v;
            if (uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            return def;
        }

        private static long Hex(string s)
        {
            long v;
            if (long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return v;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            return 0;
        }

        /// <summary>把 int 原值编码成 4 字节 base64（与 §3.2.2 的 base64 约定一致）。</summary>
        public static string Base64Int(int value)
        {
            byte[] b = new byte[4];
            b[0] = (byte)value;
            b[1] = (byte)(value >> 8);
            b[2] = (byte)(value >> 16);
            b[3] = (byte)(value >> 24);
            return Convert.ToBase64String(b).Replace('=', '_');
        }

        private static int FromBase64Int(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            try
            {
                byte[] b = Convert.FromBase64String(s.Replace('_', '='));
                if (b.Length < 4) return 0;
                return (int)((uint)b[0] | ((uint)b[1] << 8) | ((uint)b[2] << 16) | ((uint)b[3] << 24));
            }
            catch { return 0; }
        }

        /// <summary>把二进制原值编码成 base64（IRQ mask / REG 二进制）。</summary>
        public static string Base64(byte[] bytes)
        {
            if (bytes == null) return "";
            return Convert.ToBase64String(bytes).Replace('=', '_');
        }

        private static byte[] FromBase64(string s)
        {
            if (string.IsNullOrEmpty(s)) return new byte[0];
            try { return Convert.FromBase64String(s.Replace('_', '=')); }
            catch { return new byte[0]; }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null) a = new byte[0];
            if (b == null) b = new byte[0];
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // IRQ 元信息编码：写入时由 BoostEngine 调用，存进 action.Name（不含 |）。
        public static string EncodeIrqMeta(int oldPolicy, bool hadPolicy, bool hadMask)
        {
            return "policy=" + oldPolicy.ToString(CultureInfo.InvariantCulture)
                + ";hadPolicy=" + (hadPolicy ? "1" : "0")
                + ";hadMask=" + (hadMask ? "1" : "0");
        }
    }
}
