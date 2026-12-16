using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using FrameForge.Sys;

namespace FrameForge.UI
{
    /// <summary>主窗口的业务动作:加速、叠加层、内存整理、下载、语言/主题、热键与托盘。</summary>
    public sealed partial class MainForm
    {
        private const int HotkeyBoost = 1;
        private const int HotkeyOverlay = 2;
        private const int HotkeyFilter = 3;
        private const uint MOD_NOREPEAT = 0x4000;
        private HotkeyBindings shortcuts;

        private bool boosting;
        private bool rebuildQueued;
        private int lastAutoPid = -1;
        private int suppressAutoPid = -1;
        private int lastFilterMode = 2;
        private DateTime lastAutoTry = DateTime.MinValue;
        // 进程失联宽限:反作弊/权限导致的瞬时读取失败不能立刻还原加速。
        private int lostPid = -1;
        private DateTime lostAt = DateTime.MinValue;

        private void OsdToast(string key)
        {
            if (St == null || !St.InGameOsdToast || Ov == null) return;
            string msg = I18n.T(key);
            if (string.IsNullOrEmpty(msg) || msg == key) return;
            try { Ov.ShowOsdToast(msg); }
            catch (Exception ex) { Log.Write("osd toast: " + ex.Message); }
        }

        public void SelectBoostMode(string mode)
        {
            if (St == null) return;
            St.ApplyMode(mode);
            St.Save();
            int themeMode = St.BoostMode == "beast" ? 1 : (St.BoostMode == "custom" ? 2 : 0);
            ApplyModeTheme(themeMode);
            if (boostPage != null) boostPage.SyncState();
            Toast(I18n.T("boost.mode.reboost"));
        }

        // ---------------- 页面可用 ----------------

        public void Toast(string text)
        {
            if (toast != null) toast.Show(text);
        }

