using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Threading;
using System.Xml;
using Microsoft.Win32;

namespace FrameForge.Sys
{
    internal enum AutostartState { Unknown, Off, On, Repair, Conflict }

    internal sealed class AutostartResult
    {
        internal readonly AutostartState State;
        internal readonly string Detail;
        internal readonly bool HasEntry, Failed;

        internal AutostartResult(AutostartState state, string detail, bool hasEntry = false, bool failed = false)
        { State = state; Detail = detail ?? ""; HasEntry = hasEntry; Failed = failed; }

        internal AutostartResult WithDetail(string detail)
        { return new AutostartResult(State, detail, HasEntry, true); }
    }

    internal interface IAutostartBackend
    {
        AutostartResult Read();
        void Change(bool on);
    }

    /// <summary>One writer, last intent wins. The switch reflects a readback, not an intended state.</summary>
    internal sealed class AutostartWorker
    {
        private readonly object gate = new object();
        private readonly IAutostartBackend backend;
        private readonly Action<Action> dispatch;
        private readonly Action completed;
        private bool running, queued, latestChange;
        private bool? pending;
        private int ticket;
        private AutostartResult latest = new AutostartResult(AutostartState.Unknown, "");

        internal AutostartWorker(IAutostartBackend backend, Action<Action> dispatch, Action completed)
        { this.backend = backend; this.dispatch = dispatch; this.completed = completed; }

        internal bool Busy { get { lock (gate) return running; } }
        internal AutostartResult Latest { get { lock (gate) return latest; } }
        internal bool LatestChange { get { lock (gate) return latestChange; } }

        internal void Enqueue(bool? change)
        {
            lock (gate)
            {
                // Never let a refresh supersede a write. Every write already ends with readback.
                if (!change.HasValue && running) return;
                if (change.HasValue) pending = change;
                ticket++;
                queued = true;
                if (running) return;
                running = true;
            }
            dispatch(Work);
        }

        private void Work()
        {
            while (true)
            {
                int current;
                bool? want;
                lock (gate) { current = ticket; want = pending; pending = null; queued = false; }
                string error = "";
                try { if (want.HasValue) backend.Change(want.Value); }
                catch (Exception ex) { error = ex.Message; }
                AutostartResult observed;
                try { observed = backend.Read(); }
                catch (Exception ex) { observed = new AutostartResult(AutostartState.Unknown, ex.Message); }
                if (error.Length != 0) observed = observed.WithDetail(error);
                else if (want.HasValue && observed.State != (want.Value ? AutostartState.On : AutostartState.Off))
                    observed = observed.WithDetail(I18n.T("set.autostart.verify") + " " + observed.Detail);
                lock (gate)
                {
                    if (queued || ticket != current) continue;
                    latest = observed;
                    latestChange = want.HasValue;
                    running = false;
                }
                completed();
                return;
            }
        }

        internal static bool SelfTest()
        {
            var backend = new FakeAutostartBackend();
            Action job = null;
            int completions = 0, jobs = 0;
            var worker = new AutostartWorker(backend, delegate(Action a) { jobs++; job = a; }, delegate { completions++; });
            worker.Enqueue(true);
            backend.WhenOn = delegate { worker.Enqueue(false); worker.Enqueue(null); };
            job();
            if (jobs != 1 || completions != 1 || worker.Busy || backend.Calls != 2 || worker.Latest.State != AutostartState.Off)
                return false;
            backend.WhenOn = null;
            worker.Enqueue(true); job();
            backend.Refuse = true;
            worker.Enqueue(false); job();
            if (worker.Latest.State != AutostartState.On || worker.Latest.Detail != "fake delete refused") return false;
            return WindowsAutostart.SelfTest();
        }

        private sealed class FakeAutostartBackend : IAutostartBackend
        {
            internal bool On, Refuse;
            internal int Calls;
            internal Action WhenOn;
            public AutostartResult Read() { return new AutostartResult(On ? AutostartState.On : AutostartState.Off, "", On); }
            public void Change(bool on)
            {
                Calls++;
                if (Refuse) throw new IOException("fake delete refused");
                if (on && WhenOn != null) WhenOn();
                On = on;
            }
        }
    }

    internal sealed class WindowsAutostart : IAutostartBackend
    {
        private const string TaskName = "FrameForge";
        private const string LegacyRun = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        private readonly string exe;

