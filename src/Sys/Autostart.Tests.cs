using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Xml;

namespace FrameForge.Sys
{
    internal sealed partial class WindowsAutostart
    {
        // Exercise the same dynamic calls as Schedule.Service, without touching real startup entries.
        private sealed class TestTaskFolder
        {
            public string Xml { get; set; }
            public bool Enabled { get; set; }
            internal Exception LookupError;
            internal bool IgnoreWrite;
            internal int Creates, Updates, Deletes;

            public object GetTask(string name)
            {
                if (name != TaskName) throw new ArgumentException(name);
                if (LookupError != null) throw LookupError;
                if (Xml == null) throw new FileNotFoundException();
                return this;
            }

            public object RegisterTask(string name, string xml, int flags, string user, object password, int logon, object sddl)
            {
                if (name != TaskName || flags != (Xml == null ? 2 : 4) || password != null ||
                    user != TestSid || logon != 3 || sddl != null) throw new ArgumentException("registration flags");
                if (flags == 2) Creates++; else Updates++;
                if (!IgnoreWrite) { Xml = xml; Enabled = true; }
                return this;
            }

            public void DeleteTask(string name, int flags)
            {
                if (name != TaskName || flags != 0 || Xml == null) throw new ArgumentException("delete flags");
                Deletes++;
                if (!IgnoreWrite) Xml = null;
            }
        }

        private const string TestSid = "S-1-5-21-1-2-3-1001";

        // Exercise the real .NET Framework COM mapping even on a PC that already has FrameForge.
        // TASK_VALIDATE_ONLY asks the service to check XML without registering a task.
        internal static bool? SelfTestScheduler(out string note)
        {
            object service = null, folder = null, validation = null;
            try
            {
                var backend = new WindowsAutostart(typeof(WindowsAutostart).Assembly.Location);
                string sid = CurrentSid();
                string name = "FrameForge.Check." + Guid.NewGuid().ToString("N");
                service = OpenService();
                folder = ((dynamic)service).GetFolder(@"\");
                note = "missing task should read as Off";
                if (backend.ReadTask(folder, sid, name).Exists) return false;
                const int ValidateOnly = 1, InteractiveToken = 3;
                validation = ((dynamic)folder).RegisterTask(name, backend.TaskXml(sid),
                    ValidateOnly, sid, null, InteractiveToken, null);
                note = "Windows GetTask (missing), task XML validation only, no task registered";
                return !backend.ReadTask(folder, sid, name).Exists;
            }
            catch (Exception ex)
            {
                note = DescribeError(ex);
                switch (unchecked((uint)ex.HResult))
                {
                    case 0x80070005: case 0x80041315: case 0x80070422: case 0x800706BA:
                        return null; // Service unavailable or policy-restricted host.
                    default: return false;
                }
            }
            finally { Release(validation); Release(folder); Release(service); }
        }

        internal static bool SelfTestLifecycle(out string note)
        {
            var backend = new WindowsAutostart(@"C:\游戏 & tools\FrameForge.exe");
            var folder = new TestTaskFolder();
            string legacy = "";
            Action<string> remove = delegate(string value) {
                if (value.Length == 0 || value != legacy) throw new ArgumentException("legacy mismatch");
                legacy = "";
            };
            Func<AutostartState> read = delegate {
                return backend.StatusOf(backend.ReadTask(folder, TestSid), legacy).State;
            };
            Action<bool> change = delegate(bool on) { backend.ChangeTask(folder, TestSid, on, legacy, remove); };
            note = "GetTask maps both missing-task exceptions to Off";
            if (read() != AutostartState.Off) return false;
            folder.LookupError = new COMException("no task", unchecked((int)0x80070002));
            if (read() != AutostartState.Off) return false;
            folder.LookupError = null;
            note = "clean install, idempotent enable, disable and re-enable";
            change(true);
            change(true);
            if (read() != AutostartState.On || folder.Creates != 1 || folder.Updates != 0) return false;
            change(false);
            change(false);
            if (read() != AutostartState.Off || folder.Deletes != 1) return false;
            change(true);
            if (read() != AutostartState.On || folder.Creates != 2) return false;

            note = "disabled task, stale working directory and old all-users logon trigger";
            string current = folder.Xml;
            folder.Enabled = false;
            if (read() != AutostartState.Repair) return false;
            change(true);
            if (read() != AutostartState.On) return false;
            folder.Xml = current.Replace(@"<WorkingDirectory>C:\游戏 &amp; tools", @"<WorkingDirectory>D:\old");
            if (read() != AutostartState.Repair) return false;
            folder.Xml = current.Replace("<UserId>" + TestSid + "</UserId></LogonTrigger>", "</LogonTrigger>");
            if (read() != AutostartState.Repair) return false;
            change(true);
            if (read() != AutostartState.On || folder.Updates != 2) return false;

            note = "preserve legacy Run until replacement is verified";
            change(false);
            legacy = "\"D:\\Old\\FrameForge.exe\" --minimized";
            if (read() != AutostartState.Repair) return false;
            folder.IgnoreWrite = true;
            try { change(true); return false; } catch (IOException) { }
            if (legacy.Length == 0 || read() != AutostartState.Repair) return false;
            folder.IgnoreWrite = false;
            change(true);
            if (legacy.Length != 0 || read() != AutostartState.On) return false;

            note = "foreign task, another principal, extra actions and conflicting Run stay untouched";
            foreach (string xml in new[] {
                current.Replace("FrameForge.exe", "Another.exe"),
                current.Replace(TestSid, "S-1-5-18"),
                current.Replace("</Actions>", "<Exec><Command>Other.exe</Command></Exec></Actions>"),
                current.Replace("--minimized", "--other"),
                current
            })
            {
                folder.Xml = xml;
                legacy = xml == current ? "\"C:\\Other.exe\" --minimized" : "";
                if (read() != AutostartState.Conflict) return false;
                try { change(true); return false; } catch (InvalidOperationException) { }
                try { change(false); return false; } catch (InvalidOperationException) { }
                if (folder.Xml != xml || read() != AutostartState.Conflict) return false;
            }
            note = "access denied, unavailable service and malformed XML must not appear as Off";
            foreach (Exception error in new Exception[] { new UnauthorizedAccessException(),
                new COMException("offline", unchecked((int)0x80041315)) })
            {
                folder.LookupError = error;
                try { change(true); return false; }
                catch (Exception ex)
                {
                    if (ex != error || !DescribeError(ex).Contains(ex.HResult.ToString("X8"))) return false;
                }
            }
            folder.LookupError = null;
            folder.Xml = "<Task>";
            try { read(); return false; } catch (XmlException) { }
            note = "clean install, both missing-task HRESULT mappings, readback, migration, repair, conflict and refusal";
            return true;
        }
    }
}