        /// <summary>检查更新。manual=true 表示用户主动点的,没更新时也给个提示。</summary>
        public void CheckUpdates(bool manual)
        {
            if (!manual && !St.CheckUpdates) return;
            UpdateCheck.Start(delegate(bool newer)
            {
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (IsDisposed) return;
                        if (newer) ShowUpdateDialog();
                        else if (manual)
                        {
                            string err = UpdateCheck.LastError;
                            Toast(err.Length > 0 ? I18n.T("upd.checkfail", err) : I18n.T("upd.latest"));
                        }
                    });
                }
                catch (Exception ex)
                {
                    Log.Write("update invoke failed: " + ex.Message);
                }
            });
        }

        private void ShowUpdateDialog()
        {
            using (UpdateDialog d = new UpdateDialog(UpdateCheck.CurrentVersion, "v" + UpdateCheck.LatestTag))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (d.InstallRequested) Close();
                else UpdateCheck.OpenDownloadPage();
            }
        }

        /// <summary>编辑「暂停后台进程」的保护名单。</summary>
        public void EditWhitelist()
        {
            using (var d = new WhitelistDialog(St.WhitelistNames(), St.ExcludeNames()))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                St.BoostWhitelist = d.Result;
                St.BoostExclude = d.ExcludeResult;
                St.Save();
                BoostEngine.SetWhitelist(St.WhitelistNames());
                BoostEngine.SetExclude(St.ExcludeNames());
                Toast(I18n.T("toast.whitelist"));
            }
        }

        /// <summary>还原全部改动,包括上次异常退出留下的日志。</summary>
        public void RestoreAll()
        {
            if (!DialogBox.Ask(this, I18n.T("set.restoreall"), I18n.T("set.restoreall.body"),
                    I18n.T("set.restoreall.ok"), I18n.T("dialog.cancel"))) return;

            // 先按日志还原:日志里记的是原始值,而且会顺带清掉日志;
            // 再走一次健康页的系统项还原,最后把还挂起着的后台进程恢复回来。
            var rep = new ReconcileReport();
            int n = 0;
            if (Boost != null && Boost.Active) RestoreBoost(false);
            if (RealBoost != null && RealBoost.Active)
            {
                RealBoost.Stop();
                St.RealBoost = false;
                SaveSettingsSoon();
            }
            try { n = BoostJournal.RestoreAll(rep); }
            catch (Exception ex) { rep.Failed++; Log.Write("restore all: " + ex.Message); }
            bool needAdmin = false;
            try
            {
                n += Tune.RestoreAll(out needAdmin);
                if (needAdmin) Log.Write("restore all: some registry items need admin");
            }
            catch (Exception ex) { rep.Failed++; Log.Write("restore tune: " + ex.Message); }

            if (setPage != null) setPage.SyncState();
            if (rep.Unreadable > 0)
                Toast(I18n.T("boost.journal.unreadable"));
            else if (!rep.Clean || needAdmin || BoostJournal.Pending)
                Toast(I18n.T("toast.restore.warn"));
            else
                Toast(n > 0 ? I18n.T("toast.restoreall", n) : I18n.T("toast.restored"));
        }

        public void SaveSettingsSoon()
        {
            if (saveTimer == null) return;
            saveTimer.Stop();
            saveTimer.Start();
        }

        public void ApplyTheme()
        {
            Theme.Set(St.Dark);
            RequestRebuild();
        }

        public void RebuildUi()
        {
            RequestRebuild();
        }

        /// <summary>
        /// 重建请求合并:连点语言/主题按钮时只排一次重建。
        /// 以前每点一次就排一个 BeginInvoke,连点会连续重建,窗口有半帧停在"旧控件已销毁"
        /// 的状态,标题栏上就会露出一条没重绘的底色和半截图标。
        /// </summary>
        private void RequestRebuild()
        {
            if (rebuildQueued) return;
            rebuildQueued = true;
            Defer(delegate
            {
                rebuildQueued = false;
                RebuildUiCore();
            });
        }

        private void Defer(MethodInvoker action)
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
            else action();
        }

        /// <summary>
        /// 语言或主题变化后刷新界面:页面缓存了本地化文案与配色,
        /// 所以只重建当前可见页,其余页标记为待建,切过去时再建。
        /// </summary>
        private void RebuildUiCore()
        {
            if (IsDisposed) return;
            I18n.Lang = St.Language == "en" ? "en" : "zh";
            Theme.Set(St.Dark);
            // 字体尺寸是 Ui.S 的函数,切 DPI 后旧字号的缓存字体必须一起清掉;
            // 且要在重建页面之前清,否则新页面刚拿到的字体会被随后一次 ResetFonts 释放。
            Theme.ResetFonts();
            BackColor = Theme.Bg;
            ApplyWindowFrame();

            int idx = activePage;
            // 只重建当前看得见的那一页:另外 5 页没人看,等真正切过去再建。
            // 切语言/主题时因此不会整窗空白闪一下,也省掉一次 6 页全建的开销。
            if (pages == null)
            {
                BuildPages();
                if (idx != 0) ShowPage(idx);
            }
            else
            {
                MarkPagesDirtyExcept(idx);
                RebuildPage(idx);
                ShowPage(idx);
            }
            LayoutAll();
            RebuildTrayMenu();

            nav.Items = NavItems();
            nav.BackColor = Theme.Bg;
            nav.SetSilent(idx);
            btnLang.LangText = I18n.IsEn ? "中" : "EN";
            tips.SetToolTip(btnLang, I18n.T("title.lang"));
            tips.SetToolTip(btnTheme, I18n.T("title.theme"));
            tips.SetToolTip(btnMin, I18n.T("title.min"));
            tips.SetToolTip(btnClose, I18n.T("title.close"));
            toast.BackColor = Theme.Bg;

            // 页面销毁重建时,被盖住的区域不会自己消失:先把旧页面藏起来再重绘,
            // 然后整窗(含所有子控件)立即刷新。这里只重绘客户区——
            // 带上 RDW_FRAME 会让系统去画非客户区(标题栏/边框),正是那条蓝灰条的来源。
            if (IsHandleCreated)
                Native.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
                    Native.RDW_INVALIDATE | Native.RDW_ERASE |
                    Native.RDW_ALLCHILDREN | Native.RDW_UPDATENOW);
            else
                Invalidate(true);
        }

        // ---------------- 加速 ----------------

        /// <summary>一键加速:未加速时应用,已加速时还原。</summary>
        public void ApplyBoost()
        {
            if (boosting) return;
            if (Boost != null && Boost.Active) { RestoreBoost(true); return; }

            string name = "";
            int pid = -1;
            // 锁定目标不可验证时不能悄悄转去加速另一个同名或前台程序。
            bool pinned = St.BoostPin.Length > 0;
            if (pinned) pid = FindPinnedProcess(out name);
            else pid = BoostEngine.DetectGamePid(out name);
            SysSample s = Mon.Current;
            if (!pinned && pid <= 0 && s != null && s.GameRecent && s.GamePid > 0)
            {
                pid = s.GamePid;
                name = s.GameName.Length > 0 ? s.GameName : I18n.T("mon.game.generic");
            }
            if (pid <= 0)
            {
                Toast(I18n.T("toast.nogame"));
                return;
            }
            // 排除名单里的程序不加速:自动和手动一视同仁,避免把壁纸/直播工具当游戏。
            if (BoostEngine.IsExcluded(name))
            {
                Toast(I18n.T("toast.excluded", name));
                return;
            }

            BoostPlan plan = St.Plan();
            if (plan.Background)
            {
                BackgroundProc[] cands = BoostEngine.Candidates(pid, 6);
                if (cands.Length > 0)
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < cands.Length; i++)
                        sb.AppendLine("· " + cands[i].Name + "  (" + Fmt.Bytes(cands[i].WorkingSet) + ")");
                    bool go = DialogBox.Ask(this, I18n.T("confirm.title"),
                        I18n.T("confirm.body", sb.ToString().TrimEnd()),
                        I18n.T("confirm.ok"), I18n.T("dialog.cancel"));
                    if (!go) return;
                }
            }

            boosting = true;
            if (boostPage != null) boostPage.SetBusy(true);

            BoostResult[] box = new BoostResult[1];
            string gameName = name;
            int gamePid = pid;
            string gamePath = Native.ProcessPath(gamePid);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (!trimShutdown) box[0] = Boost.Apply(plan, gamePid, gameName); }
                catch (Exception ex) { Log.Write("boost: " + ex.Message); }

                Post(delegate
                {
                    boosting = false;
                    BoostResult r = box[0];
                    if (boostPage != null)
                    {
                        boostPage.SetBusy(false);
                        boostPage.SyncState();
                    }
                    if (r == null || !r.Ok)
                    {
                        Toast(I18n.T(r == null ? "boost.result.empty" : BoostFailureKey(r.Error)));
                        return;
                    }
                    string summary = ComposeResult(r);
                    StateHub.LastBoostResult = summary;
                    if (boostPage != null) boostPage.SetResult(summary);
                    if (St.BoostProfile)
                        SaveProfile(gamePid, gameName, gamePath, plan, s);
                    lastAutoPid = gamePid;
                    Toast(I18n.T("toast.boosted"));
                    OsdToast("osd.boost_on");
                    RebuildTrayMenu();
                });
            });
        }

        /// <summary>
        /// 锁定 / 解除锁定当前游戏。锁定后自动加速和手动加速都只认这个进程,
        /// 切屏到桌面或其他程序时不会再跟着前台窗口换目标。
        /// </summary>
        public void ToggleBoostPin()
        {
            string current = St.BoostPin;
            string path = ManualPinPath();
            if (path.Length == 0)
            {
                if (current.Length == 0) { Toast(I18n.T("boost.pin.none")); return; }
                // 没有运行目标时仍允许解绑旧锁定项。
                PinGameTarget(current, GameIdentity.FileStem(current), true);
            }
            else PinGameTarget(path, GameIdentity.FileStem(path), false);
        }

        /// <summary>
        /// 误检时一键纠正:把当前程序加入「不是游戏」名单,以后扫描直接跳过它。
        /// 这样识别结果不再由启发式评分决定,而是用户说了算。
        /// </summary>
        public void MarkNotGame()
        {
            string target = ManualTarget();
            if (target.Length == 0)
            {
                Toast(I18n.T("boost.notgame.none"));
                return;
            }
            target = target.ToLowerInvariant();

            var names = new List<string>();
            names.Add(target);
            string[] old = St.BlockNames();
            for (int i = 0; i < old.Length; i++)
            {
                if (!string.Equals(old[i], target, StringComparison.OrdinalIgnoreCase))
                    names.Add(old[i]);
            }
            St.GameBlock = string.Join(",", names.ToArray());
            // 锁定和排除互斥:既然说了它不是游戏,就不能再当加速目标。
            string targetPath = ManualPinPath();
            if (targetPath.Length > 0 && string.Equals(PinnedGamePath(), targetPath, StringComparison.OrdinalIgnoreCase)) St.BoostPin = "";
            // 正在加速这个误判程序的话先还原,别把系统设置留在它身上。
            if (Boost != null && Boost.Active
                && string.Equals(Boost.GameName, target, StringComparison.OrdinalIgnoreCase))
                RestoreBoost(false);
            SaveSettingsSoon();
            SyncManualTargets();
            if (boostPage != null) boostPage.SyncPin();
            Toast(I18n.T("toast.notgame.on", target));
        }

        /// <summary>
        /// 用户点按钮时前台是 FrameForge 自己,所以目标取:正在加速的游戏 →
        /// 当前识别到的游戏 → 切回来之前的前台程序。
        /// </summary>
        private string ManualTarget()
        {
            if (Boost != null && Boost.Active && Boost.GameName.Length > 0) return Boost.GameName;
            SysSample s = Mon.Current;
            if (s != null && s.GamePid > 0 && s.GameName.Length > 0) return s.GameName;
            return lastOtherFg != null ? lastOtherFg : "";
        }

        /// <summary>名单变化后同步给识别线程,并让它立刻重扫,不用等下一个周期。</summary>
        public void SyncManualTargets()
        {
            FrameForge.Sys.Monitor.SetManualTargets(St.BoostPin, St.BlockNames());
            Mon.Rescan();
        }

        /// <summary>「我的游戏」名单变化(扫描/手动添加/移除)后同步识别器。</summary>
        public void SyncGameLibrary()
        {
            FrameForge.Sys.Monitor.SetMyGames(St.MyGameList());
            SyncManualTargets();
        }

        /// <summary>
        /// 「我的游戏」页里锁定/取消一款游戏:与加速页的锁定共用同一个 BoostPin。
        /// 返回 true 表示现在是锁定状态。
        /// </summary>
        public bool PinGame(InstalledGame game)
        {
            if (game == null) return false;
            string path = GameIdentity.FullPath(game.ExePath);
            return path.Length > 0 && PinGameTarget(path, game.Name, false);
        }

        private bool PinGameTarget(string path, string title, bool forceUnpin)
        {
            bool on = !forceUnpin && !string.Equals(PinnedGamePath(), path, StringComparison.OrdinalIgnoreCase);
            St.BoostPin = on ? path : "";
            SaveSettingsSoon();
            SyncManualTargets();
            if (boostPage != null) boostPage.SyncPin();
            Toast(I18n.T(on ? "games.pin.on" : "games.pin.off", title));
            return on;
        }

        public void RestoreBoost(bool notify)
        {
            bool wasActive = Boost != null && Boost.Active;
            // 手动还原后,同一个游戏不再自动套用,否则下一次采样又会把它加速回去。
            suppressAutoPid = Boost != null ? Boost.GamePid : -1;
            try { if (Boost != null) Boost.Restore(); }
            catch (Exception ex) { Log.Write("restore: " + ex.Message); }
            Perf.Reset();
            RestoreGameOverrides();
            StateHub.LastBoostResult = "";

            if (boostPage != null)
            {
                boostPage.SetBusy(false);
                boostPage.SyncState();
                boostPage.SetResult(I18n.T("boost.result.empty"));
            }
            if (wasActive) OsdToast("osd.boost_off");
            if (notify) Toast(I18n.T(BoostJournal.HasPending(OwnerKind.ONE_SHOT)
                ? "toast.restore.warn" : "toast.restored"));
            RebuildTrayMenu();
        }

        /// <summary>游戏退出后自动还原,避免高性能电源计划一直挂着耗电。</summary>
        private void CheckBoostAlive()
        {
            if (Boost == null || !Boost.Active) { lostPid = -1; return; }
            if (Boost.GameAlive()) { lostPid = -1; return; }

            // 连续 5 秒都读不到才认定退出:切换全屏、游戏切后台、反作弊扫描的
            // 瞬间都可能让进程查询失败,以前每次失败都会立刻还原并弹窗。
            int pid = Boost.GamePid;
            if (lostPid != pid)
            {
                lostPid = pid;
                lostAt = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - lostAt).TotalSeconds < 5) return;

            lostPid = -1;
            RestoreBoost(false);
            Toast(I18n.T("toast.gameexit"));
        }

        /// <summary>
        /// 检测到游戏后自动套用加速。有该游戏的策略就用策略,没有就用当前加速项。
        /// 只做安全项:暂停后台进程需要用户确认,中断避让要重启才生效,两项都不在自动范围内。
        /// </summary>
        private void MaybeAutoBoost(SysSample s)
        {
            if (!St.AutoBoost || s == null) return;
            if (Boost == null || Boost.Active || boosting) return;
            if ((DateTime.UtcNow - lastAutoTry).TotalSeconds < 3) return;
            lastAutoTry = DateTime.UtcNow;

            int gamePid;
            string gameName;
            if (St.BoostPin.Length > 0)
            {
                // 锁定后只加速指定的游戏:它在后台、窗口不可见也照样认,
                // 桌面上的触摸键盘/其他全屏程序不会被顺手加速。
                gamePid = FindPinnedProcess(out gameName);
                if (gamePid <= 0) return;
            }
            else
            {
                if (s.GamePid <= 0 || s.GameName.Length == 0 || !s.GameRecent) return;
                gamePid = s.GamePid;
                gameName = s.GameName;
            }
            if (gamePid == lastAutoPid || gamePid == suppressAutoPid) return;
            if (BoostEngine.IsExcluded(gameName)) return;

            string exePath = "";
            try { exePath = Native.ProcessPath(gamePid); }
            catch { }

            GameProfile prof = FindGameProfile(gamePid, gameName, exePath, s);
            BoostPlan plan = prof != null ? prof.Plan() : St.Plan();
            // 方案 game-profile §3.2/§6 + roadmap 隐性缺陷 3：命中专属策略时档位来自
            // prof.PriorityLevel（已落库），不再用全局 St.BoostPriorityLevel 隐性覆盖。
            // 主线程的理想处理器软引导跟着档位一起走（PCBoost 第二层），这里的
            // IdealCpu 仍是"全部线程"实验项，与软引导不是一回事。
            // 进阶项安全策略：暂停后台、设备中断避让、全线程理想处理器三项在自动路径
            // 一律强制 false，避免"用户勾了却没执行"的错觉；Affinity + Cores 照常执行。
            plan.Background = false;
            plan.Irq = false;
            plan.IdealCpu = false;
            if (!plan.Any) return;

            CorePolicy? policy = GameRuntimeOverrides.CorePolicyFor(prof);

            lastAutoPid = gamePid;
            boosting = true;
            if (boostPage != null) boostPage.SetBusy(true);

            BoostResult[] box = new BoostResult[1];
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { if (!trimShutdown) box[0] = Boost.Apply(plan, gamePid, gameName, policy); }
                catch (Exception ex) { Log.Write("auto boost: " + ex.Message); }

                Post(delegate
                {
                    boosting = false;
                    BoostResult r = box[0];
                    if (r != null && r.Ok && !trimShutdown && Boost.Active && Boost.GamePid == gamePid)
                    {
                        ApplyGameOverrides(prof);
                        string summary = ComposeResult(r);
                        StateHub.LastBoostResult = summary;
                        if (boostPage != null)
                        {
                            boostPage.SetBusy(false);
                            boostPage.SyncState();
                            boostPage.SetResult(summary);
                        }
                        Toast(I18n.T("toast.auto", gameName));
                        OsdToast("osd.boost_on");
                        RebuildTrayMenu();
                    }
                    else
                    {
                        if (r != null && !string.IsNullOrEmpty(r.Error))
                            Toast(I18n.T(BoostFailureKey(r.Error)));
                        if (boostPage != null)
                        {
                            boostPage.SetBusy(false);
                            boostPage.SyncState();
                            if (r != null) boostPage.SetResult(ComposeResult(r));
                        }
                    }
                });
            });
        }

        /// <summary>
        /// 游戏策略弹窗保存/删除后的统一刷新入口（方案 §3.6 一致性护栏）。
        /// 两处都按名从同一份 profiles.ini 缓存重读，不额外开同步线程。
        /// </summary>
        public void SyncProfileChanged()
        {
            try { if (gamesPage != null) gamesPage.ReloadProfiles(); }
            catch (Exception ex) { Log.Write("sync game list: " + ex.Message); }
            try { if (boostPage != null) boostPage.SyncState(); }
            catch (Exception ex) { Log.Write("sync boost page: " + ex.Message); }
        }

        private string ComposeResult(BoostResult r)
        {
            // 只报确认生效的数量,把可量化的收益(释放内存、暂停后台进程、电源/计时器/优先级等)一并列出,
            // 跳过项用原因短语挂在后面。
            int applied = 0;
            var gains = new List<string>();
            if (r.MemReleased > 0) gains.Add(I18n.T("boost.item.mem", Fmt.Bytes((ulong)r.MemReleased)));
            if (r.Suspended > 0) { applied++; gains.Add(I18n.T("boost.item.bg", r.Suspended)); }
            if (r.PriorityOk > 0) { applied++; gains.Add(I18n.T("boost.item.priority")); }
            if (r.PowerOk > 0) { applied++; gains.Add(I18n.T("boost.item.power")); }
            if (r.TimerOk > 0) { applied++; gains.Add(I18n.T("boost.item.timer")); }
            if (r.DvrOk > 0) { applied++; gains.Add(I18n.T("boost.item.dvr")); }
            if (r.AffinityOk > 0) { applied++; gains.Add(I18n.T("boost.item.affinity", r.AffinityCores)); }
            if (r.IrqOk > 0) { applied++; gains.Add(I18n.T("boost.item.irq", r.IrqDevices)); }
            if (r.MemoryOk > 0) applied++;
            if (r.IdealOk > 0) applied++;

            var reasons = new List<string>();
            for (int i = 0; i < r.Skipped.Count; i++)
            {
                string t = I18n.T(r.Skipped[i]);
                if (t.Length == 0 || t == r.Skipped[i] || reasons.Contains(t)) continue;
                reasons.Add(t);
            }

            if (applied == 0 && reasons.Count == 0) return I18n.T("boost.item.failed");

            string text = I18n.T("boost.result.count", applied, r.Skipped.Count);
            if (gains.Count > 0)
                text += " · " + string.Join(" · ", gains.ToArray());
            if (reasons.Count > 0)
                text += I18n.T("boost.result.reasons",
                    string.Join(I18n.IsEn ? ", " : "、", reasons.ToArray()));
            return text;
        }

        // ---------------- 战绩 ----------------

        /// <summary>一局游戏结束:刷新战绩页,并按设置在游戏加加式弹窗里汇报本局表现。</summary>
        private void OnSessionDone(SessionRecord r)
        {
            if (r == null) return;
            Toast(I18n.T("toast.report"));
            if (reportPage != null) reportPage.Reload();
            if (!St.ReportAuto) return;
            try
            {
                SessionBaseline baseline = Sessions != null
                    ? Sessions.BaselineFor(r, 10)
                    : null;
                var f = new ReportForm(r, baseline, delegate { RestoreFromTray(); ShowPage(4); });
                f.Show();
            }
            catch (Exception ex) { Log.Write("report form: " + ex.Message); }
        }

        // ---------------- 叠加层 ----------------

        public void ToggleOverlay()
        {
            bool desired = !EffectiveOverlayOn;
            runtimeOverrides = runtimeOverrides.WithoutOverlay();
            St.OverlayOn = desired;
            St.Save();
            SyncOverlay();
            Toast(St.OverlayOn ? I18n.T("toast.overlay.on") : I18n.T("toast.overlay.off"));
            OsdToast(St.OverlayOn ? "osd.overlay_on" : "osd.overlay_off");
            RebuildTrayMenu();
        }

        public void SyncOverlay()
        {
            if (Ov == null || colorsClosing) return;
            // Suppression is independent of the wanted setting. Changes made while
            // capturing are recorded, but Overlay won't render until unsuppressed.
            bool show = EffectiveOverlayOn && (lastFullscreen || !St.OverlayLocked);
            if (show)
            {
                Ov.ApplySettings();
                if (!ovShown) { ovShown = true; Ov.Start(); }
            }
            else if (ovShown)
            {
                ovShown = false;
                Ov.Stop();
            }
        }

        // ---------------- 滤镜 ----------------

        /// <summary>把当前滤镜设置推给系统;「仅游戏」模式下切出游戏会自动还原。</summary>
        public void ApplyFilter()
        {
            ApplyFilter(false);
        }

        /// <summary>force=true 表示用户刚手动切换,跳过放大镜的冷却期立即生效。</summary>
        public void ApplyFilter(bool force)
        {
            if (colorsClosing || captureGuard) return;
            SysSample sample = Mon == null ? null : Mon.Current;
            bool isGame = sample != null && sample.Fullscreen;
            int gamePid = sample == null ? -1 : sample.GamePid;
            try { Sys.Filter.ApplySettings(EffectiveFilterSettings(), isGame, gamePid, force); }
            catch (Exception ex) { Log.Write("filter: " + ex.Message); }
        }

        /// <summary>Ctrl+Alt+F:在游戏里直接开关画面滤镜,不用切回主界面。</summary>
        public void ToggleFilter()
        {
            if (colorsClosing) return;
            int effectiveMode = EffectiveFilterSettings().FilterMode;
            EndGameFilterOverride();
            if (effectiveMode == 0)
            {
                St.FilterMode = lastFilterMode > 0 ? lastFilterMode : 2;
            }
            else
            {
                lastFilterMode = effectiveMode;
                St.FilterMode = 0;
            }
            St.Save();
            ApplyFilter(true);
            Toast(St.FilterMode != 0 ? I18n.T("toast.filter.on") : I18n.T("toast.filter.off"));
            OsdToast(St.FilterMode != 0 ? "osd.filter_on" : "osd.filter_off");
            RebuildTrayMenu();
        }

        // ---------------- 内存 ----------------

        public void RunTrim()
        {
            if (trimming) return;
            trimming = true;
            if (boostPage != null) boostPage.SetTrimBusy(true);

            ThreadPool.QueueUserWorkItem(delegate
            {
                OptimizeResult r = null;
                try
                {
                    if (trimShutdown) return;
                    SysSample latest = Mon.Current;
                    int gamePid = latest != null && latest.GameRecent ? latest.GamePid : -1;
                    if (gamePid <= 0)
                    {
                        string ignored;
                        gamePid = BoostEngine.DetectGamePid(out ignored);
                    }
                    r = MemEngine.Optimize(OptimizeLevel.Standard, gamePid, null, gamePid <= 0);
                }
                catch (Exception ex) { Log.Write("trim: " + ex.Message); }

                string text;
                if (r != null && r.Released > 0)
                    text = I18n.T("boost.item.mem", Fmt.Bytes((ulong)r.Released));
                else
                    text = I18n.T("boost.result.empty");

                Post(delegate
                {
                    trimming = false;
                    if (boostPage != null)
                    {
                        boostPage.SetTrimBusy(false);
                        if (r != null && r.Released > 0) boostPage.SetResult(text);
                    }
                    if (r != null && r.Deferred) Toast(I18n.T("trim.deferred"));
                    else if (r != null && r.Released > 0) Toast(I18n.T("toast.mem", Fmt.Bytes((ulong)r.Released)));
                });
            });
        }

        private void AutoTrim(SysSample s)
        {
            if (trimShutdown || !St.MemAuto || trimming || s.RamPct < 0) return;
            // 游戏在跑时不清缓存、不清待命列表:刚加载的资源被赶出去后要重新读盘,
            // 表现就是每隔两分钟卡一下。等退出游戏后再维护。
            if (s.GameRecent || (Boost != null && Boost.Active)) return;

            DateTime now = DateTime.UtcNow;
            if (St.MemAutoMode == "interval")
            {
                // 按时间:不看占用,到点就整理。启动 / 刚开启时先起计时,
                // 等满一个间隔再动手,免得刚开软件就清一次。
                int minutes = St.MemIntervalMin;
                if (minutes < 5) minutes = 5;
                if (lastAutoTrim == DateTime.MinValue) { lastAutoTrim = now; return; }
                if ((now - lastAutoTrim).TotalMinutes < minutes) return;
            }
            else
            {
                // 按阈值:占用达到设定值才整理;两分钟只是防抖,避免连续采样反复清。
                if (s.RamPct < St.MemThreshold) return;
                if ((now - lastAutoTrim).TotalSeconds < 120) return;
            }
            if (System.Threading.Interlocked.CompareExchange(ref autoTrimQueued, 1, 0) != 0) return;
            if (!ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    OptimizeResult result = MemEngine.SmartClean(null, CanAutoTrimNow);
                    if (!result.Deferred) Post(delegate { lastAutoTrim = DateTime.UtcNow; });
                }
                catch (Exception ex) { Log.Write("autotrim: " + ex.Message); }
                finally { System.Threading.Interlocked.Exchange(ref autoTrimQueued, 0); }
            })) System.Threading.Interlocked.Exchange(ref autoTrimQueued, 0);
        }

        private bool CanAutoTrimNow()
        {
            if (trimShutdown || trimming || St == null || !System.Threading.Volatile.Read(ref St.MemAuto)
                || (Boost != null && Boost.Active)) return false;
            SysSample latest = Mon == null ? null : Mon.Current;
            if (latest == null || latest.RamPct < 0 || latest.GameRecent) return false;
            if (St.MemAutoMode != "interval" && latest.RamPct < St.MemThreshold) return false;
            string name;
            return BoostEngine.DetectGamePid(out name) <= 0;
        }

        // ---------------- 帧率组件 ----------------

        public void DownloadPresentMon()
        {
            if (downloading) return;
            downloading = true;
            if (setPage != null) setPage.SetDownloadState(true, 0);

            ThreadPool.QueueUserWorkItem(delegate
            {
                int lastPct = -1;
                string err = FpsEngine.Download(delegate(int pct)
                {
                    if (pct == lastPct) return;
                    lastPct = pct;
                    Post(delegate { if (setPage != null) setPage.SetDownloadState(true, pct); });
                });

                Post(delegate
                {
                    downloading = false;
                    if (setPage != null)
                    {
                        setPage.SetDownloadState(false, 0);
                        setPage.UpdateStatus();
                    }
                    Toast(err.Length == 0 ? I18n.T("toast.fpsok") : I18n.T("err.download", err));
                });
            });
        }

        private void Post(MethodInvoker action)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
            }
            catch { }
        }

        // ---------------- 常规 ----------------

        private AutostartWorker autostart;

        internal AutostartWorker AutoStartup
        {
            get
            {
                if (autostart == null)
                    autostart = new AutostartWorker(new WindowsAutostart(Application.ExecutablePath),
                        delegate(Action work) { ThreadPool.QueueUserWorkItem(delegate { work(); }); },
                        delegate { Post(OnAutostartChecked); });
                return autostart;
            }
        }

        private void OnAutostartChecked()
        {
            if (IsDisposed || autostart.Busy) return;
            var result = autostart.Latest;
            if (autostart.LatestChange)
            {
                // Keep the old ini key for older builds; this build always shows the live result.
                if (!result.Failed && (result.State == AutostartState.On || result.State == AutostartState.Off)
                    && St.Autostart != (result.State == AutostartState.On))
                {
                    St.Autostart = result.State == AutostartState.On;
                    St.Save();
                }
                if (result.Failed)
                {
                    Log.Warn("autostart: " + result.Detail);
                    Toast(result.Detail.Length > 0 ? result.Detail : I18n.T("set.autostart.verify"));
                }
            }
            if (setPage != null) setPage.UpdateAutostart();
        }

        public void SetAutostart(bool on)
        {
            AutoStartup.Enqueue(on);
            if (setPage != null) setPage.UpdateAutostart();
        }

        internal void CopyDiagnostics()
        {
            try
            {
                string text = SupportSummary.Build(AutoStartup.Latest, MemEngine.IsAdmin, !string.IsNullOrEmpty(St.PersistenceError),
                    Mon.Current, FpsEngine.InstalledForUi, Fps.Status, Fps.EtwLoss, EffectiveOverlayOn, captureGuard);
                Clipboard.SetText(text);
                Toast(I18n.T("set.diag.copied"));
            }
            catch (Exception ex)
            {
                Log.Warn("diagnostics clipboard: " + ex.HResult.ToString("X8"));
                Toast(I18n.T("set.diag.failed"));
            }
        }

        public void OpenLogFolder()
        {
            try
            {
                if (!System.IO.Directory.Exists(Settings.Dir)) System.IO.Directory.CreateDirectory(Settings.Dir);
                System.Diagnostics.Process.Start(Native.Windows("explorer.exe"), "\"" + Settings.Dir + "\"");
            }
            catch (Exception ex) { Log.Write("open log: " + ex.Message); }
        }

        private void ToggleLanguage()
        {
            St.Language = I18n.IsEn ? "zh" : "en";
            St.Save();
            RebuildUi();
        }

        private void ToggleTheme()
        {
            St.Dark = !St.Dark;
            St.Save();
            ApplyTheme();
        }

        private void AskElevationOnce()
        {
            St.AskedElevation = true;
            St.Save();
            bool yes = DialogBox.Ask(this, I18n.T("dialog.admin.title"), I18n.T("dialog.admin.body"),
                I18n.T("dialog.admin.ok"), I18n.T("dialog.admin.skip"));
            if (yes) MemEngine.RestartElevated(startMinimized ? "--minimized" : "");
        }

        // ---------------- 热键 ----------------

        private void RegisterHotkeys()
        {
            if (shortcuts != null || St == null || !IsHandleCreated) return;
            IntPtr window = Handle;
            shortcuts = new HotkeyBindings(delegate(int id, HotkeyGesture combination)
            {
                if (Native.RegisterHotKey(window, id, combination.Modifiers | MOD_NOREPEAT, combination.Key)) return 0;
                int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                return err == 0 ? HotkeyBindings.Unbound : err;
            }, delegate(int id)
            {
                if (!Native.UnregisterHotKey(window, id)) throw new InvalidOperationException("unregister hotkey " + id);
            });
            for (int i = 1; i <= 3; i++)
            {
                HotkeyGesture current;
                if (HotkeyGesture.TryParse(St.Hotkey(i), out current)) shortcuts.Initial(i, current);
                int error = shortcuts.ErrorFor(i);
                if (error != 0) Log.Warn("hotkey " + St.Hotkey(i) + " registration failed: " + error);
            }
            if (setPage != null) setPage.UpdateHotkeys();
        }

        private void UnregisterHotkeys()
        {
            if (shortcuts == null) return;
            try { shortcuts.Dispose(); }
            finally { shortcuts = null; }
        }

        internal int HotkeyError(int action)
        { return shortcuts == null ? HotkeyBindings.Unbound : shortcuts.ErrorFor(action); }

        internal void RebindHotkey(int action)
        {
            string text;
            if (!DialogBox.Prompt(this, I18n.T("set.hotkey.edit"), I18n.T("set.hotkey.prompt"), St.Hotkey(action), out text))
                return;
            HotkeyGesture next;
            if (!HotkeyGesture.TryParse(text, out next)) { Toast(I18n.T("set.hotkey.invalid")); return; }
            string nextText = next.ToString();
            for (int other = 1; other <= 3; other++)
                if (other != action && string.Equals(nextText, St.Hotkey(other), StringComparison.Ordinal))
                { Toast(I18n.T("set.hotkey.inuse")); return; }
            RegisterHotkeys();
            if (shortcuts == null) { Toast(I18n.T("set.hotkey.unavailable")); return; }
            int error = shortcuts.Bind(action, next, delegate
            {
                string prior = St.Hotkey(action);
                St.SetHotkey(action, nextText);
                St.Save();
                if (St.PersistenceError == null) return true;
                St.SetHotkey(action, prior);
                return false;
            });
            if (setPage != null) setPage.UpdateHotkeys();
            if (error == 0) return;
            if (error == HotkeyBindings.Conflict) Toast(I18n.T("set.hotkey.inuse"));
            else if (error == HotkeyBindings.SaveFailed) Toast(I18n.T("set.hotkey.notsaved"));
            else Toast(I18n.T("set.hotkey.error", error));
        }

        private void HandleHotkey(int id)
        {
            int action = shortcuts == null ? 0 : shortcuts.Resolve(id);
            if (action == HotkeyBoost) ApplyBoost();
            else if (action == HotkeyOverlay) ToggleOverlay();
            else if (action == HotkeyFilter) ToggleFilter();
        }
    }
}