        internal WindowsAutostart(string exe) { this.exe = Canonical(exe); }

        private sealed class Registration
        {
            internal bool Exists, Owned, Correct;
            internal string Target = "";
        }

        private static string Canonical(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                return Path.IsPathRooted(expanded) ? Path.GetFullPath(expanded) : "";
            }
            catch { return ""; }
        }

        private bool KnownExecutable(string path)
        {
            return path.Length > 0 && (string.Equals(exe, path, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(path), "FrameForge.exe", StringComparison.OrdinalIgnoreCase));
        }

        private static string AccountSid(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            try
            {
                if (name.StartsWith("S-", StringComparison.OrdinalIgnoreCase)) return new SecurityIdentifier(name).Value;
                return ((SecurityIdentifier)new NTAccount(name).Translate(typeof(SecurityIdentifier))).Value;
            }
            catch { return ""; }
        }

        private static string CurrentSid()
        { using (var user = WindowsIdentity.GetCurrent()) return user.User.Value; }

        private Registration Parse(string xml, string sid, Func<string, string> resolve)
        {
            var r = new Registration { Exists = true };
            var doc = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536 };
            using (var input = new StringReader(xml))
            using (var reader = XmlReader.Create(input, settings)) doc.Load(reader);
            var ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("t", TaskNamespace);
            Func<string, string> str = delegate(string path) {
                var node = doc.SelectSingleNode(path, ns);
                return node == null ? "" : node.InnerText.Trim();
            };
            const string root = "/t:Task";
            const string action = root + "/t:Actions/t:Exec";
            const string principal = root + "/t:Principals/t:Principal";
            const string trigger = root + "/t:Triggers/t:LogonTrigger";
            r.Target = Canonical(str(action + "/t:Command"));
            string args = str(action + "/t:Arguments");
            r.Owned = KnownExecutable(r.Target) && args == "--minimized"
                && doc.SelectNodes(root + "/t:Actions/*", ns).Count == 1
                && string.Equals(resolve(str(principal + "/t:UserId")), sid, StringComparison.OrdinalIgnoreCase);
            r.Correct = r.Owned && string.Equals(r.Target, exe, StringComparison.OrdinalIgnoreCase)
                && doc.SelectNodes(trigger, ns).Count == 1 && doc.SelectNodes(root + "/t:Triggers/*", ns).Count == 1
                && string.Equals(resolve(str(trigger + "/t:UserId")), sid, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(str(trigger + "/t:Enabled"), "false", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(str(root + "/t:Settings/t:Enabled"), "false", StringComparison.OrdinalIgnoreCase)
                && str(principal + "/t:RunLevel") == "HighestAvailable" && str(principal + "/t:LogonType") == "InteractiveToken"
                && str(root + "/t:Settings/t:DisallowStartIfOnBatteries") == "false"
                && str(root + "/t:Settings/t:StopIfGoingOnBatteries") == "false"
                && str(root + "/t:Settings/t:ExecutionTimeLimit") == "PT0S";
            return r;
        }

        private string LegacyTarget(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            value = value.Trim();
            int end = value.Length > 0 && value[0] == '"' ? value.IndexOf('"', 1) : -1;
            if (end <= 1 || value.Substring(end + 1).Trim() != "--minimized") return "";
            string path = Canonical(value.Substring(1, end - 1));
            return KnownExecutable(path) ? path : "";
        }

        private static string ReadLegacy(RegistryKey run)
        { return run == null ? "" : Convert.ToString(run.GetValue(TaskName, "", RegistryValueOptions.DoNotExpandEnvironmentNames)); }

        private static object OpenService()
        {
            Type type = Type.GetTypeFromProgID("Schedule.Service", true);
            object service = Activator.CreateInstance(type);
            try { ((dynamic)service).Connect(); return service; }
            catch { Release(service); throw; }
        }

        private Registration ReadTask(object folder, string sid)
        {
            dynamic root = folder;
            object task;
            try { task = (object)root.GetTask(TaskName); }
            catch (COMException ex)
            {
                if (unchecked((uint)ex.ErrorCode) == 0x80070002) return new Registration();
                throw;
            }
            try
            {
                dynamic registered = task;
                var result = Parse((string)registered.Xml, sid, AccountSid);
                if (!(bool)registered.Enabled) result.Correct = false;
                return result;
            }
            finally { Release(task); }
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
        }

        public AutostartResult Read()
        {
            object service = OpenService();
            object folder = null;
            try
            {
                folder = (object)((dynamic)service).GetFolder(@"\");
                Registration task = ReadTask(folder, CurrentSid());
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(LegacyRun))
                {
                    string raw = ReadLegacy(run);
                    string old = LegacyTarget(raw);
                    if ((task.Exists && !task.Owned) || (raw.Length > 0 && old.Length == 0))
                        return new AutostartResult(AutostartState.Conflict, "");
                    if (task.Correct && old.Length == 0) return new AutostartResult(AutostartState.On, exe, true);
                    if (task.Exists || old.Length > 0) return new AutostartResult(AutostartState.Repair,
                        task.Target.Length != 0 && !task.Correct ? task.Target : old, true);
                    return new AutostartResult(AutostartState.Off, "");
                }
            }
            finally { Release(folder); Release(service); }
        }

        public void Change(bool on)
        {
            if (exe.Length == 0) throw new InvalidOperationException(I18n.T("set.autostart.verify"));
            object service = OpenService();
            object folder = null, registered = null;
            try
            {
                folder = (object)((dynamic)service).GetFolder(@"\");
                dynamic root = folder;
                string sid = CurrentSid();
                Registration task = ReadTask(folder, sid);
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(LegacyRun, true))
                {
                    string raw = ReadLegacy(run);
                    if ((task.Exists && !task.Owned) || (raw.Length > 0 && LegacyTarget(raw).Length == 0))
                        throw new InvalidOperationException(I18n.T("set.autostart.conflict"));
                    if (on && !task.Correct)
                    {
                        const int TaskCreate = 2, TaskUpdate = 4, TaskInteractiveToken = 3;
                        registered = (object)root.RegisterTask(TaskName, TaskXml(sid),
                            task.Exists ? TaskUpdate : TaskCreate, sid, null, TaskInteractiveToken, null);
                    }
                    else if (!on && task.Exists) root.DeleteTask(TaskName, 0);
                    if (raw.Length > 0)
                    {
                        if (!string.Equals(raw, ReadLegacy(run), StringComparison.Ordinal))
                            throw new IOException(I18n.T("set.autostart.verify"));
                        run.DeleteValue(TaskName, false);
                    }
                }
            }
            finally { Release(registered); Release(folder); Release(service); }
        }

        private string TaskXml(string sid)
        {
            string path = SecurityElement.Escape(exe);
            return "<Task version=\"1.2\" xmlns=\"" + TaskNamespace + "\">"
                + "<RegistrationInfo><Description>FrameForge tray startup</Description></RegistrationInfo>"
                + "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + "</UserId></LogonTrigger></Triggers>"
                + "<Principals><Principal id=\"User\"><UserId>" + sid
                + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>"
                + "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<Enabled>true</Enabled><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings><Actions Context=\"User\">"
                + "<Exec><Command>" + path + "</Command><Arguments>--minimized</Arguments><WorkingDirectory>"
                + SecurityElement.Escape(Path.GetDirectoryName(exe)) + "</WorkingDirectory></Exec></Actions></Task>";
        }

        internal static bool SelfTest()
        {
            const string sid = "S-1-5-21-1-2-3-1001";
            var example = new WindowsAutostart(@"C:\Sample & tools\FrameForge.exe");
            string xml = example.TaskXml(sid);
            Func<string, string> identity = delegate(string name) { return name; };
            Registration current = example.Parse(xml, sid, identity);
            Registration moved = example.Parse(xml.Replace("Sample &amp; tools", "Old"), sid, identity);
            Registration foreign = example.Parse(xml.Replace("FrameForge.exe", "Other.exe"), sid, identity);
            Registration otherUser = example.Parse(xml, "S-1-1-0", identity);
            Registration disabled = example.Parse(xml.Replace("<Enabled>true", "<Enabled>false"), sid, identity);
            return current.Owned && current.Correct && moved.Owned && !moved.Correct
                && !foreign.Owned && !otherUser.Owned && disabled.Owned && !disabled.Correct
                && example.LegacyTarget("\"C:\\Old\\FrameForge.exe\" --minimized").Length != 0
                && example.LegacyTarget("\"C:\\Old\\Other.exe\" --minimized").Length == 0;
        }
    }
}
