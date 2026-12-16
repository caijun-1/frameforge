using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using FrameForge.Sys;

namespace FrameForge.UI
{
    /// <summary>页面基类:统一背景与每秒刷新入口。</summary>
    public class Page : Ctl
    {
        protected readonly MainForm Host;

        public Page(MainForm host)
        {
            Host = host;
            BackColor = Theme.Bg;
        }

        /// <summary>页面铺宣纸 / 皮革底纹,和窗口标题栏共用同一套纹理。</summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width <= 0 || Height <= 0) return;
            Theme.PaintBg(e.Graphics, ClientRectangle, Ui.Origin(this));
        }

        public virtual void Refresh(SysSample s) { }

        /// <summary>预热钩子:页面可以在这里提前算好昂贵的外观缓存。</summary>
        public virtual void Warm() { }
    }


// =====================================================================
    //  加速页:三档模式 + 实时监测
    // =====================================================================
    public class BoostPage : Page
    {
        private const int OptCount = 8;

        private readonly HeroCard hero;
        private readonly Card readyCard;
        private readonly StatusDot readyDot;
        private readonly TextLabel readyLbl;
        private readonly FlatButton readyBtn, readyDismiss;
        private readonly Card cpuCard, gpuCard, radarCard, ramCard, stripCard, modeCard;
        private readonly TextLabel stateLbl, gameLbl, gameSub, hint;
        private readonly TabBar modes;
        private readonly FlatButton mainBtn, trimBtn, pinBtn, negBtn, editBtn;
        // “游戏启动自动优化”的快捷开关,直接摆在一键加速旁边,不用再进设置页。
        private readonly Toggle tgAuto;
        private readonly TextLabel autoLbl;
        // 实时加速的常驻状态行:跟着页面刷新走,不另起界面定时器。
        private readonly TextLabel realLbl;

        private readonly RingGauge cpuRing, gpuRing;
        private readonly RadarChart radar;
        private readonly ArcGauge ramArc;
        private readonly InfoStrip strip;
        private readonly ChipStrip chips;
        private readonly TextLabel perfLbl;
        private readonly CoreMap coreMap;

        private readonly ToolTip tips;

        private string lastGame = "";
        private string lastSub = "";
        private string lastReal = "";
        private bool lastBoosted;
        private BoostResult lastChipResult;
        private string readyAction = "";
        private bool readyDismissed;
        private int modeIndex;

        public BoostPage(MainForm host) : base(host)
        {
            readyCard = NewCard();
            readyCard.Visible = false;
            readyDot = new StatusDot();
            readyDot.Dot = Theme.Warn;
            readyLbl = new TextLabel();
            readyLbl.Size = 8.8f;
            readyLbl.ForeColor = Theme.Text;
            readyLbl.Ellipsis = true;
            readyBtn = new FlatButton();
            readyBtn.FontPt = 8.5f;
            readyBtn.Radius = 4;
            readyBtn.Click += delegate { OnReadyAction(); };
            readyDismiss = new FlatButton();
            readyDismiss.Primary = false;
            readyDismiss.FontPt = 8.5f;
            readyDismiss.Radius = 4;
            readyDismiss.Text = "×";
            readyDismiss.Click += delegate
            {
                readyDismissed = true;
                readyCard.Visible = false;
                LayoutCards();
                Invalidate();
            };
            readyCard.Controls.Add(readyDot);
            readyCard.Controls.Add(readyLbl);
            readyCard.Controls.Add(readyBtn);
            readyCard.Controls.Add(readyDismiss);

            hero = new HeroCard();
            // 卡片色要和子标签的继承底色一致,否则标签会在卡片上铺出一个个灰块。
            hero.BackColor = Theme.Card;
            cpuCard = NewCard();
            gpuCard = NewCard();
            radarCard = NewCard();
            ramCard = NewCard();
            stripCard = NewCard();
            modeCard = NewCard();

            modeIndex = CurrentMode();

            stateLbl = new TextLabel();
            stateLbl.Size = 9f;
            stateLbl.Style = FontStyle.Bold;
            stateLbl.ForeColor = Theme.Sub;
            stateLbl.Text = I18n.T("boost.state.idle");

            gameLbl = new TextLabel();
            gameLbl.Size = 20f;
            gameLbl.Style = FontStyle.Bold;
            gameLbl.Text = I18n.T("boost.nogame");
            gameLbl.Ellipsis = true;

            gameSub = new TextLabel();
            gameSub.Size = 9f;
            gameSub.ForeColor = Theme.Sub;
            gameSub.Ellipsis = true;

            // 结果行平时不占位:没有加速结果就收起,说明性文字改由悬停气泡承担。
            hint = new TextLabel();
            hint.Size = 8.5f;
            hint.ForeColor = Theme.Text;
            hint.Wrap = true;
            hint.Align = ContentAlignment.MiddleCenter;
            hint.Visible = false;

            // 状态胶囊:一眼看出当前模式打开了哪几项(亮起的才是生效项)。
            chips = new ChipStrip();
            chips.Labels = new string[]
            {
                I18n.T("boost.chip.priority"), I18n.T("boost.chip.power"),
                I18n.T("boost.chip.timer"), I18n.T("boost.chip.dvr")
            };
            chips.On = new bool[4];

            // 加速前后对比与核心拓扑都放在 Hero 内,不再新增导航页。
            perfLbl = new TextLabel();
            perfLbl.Size = 8.5f;
            perfLbl.ForeColor = Theme.Sub;
            perfLbl.Ellipsis = true;

            coreMap = new CoreMap();

            modes = new TabBar();
            modes.Items = new string[]
            {
                I18n.T("boost.tab.balanced"), I18n.T("boost.tab.beast"), I18n.T("boost.tab.custom")
            };
            modes.SetSilent(modeIndex);
            modes.Changed += OnModeChanged;

            mainBtn = new FlatButton();
            mainBtn.Text = I18n.T("boost.apply");
            mainBtn.FontPt = 11f;
            mainBtn.Click += delegate { Host.ApplyBoost(); };

            trimBtn = new FlatButton();
            trimBtn.Primary = false;
            trimBtn.FontPt = 8.5f;
            trimBtn.Text = I18n.T("boost.mem");
            trimBtn.Click += delegate { Host.RunTrim(); };

            // 锁定游戏:手动/自动加速都只认这个进程,切屏不会跟着前台换目标。
            pinBtn = new FlatButton();
            pinBtn.Primary = false;
            pinBtn.FontPt = 8.5f;
            pinBtn.Click += delegate { Host.ToggleBoostPin(); };

            // 识别错了的兜底:把当前程序拉进「不是游戏」名单,以后不再被当成游戏。
            negBtn = new FlatButton();
            negBtn.Primary = false;
            negBtn.FontPt = 8.5f;
            negBtn.Text = I18n.T("boost.notgame");
            negBtn.Click += delegate { Host.MarkNotGame(); };

            tgAuto = new Toggle();
            tgAuto.SetSilent(Host.St.AutoBoost);
            tgAuto.CheckedChanged += delegate
            {
                Host.St.AutoBoost = tgAuto.Checked;
                Host.SaveSettingsSoon();
            };

            // 只给开关配一个短标签,不然光看一个圆点不知道它管什么。
            autoLbl = new TextLabel();
            autoLbl.Size = 8.5f;
            autoLbl.ForeColor = Theme.Sub;
            autoLbl.Align = ContentAlignment.MiddleRight;
            autoLbl.Ellipsis = true;
            autoLbl.Text = I18n.T("boost.auto");

            realLbl = new TextLabel();
            realLbl.Size = 8.5f;
            realLbl.ForeColor = Theme.Faint;
            realLbl.Ellipsis = true;
            // 参考图里实时加速状态紧跟在「未加速」右侧,同一行左对齐。
            realLbl.Align = ContentAlignment.MiddleLeft;
            realLbl.Text = I18n.T("boost.real.off");
            realLbl.Cursor = Cursors.Hand;
            realLbl.Click += delegate { ToggleRealBoost(); };
            lastReal = realLbl.Text;

            cpuRing = new RingGauge();
            cpuRing.Caption = I18n.T("mon.cpu");
            cpuRing.Ticks = true;

            gpuRing = new RingGauge();
            gpuRing.Caption = I18n.T("mon.gpu");
            gpuRing.Ticks = true;

            radar = new RadarChart();
            radar.Labels = new string[]
            {
                I18n.T("mon.cpu"), I18n.T("mon.gpu"), I18n.T("mon.ram"),
                I18n.T("mon.clock"), I18n.T("mon.temp")
            };

            ramArc = new ArcGauge();
            ramArc.Caption = I18n.T("mon.ram");

            strip = new InfoStrip();
            strip.Caps = new string[]
            {
                I18n.T("mon.temp"), I18n.T("mon.clock"), I18n.T("mon.power"), I18n.T("mon.vram")
            };
            strip.Vals = new string[] { "—", "—", "—", "—" };

            editBtn = new FlatButton();
            editBtn.Primary = false;
            editBtn.FontPt = 8f;
            editBtn.Text = I18n.T("boost.opt.edit");
            editBtn.Click += delegate { OnEditOptions(); };

            // 长说明收进悬停气泡,卡片上只留最短的一句话。
            tips = new ToolTip();
            tips.AutoPopDelay = 8000;
            tips.InitialDelay = 420;
            tips.ReshowDelay = 120;
            tips.SetToolTip(trimBtn, I18n.T("boost.mem.sub"));
            tips.SetToolTip(pinBtn, I18n.T("boost.pin.sub"));
            tips.SetToolTip(negBtn, I18n.T("boost.notgame.sub"));
            tips.SetToolTip(tgAuto, I18n.T("boost.autoboost.sub"));
            tips.SetToolTip(editBtn, I18n.T("boost.opt.edit"));
            // 常驻加速的开关在设置页,这里用气泡说明去哪儿打开。
            tips.SetToolTip(realLbl, I18n.T("set.realboost.sub"));

            hero.Controls.Add(stateLbl);
            hero.Controls.Add(gameLbl);
            hero.Controls.Add(gameSub);
            hero.Controls.Add(hint);
            hero.Controls.Add(chips);
            hero.Controls.Add(perfLbl);
            hero.Controls.Add(coreMap);
            hero.Controls.Add(mainBtn);
            hero.Controls.Add(trimBtn);
            hero.Controls.Add(pinBtn);
            hero.Controls.Add(negBtn);
            hero.Controls.Add(tgAuto);
            hero.Controls.Add(autoLbl);
            // 常驻加速属于「状态」,和左上角的加速状态放在一起,不再塞进底部模式条。
            hero.Controls.Add(realLbl);

            cpuCard.Controls.Add(cpuRing);
            gpuCard.Controls.Add(gpuRing);
            radarCard.Controls.Add(radar);
            ramCard.Controls.Add(ramArc);
            stripCard.Controls.Add(strip);
            // 先加编辑按钮:同一容器里先加入的控件 z 序更高,后加的模式条不会把它盖住。
            modeCard.Controls.Add(editBtn);
            modeCard.Controls.Add(modes);

            Controls.Add(readyCard);
            Controls.Add(hero);
            Controls.Add(cpuCard);
            Controls.Add(gpuCard);
            Controls.Add(radarCard);
            Controls.Add(ramCard);
            Controls.Add(stripCard);
            Controls.Add(modeCard);

            SyncState();
            SyncPin();
            ApplyAccent();
            RefreshModeText();
            SyncReadiness();
            LayoutCards();
            SyncEditButton();
        }

        // ---------------- 模式 ----------------

        /// <summary>读设置里的加速模式:0 均衡 / 1 野兽 / 2 自定义。</summary>
        private int CurrentMode()
        {
            string m = Host.St.BoostMode;
            if (m == "beast") return 1;
            if (m == "custom") return 2;
            return 0;
        }

        private void OnModeChanged(object sender, EventArgs e)
        {
            int idx = modes.Selected;
            if (idx < 0 || idx > 2 || idx == modeIndex) return;
            modeIndex = idx;
            Host.St.ApplyMode(idx == 1 ? "beast" : (idx == 2 ? "custom" : "balanced"));
            Host.SaveSettingsSoon();

            ApplyAccent();
            RefreshModeText();
            SyncChips();
            SyncState();
            SyncEditButton();
            // 切模式只改下一次加速的选项,已在跑的优化不会被中断。
            Host.Toast(I18n.T("boost.mode.reboost"));
        }

        /// <summary>
        /// 编辑选项只对自定义模式有意义:其他模式下直接隐藏,
        /// 既点不到,模式条上也不会多出一块无用的东西。
        /// </summary>
        private void SyncEditButton()
        {
            // 只切显隐,位置由 LayoutCards 固定算好,切模式时按钮不会挪动。
            editBtn.Visible = modeIndex == 2;
        }

        /// <summary>把强调色同步到本页所有自绘控件(均衡蓝 / 野兽红 / 自定义紫)。</summary>
        private void ApplyAccent()
        {
            // 全局配色只能由这里触发,否则 Theme.SetMode 永远不会被调用。
            Host.ApplyModeTheme(modeIndex);
            hero.Accent = Theme.Accent;
            chips.Accent = Theme.Accent;
            modes.AccentColor = Theme.Accent;
            mainBtn.AccentColor = modeIndex == 1
                ? (Theme.Dark ? Theme.Hex("#6F1E1B") : Theme.Hex("#8B2F29"))
                : Theme.Accent;
            editBtn.AccentColor = Theme.Accent;
            cpuRing.AccentColor = Theme.Accent;
            gpuRing.AccentColor = Theme.Accent;
            radar.AccentColor = Theme.Accent;
            ramArc.AccentColor = Theme.Accent;
            coreMap.Accent = Theme.Accent;
            stateLbl.ForeColor = lastBoosted ? Theme.Accent : Theme.Sub;
            Invalidate(true);
        }

        /// <summary>悬停说明跟着当前模式走。</summary>
        private void RefreshModeText()
        {
            string key = modeIndex == 1 ? "boost.mode.beast.desc"
                : (modeIndex == 2 ? "boost.mode.custom.desc" : "boost.mode.balanced.desc");
            tips.SetToolTip(modeCard, I18n.T(key));
            tips.SetToolTip(mainBtn, I18n.T("boost.hint.short"));
            tips.SetToolTip(modeCard, I18n.T(key));
        }

        // ---------------- 状态 ----------------

        private void SyncChips()
        {
            BoostPlan p = Host.St.Plan();
            chips.On = new bool[] { p.Priority, p.PowerPlan, p.Timer, p.Dvr };
            bool boosting = Host.Boost != null && Host.Boost.Active;
            chips.Boosting = boosting;
            BoostResult res = ReadLastBoostResult(Host.StateHub);
            lastChipResult = res;
            if (boosting && res != null)
            {
                chips.Active = new bool[]
                {
                    res.PriorityOk > 0,
                    res.PowerOk > 0,
                    res.TimerOk > 0,
                    res.DvrOk > 0
                };
            }
            else if (boosting)
            {
                chips.Active = new bool[] { p.Priority, p.PowerPlan, p.Timer, p.Dvr };
            }
            else
            {
                chips.Active = new bool[4];
            }
            chips.Invalidate();
        }

        private static BoostResult ReadLastBoostResult(PagesStateHub hub)
        {
            if (hub == null) return null;
            Type t = hub.GetType();
            var prop = t.GetProperty("LastBoostResult",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (prop != null)
            {
                try { return prop.GetValue(hub, null) as BoostResult; }
                catch { return null; }
            }
            var field = t.GetField("LastBoostResult",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            if (field != null)
            {
                try { return field.GetValue(hub) as BoostResult; }
                catch { return null; }
            }
            return null;
        }

        public void SetBusy(bool busy)
        {
            mainBtn.Busy = busy;
            mainBtn.Text = busy ? I18n.T("boost.working")
                : (Host.Boost != null && Host.Boost.Active ? I18n.T("boost.restore") : I18n.T("boost.apply"));
            mainBtn.Enabled = true;
        }

        public void SetTrimBusy(bool busy) { trimBtn.Busy = busy; }

        /// <summary>锁定按钮文案:未锁定时提示可锁定,已锁定时显示进程名,再点解除。</summary>
        public void SyncPin()
        {
            string pin = Host.St.BoostPin ?? "";
            if (pin.Length == 0)
            {
                pinBtn.Text = I18n.T("boost.pin");
                pinBtn.Ghost = false;
                tips.SetToolTip(pinBtn, I18n.T("boost.pin.sub"));
            }
            else
            {
                // 按钮只有一半宽,长名字会被截断;名字放进气泡,按钮只留状态。
                pinBtn.Text = I18n.T("boost.pin.tag");
                pinBtn.Ghost = true;
                tips.SetToolTip(pinBtn, I18n.T("boost.pin.on", GameIdentity.FileStem(pin)) + "\n" + I18n.T("boost.pin.sub"));
            }
            pinBtn.Invalidate();
        }

        /// <summary>把本次加速的实际结果写进 Hero 的说明行;空串则收起该行。</summary>
        public void SetResult(string text)
        {
            hint.Text = text ?? "";
            hint.ForeColor = Theme.Text;
            hint.Visible = hint.Text.Length > 0;
            LayoutCards();
            Invalidate();
        }

        /// <summary>按引擎状态刷新按钮文案与状态行。</summary>
        public void SyncState()
        {
            bool active = Host.Boost != null && Host.Boost.Active;
            lastBoosted = active;
            stateLbl.Text = active ? I18n.T("boost.state.active") : I18n.T("boost.state.idle");
            stateLbl.ForeColor = active ? Theme.Accent : Theme.Sub;
            mainBtn.Text = active ? I18n.T("boost.restore") : I18n.T("boost.apply");
            SyncChips();
            Invalidate();
        }

        private void OnEditOptions()
        {
            BoostPlan p = Host.St.Plan();
            bool[] v = new bool[]
            {
                p.Priority, p.PowerPlan, p.Timer, p.Dvr,
                p.Memory, p.Background, p.Affinity, p.Irq, p.IdealCpu
            };
            int cores, level;
            string corePolicy;
            bool[] r = BoostDialog.Edit(FindForm(), v, Host.St.AffinityCores,
                Host.St.BoostPriorityLevel, Host.St.CorePolicy, out cores, out level, out corePolicy);
            if (r == null) return;

            Host.St.AffinityCores = cores;
            Host.St.ApplyCustom(r);
            Host.St.BoostPriorityLevel = level;
            Host.St.CorePolicy = corePolicy;
            Host.SaveSettingsSoon();

            // 手动挑完选项就落到自定义模式,配色同步转紫。
            modeIndex = 2;
            modes.SetSilent(2);
            ApplyAccent();
            RefreshModeText();
            SyncChips();
            Host.Toast(level <= 1 ? I18n.T("boost.prio.warn") : I18n.T("boost.mode.reboost"));
        }

        // ---------------- 每秒刷新 ----------------

        public override void Refresh(SysSample s)
        {
            if (s == null) return;

            bool active = Host.Boost != null && Host.Boost.Active;
            if (active != lastBoosted) { lastBoosted = active; SyncState(); }
            else if (ReadLastBoostResult(Host.StateHub) != lastChipResult) SyncChips();
            SyncReadiness();

            // 优先用识别出来的游戏名,识别不到再退回进程名,绝不留空。
            string det = s.GameTitle.Length > 0 ? s.GameTitle : s.GameName;
            string game = "";
            if (s.GameRecent) game = det;
            if (game.Length == 0 && active && Host.Boost.GameName.Length > 0) game = Host.Boost.GameName;
            if (game.Length == 0 && s.GameRecent) game = I18n.T("mon.game.generic");

            string sub;
            if (game.Length == 0) sub = I18n.T("boost.nogame.sub");
            else if (active)
            {
                // 加速中显示目标的可核对信息:进程名、PID、优先级档位、核心数、是否锁定。
                BoostEngine eng = Host.Boost;
                int lv = eng.PriorityLevel >= 0 ? eng.PriorityLevel : Host.St.BoostPriorityLevel;
                string target = eng.GameName.Length > 0 ? eng.GameName : (s.GameName.Length > 0 ? s.GameName : game);
                sub = I18n.T("boost.since", Since()) + "  ·  "
                    + I18n.T("boost.target.fmt", target, eng.GamePid, I18n.T(BoostEngine.PriorityKey(lv)));
                int coreN = Host.St.AffinityCores > 0 ? Host.St.AffinityCores
                    : CpuTopology.CoreCount(CpuTopology.AllMask());
                sub += "  ·  " + I18n.T("boost.target.cores", coreN);
                if (Host.St.BoostPin.Length > 0) sub += "  ·  " + I18n.T("boost.pin.tag");
            }
            else if (s.GameName.Length > 0) sub = s.GameName;
            else if (!MemEngine.IsAdmin) sub = I18n.T("boost.hint.admin");
            else sub = I18n.T("boost.hint.short");

            if (game != lastGame || sub != lastSub)
            {
                lastGame = game;
                lastSub = sub;
                gameLbl.Text = game.Length > 0 ? game : I18n.T("boost.nogame");
                gameLbl.ForeColor = Theme.Text;
                gameSub.Text = sub;
            }

            string threads = I18n.T("mon.threads", Environment.ProcessorCount);
            cpuRing.SetValue(s.Cpu < 0 ? 0 : s.Cpu / 100.0, s.Cpu < 0 ? I18n.T("mon.none") : threads);

            string gpuSub = I18n.T("mon.none");
            if (s.GpuFromWindows) gpuSub = I18n.T("mon.gpu.windows");
            else if (s.GpuTemp >= 0) gpuSub = s.GpuTemp.ToString("0") + "°C";
            else if (s.GpuName.Length > 0) gpuSub = Shorten(s.GpuName, 18);
            gpuRing.SetValue(s.Gpu < 0 ? 0 : s.Gpu / 100.0, gpuSub);

            radar.SetValues(new double[]
            {
                N01(s.Cpu / 100.0),
                N01(s.Gpu / 100.0),
                N01(s.RamPct / 100.0),
                // 参考图的第五轴是频率,和底栏「频率」一致,不再用帧率。
                s.GpuClock > 0 ? Math.Min(1.0, s.GpuClock / 3000.0) : 0,
                s.GpuTemp > 0 ? Math.Min(1.0, s.GpuTemp / 100.0) : 0
            });

            ramArc.SetValue(s.RamPct < 0 ? 0 : s.RamPct / 100.0, Fmt.Pair(s.RamUsed, s.RamTotal));

            strip.SetValues(new string[]
            {
                s.GpuTemp >= 0 ? s.GpuTemp.ToString("0") + "°C" : "—",
                s.GpuClock >= 0 ? s.GpuClock.ToString("0") + " MHz" : "—",
                s.GpuPower >= 0 ? s.GpuPower.ToString("0") + " W" : "—",
                !s.VramKnown ? "—" : s.VramAllAdapters
                    ? (s.VramUsed / 1073741824.0).ToString("0.0") + " GB · " + I18n.T("mon.vram.all")
                    : (s.VramUsed / 1073741824.0).ToString("0.0") + " / " +
                      (s.VramTotal / 1073741824.0).ToString("0.0") + " GB"
            });

            SyncPerf();
            SyncCoreMap();
            SyncRealBoost();
        }

        /// <summary>
        /// 实时加速状态：开关在设置页，状态统一读 PagesStateHub（boost-core §A4.2）。
        /// 仲裁者回填 DegradedReason 时显示"部分生效 + 原因"；lastReal 去重保持不变。
        /// </summary>
        private void SyncRealBoost()
        {
            PagesStateHub hub = Host.StateHub;
            bool on = hub != null && hub.RealBoostActive;
            string name = on && hub.RealBoostName.Length > 0 ? hub.RealBoostName : "—";
            bool degraded = on && (!hub.PowerEffective || !hub.TimerEffective || hub.DegradedReason.Length > 0);
            string text;
            if (!on) text = I18n.T("boost.real.off")
                + (hub != null && hub.DegradedReason.Length > 0 ? " · " + ReasonLabel(hub.DegradedReason) : "");
            else if (degraded)
                text = I18n.T("boost.real.partial", name, hub.RealBoostCount) + " · " + ReasonLabel(hub.DegradedReason);
            else text = I18n.T("boost.real.on", name, hub.RealBoostCount);

            if (text == lastReal) return;
            lastReal = text;
            realLbl.Text = text;
            realLbl.ForeColor = !on ? Theme.Faint : (degraded ? Theme.Warn : Theme.Accent);
        }

        private void ToggleRealBoost()
        {
            if (Host == null || Host.St == null) return;
            bool next = !Host.St.RealBoost;
            Host.St.RealBoost = next;
            Host.SaveSettingsSoon();
            if (Host.RealBoost != null)
            {
                if (next) Host.RealBoost.Start();
                else Host.RealBoost.Stop();
            }
            foreach (Control c in Host.Controls)
            {
                var sp = c as SettingsPage;
                if (sp != null) { sp.SyncRealBoost(); break; }
            }
            if (Host.StateHub != null) Host.StateHub.RefreshFromEngines(Host);
            lastReal = "";
            SyncRealBoost();
        }

        private void SyncReadiness()
        {
            string act = "";
            string msg = "";
            string btn = "";
            if (!MemEngine.IsAdmin)
            {
                act = "admin";
                msg = I18n.T("boost.ready_admin");
                btn = I18n.T("boost.ready_admin_btn");
            }
            else if (FpsEngine.InstalledForUi == false)
            {
                act = "fps";
                msg = I18n.T("boost.ready_fps");
                btn = I18n.T("boost.ready_fps_btn");
            }
            else if (Host != null && Host.St != null && Host.St.MyGames.Count == 0)
            {
                act = "games";
                msg = I18n.T("boost.ready_games");
                btn = I18n.T("boost.ready_games_btn");
            }

            if (act != readyAction)
            {
                readyAction = act;
                readyDismissed = false;
            }
            bool show = act.Length > 0 && !readyDismissed;
            if (show)
            {
                if (readyLbl.Text != msg) readyLbl.Text = msg;
                if (readyBtn.Text != btn) readyBtn.Text = btn;
            }
            if (readyCard.Visible != show)
            {
                readyCard.Visible = show;
                LayoutCards();
            }
        }

        private void OnReadyAction()
        {
            if (readyAction == "admin") MemEngine.RestartElevated("");
            else if (readyAction == "fps") Host.DownloadPresentMon();
            else if (readyAction == "games") JumpToGames();
        }

        private void JumpToGames()
        {
            if (Host == null) return;
            foreach (Control c in Host.Controls)
            {
                var seg = c as Segmented;
                if (seg != null && seg.Items != null && seg.Items.Length >= 2)
                {
                    seg.Selected = 1;
                    return;
                }
            }
        }

        /// <summary>
        /// 降级原因来自系统层（可能是 "power-denied,timer-denied" 这样的组合串）。
        /// 按片段映射成中英文案，未知原因按通用的"部分优化项未生效"展示，不硬编码英文。
        /// </summary>
        private static string ReasonLabel(string reason)
        {
            string r = (reason ?? "").ToLowerInvariant();
            if (r.Length == 0) return I18n.T("boost.real.reason.partial");
            var labels = new List<string>();
            if (r.IndexOf("pending-recovery", StringComparison.Ordinal) >= 0) labels.Add(I18n.T("boost.journal.unreadable"));
            if (r.IndexOf("journal-write", StringComparison.Ordinal) >= 0) labels.Add(I18n.T("boost.journal.write"));
            if (r.IndexOf("watchdog-unavailable", StringComparison.Ordinal) >= 0) labels.Add(I18n.T("boost.watchdog"));
            if (r.IndexOf("power", StringComparison.Ordinal) >= 0)
                labels.Add(I18n.T("boost.real.reason.power"));
            if (r.IndexOf("timer", StringComparison.Ordinal) >= 0)
                labels.Add(I18n.T("boost.real.reason.timer"));
            if (labels.Count == 0) labels.Add(I18n.T("boost.real.reason.partial"));
            return string.Join(" · ", labels.ToArray());
        }

        /// <summary>加速后的帧率对比:拿到结果才显示,平时不占位。</summary>
        private void SyncPerf()
        {
            string t = Host.Perf != null ? Host.Perf.Text() : "";
            if (perfLbl.Text != t) perfLbl.Text = t;
            perfLbl.Visible = t.Length > 0;
        }

        /// <summary>核心带:标出 P/E、CCD 间隔,以及游戏实际占用的核心。</summary>
        private void SyncCoreMap()
        {
            CpuCore[] cores = CpuTopology.Cores();
            bool boosting = Host.Boost != null && Host.Boost.Active;
            long mask = boosting ? Host.Boost.AffinityMask : 0;
            // 核心数选「全部」时不写亲和掩码,但界面不能因此变成一整条暗带——
            // 那看起来像没生效。全部可用同样算生效,按全部核心点亮。
            bool allCores = boosting && mask == 0;
            if (allCores) mask = CpuTopology.AllMask();
            bool active = boosting && mask != 0;
            // 只有真正参与加速的核心才亮;未加速时整条保持中性灰。
            coreMap.UsedMask = active ? mask : 0;
            coreMap.Mode = allCores ? 1 : (active ? Host.Boost.AffinityMode : 0);

            string cap = "";
            if (cores.Length > 0)
            {
                int p = 0, e = 0;
                for (int i = 0; i < cores.Length; i++)
                {
                    if (cores[i].Efficient) e++; else p++;
                }
                cap = e > 0 ? I18n.T("core.summary", p, e) : I18n.T("core.summary.plain", cores.Length);
                if (allCores)
                {
                    cap += " · " + I18n.T("core.all");
                }
                else if (active)
                {
                    int used = CpuTopology.CoreCount(Host.Boost.AffinityMask);
                    string how = I18n.T(Host.Boost.AffinityMode == 1 ? "core.soft" : "core.hard");
                    cap += " · " + I18n.T("core.assigned", used, how);
                }
            }
            // boost-core §B3.2 第 5 条：核心带追加当前 corePolicy 与理想核信息，
            // 数据来自唯一状态源；系统层还没提供快照时 Hub 给默认值/跳过。
            PagesStateHub hub = Host.StateHub;
            if (hub != null)
            {
                string policyKey = "core.policy." + hub.CorePolicy;
                string policy = I18n.T(policyKey);
                if (policy == policyKey) policy = I18n.T("core.policy.auto");
                cap += " · " + I18n.T("core.policy", policy);
                if (hub.IdealCpu >= 0) cap += " · " + I18n.T("core.ideal", hub.IdealCpu.ToString());
            }
            if (coreMap.Caption != cap) coreMap.Caption = cap;
        }

        private static double N01(double v)
        {
            if (v < 0) return 0;
            return v > 1 ? 1 : v;
        }

        private string Since()
        {
            if (Host.Boost == null || Host.Boost.StartedAt == DateTime.MinValue) return "0:00";
            TimeSpan t = DateTime.Now - Host.Boost.StartedAt;
            if (t.TotalSeconds < 0) t = TimeSpan.Zero;
            return ((int)t.TotalMinutes).ToString() + ":" + t.Seconds.ToString("00");
        }

        private static string Shorten(string s, int max)
        {
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        // ---------------- 布局 ----------------

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        private void LayoutCards()
        {
            if (Width <= 0 || Height <= 0) return;
            // 页面外距由主窗口统一给 24,这里不再叠加:其它页的卡片都是贴着页面排的,
            // 加速页多一层内缩会让切页时整块内容左右跳 24 像素。
            int pad = 0;
            int heroGap = Ui.Px(16), bodyGap = Ui.Px(10), modeGap = Ui.Px(12);
            int heroH = Ui.Px(155);
            int stripH = Ui.Px(45);
            int modeH = Ui.Px(64);
            int bodyW = Width - pad * 2;
            int y = pad;

            if (readyCard.Visible)
            {
                int readyH = Ui.Px(38);
                readyCard.SetBounds(pad, y, bodyW, readyH);
                int rp = Ui.Px(14);
                int dotSz = Ui.Px(7);
                int closeW = Ui.Px(26);
                int btnW0 = Math.Max(Ui.Px(88),
                    TextRenderer.MeasureText(readyBtn.Text, Theme.F(8.5f, FontStyle.Bold)).Width + Ui.Px(24));
                readyDot.SetBounds(rp, (readyH - dotSz) / 2, dotSz, dotSz);
                readyDismiss.SetBounds(bodyW - rp - closeW, (readyH - Ui.Px(24)) / 2, closeW, Ui.Px(24));
                readyBtn.SetBounds(readyDismiss.Left - Ui.Px(8) - btnW0, (readyH - Ui.Px(26)) / 2, btnW0, Ui.Px(26));
                int lblX = readyDot.Right + Ui.Px(8);
                readyLbl.SetBounds(lblX, 0, Math.Max(Ui.Px(60), readyBtn.Left - lblX - Ui.Px(8)), readyH);
                y += readyH + Ui.Px(10);
            }

            hero.SetBounds(pad, y, bodyW, heroH);
            y += heroH + heroGap;

            int dashH = Math.Max(Ui.Px(200), Height - y - stripH - modeH - bodyGap - modeGap);
            int gaugeW = (int)Math.Round(bodyW * 0.30f);
            int cw = bodyW - gaugeW * 2 - bodyGap * 2;

            cpuCard.SetBounds(pad, y, gaugeW, dashH);
            gpuCard.SetBounds(pad + bodyW - gaugeW, y, gaugeW, dashH);

            int cx = pad + gaugeW + bodyGap;
            // 默认尺寸下雷达 188、间距 10、内存 132,和参考图一致。
            int radarH = (int)Math.Round(dashH * 0.57f);
            radarCard.SetBounds(cx, y, cw, radarH);

            int bottomY = y + radarH + bodyGap;
            int bottomH = dashH - radarH - bodyGap;
            ramCard.SetBounds(cx, bottomY, cw, bottomH);

            y += dashH + bodyGap;
            stripCard.SetBounds(pad, y, bodyW, stripH);
            y += stripH + modeGap;
            modeCard.SetBounds(pad, y, bodyW, modeH);

            // Hero 内部:左列文字,右侧是一键加速组合。
            int hp = Ui.Px(20);
            int btnW = Math.Max(Ui.Px(210), Math.Min(Ui.Px(270), bodyW / 3));
            int btnX = bodyW - hp - btnW;
            int textW = Math.Max(Ui.Px(180), btnX - hp - Ui.Px(14));

            stateLbl.SetBounds(hp, Ui.Px(12), Ui.Px(120), Ui.Px(18));
            // 常驻加速状态紧跟在「未加速」右侧,同一行显示两个加速状态。
            int realW = Math.Max(Ui.Px(90), textW - Ui.Px(124));
            realLbl.SetBounds(hp + Ui.Px(124), Ui.Px(12), realW, Ui.Px(18));
            // 标题 / 副标题 / 标签 / 核心条各留一段均等的呼吸间距。
            gameLbl.SetBounds(hp, Ui.Px(30), textW, Ui.Px(34));
            gameSub.SetBounds(hp, Ui.Px(65), textW, Ui.Px(16));
            chips.SetBounds(hp, Ui.Px(84), textW, Ui.Px(18));
            perfLbl.SetBounds(hp, Ui.Px(103), textW, Ui.Px(13));
            coreMap.SetBounds(hp, Ui.Px(116), textW, Math.Max(Ui.Px(34), heroH - Ui.Px(120)));

            strip.SetBounds(Ui.Px(15), 0, bodyW - Ui.Px(30), stripH);
            // 右列:一键加速 + "自动优化"文字标签和开关并排,下面依次是内存整理与锁定游戏。
            int btnH = Ui.Px(45);
            int trimH = Ui.Px(25);
            int pinH = Ui.Px(22);
            int tgW = Ui.Px(54);
            int lblW = Ui.Px(60);
            int btnBlockH = btnH + Ui.Px(11) + trimH + Ui.Px(8) + pinH;
            int by0 = Math.Max(Ui.Px(8), (heroH - btnBlockH) / 2);
            mainBtn.SetBounds(btnX, by0, btnW - tgW - lblW - Ui.Px(8), btnH);
            autoLbl.SetBounds(btnX + btnW - tgW - lblW, by0, lblW, btnH);
            tgAuto.SetBounds(btnX + btnW - tgW, by0, tgW, btnH);
            trimBtn.SetBounds(btnX, by0 + btnH + Ui.Px(11), btnW, trimH);
            int pinY = by0 + btnH + Ui.Px(11) + trimH + Ui.Px(8);
            int pinW = (btnW - Ui.Px(8)) / 2;
            pinBtn.SetBounds(btnX, pinY, pinW, pinH);
            negBtn.SetBounds(btnX + pinW + Ui.Px(8), pinY, btnW - pinW - Ui.Px(8), pinH);
            int hintY = pinY + pinH + Ui.Px(2);
            // 结果行至少留 16 高(8.5pt 一行的高度),否则最后一行字会被卡片下沿压掉。
            hint.SetBounds(btnX, hintY, btnW, Math.Max(Ui.Px(16), heroH - hintY - Ui.Px(4)));

            // 两侧大圆表(刻度盘已包含标题)
            cpuRing.SetBounds(Ui.Px(4), Ui.Px(6), gaugeW - Ui.Px(8), dashH - Ui.Px(12));
            gpuRing.SetBounds(Ui.Px(4), Ui.Px(6), gaugeW - Ui.Px(8), dashH - Ui.Px(12));

            radar.SetBounds(Ui.Px(8), Ui.Px(6), cw - Ui.Px(16), radarH - Ui.Px(12));
            // 弧表按 5px 内缩:再靠外的话,控件方角会顶到卡片圆角外,露出一个白直角。
            ramArc.SetBounds(Ui.Px(5), Ui.Px(5), cw - Ui.Px(10), Math.Max(Ui.Px(90), bottomH - Ui.Px(10)));

            // 底部模式条:三种模式三等分铺满整张卡,野兽正好居中;编辑选项压在“自定义”块右端。
            int mp = Ui.Px(16);
            // 小一点:22 高的胶囊,只占自定义块右端一小段。
            int ebW = Ui.Px(64);
            int ebH = Ui.Px(22);
            int ebRight = Ui.Px(12);
            int modesW = bodyW - mp * 2;
            // TabBar 内文字垂直居中(中心=高/2)、下划线贴底(高-6)。可见内容重心
            // 比控件中心低约 1/4,所以不能让控件贴卡片底——否则文字上方留白 ~29px、
            // 下划线下方只剩 ~10px,整块看起来下沉。上移到固定小边距,让上下留白相等。
            int modesY = Ui.Px(4);
            modes.SetBounds(mp, modesY, modesW, Ui.Px(48));
            editBtn.SetBounds(mp + modesW - ebRight - ebW, modesY + (Ui.Px(48) - ebH) / 2, ebW, ebH);
            // 预留位在布局里一次算定,不随模式显隐变化:切到自定义时文字不会左右跳。
            modes.LastItemInset = ebRight + ebW + Ui.Px(8);
        }

        private static Card NewCard()
        {
            var c = new Card();
            // 卡片自身用卡片色:子控件继承同一个 BackColor,自绘标签铺底时才不会打出方块。
            c.BackColor = Theme.Card;
            return c;
        }

        /// <summary>Hero 里的状态胶囊:亮起的是当前模式真正生效的优化项。</summary>
        private sealed class ChipStrip : Ctl
        {
            public string[] Labels = new string[0];
            public bool[] On = new bool[0];
            public bool[] Active = new bool[0];
            public bool Boosting;
            public Color Accent = Color.Empty;

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Prep(g);
                if (Labels.Length == 0 || Width <= 0) return;

                Color acc = Accent.A == 0 ? Theme.Accent : Accent;
                float h = Math.Min(Height, Ui.Fp(22));
                float y = (Height - h) / 2f;
                float dot = Ui.Fp(5f);
                float gap = Ui.Fp(7);
                float x = 0;
                Font f = Theme.F(8f, FontStyle.Regular);

                for (int i = 0; i < Labels.Length; i++)
                {
                    bool planned = i < On.Length && On[i];
                    bool active = Boosting && i < Active.Length && Active[i];
                    bool skipped = Boosting && planned && !active;
                    System.Drawing.Size tsz = TextRenderer.MeasureText(Labels[i], f);
                    float w = tsz.Width + dot + Ui.Fp(22);
                    if (x + w > Width) break;

                    var r = new RectangleF(x, y, w, h);
                    float dy = r.Y + (h - dot) / 2f;
                    if (active)
                    {
                        using (var b = new SolidBrush(acc))
                            g.FillRectangle(b, r.X + Ui.Fp(4), dy, dot, dot);
                    }
                    else if (skipped)
                    {
                        using (var b = new SolidBrush(Theme.Warn))
                            g.FillRectangle(b, r.X + Ui.Fp(4), dy, dot, dot);
                    }
                    else if (planned)
                    {
                        using (var pen = new Pen(Theme.Mix(acc, Theme.Sub, 0.45f), 1.2f))
                            g.DrawRectangle(pen, r.X + Ui.Fp(4), dy, dot, dot);
                    }
                    else
                    {
                        using (var b = new SolidBrush(Theme.Faint))
                            g.FillRectangle(b, r.X + Ui.Fp(4), dy, dot, dot);
                    }

                    Color fg = active ? Theme.Mix(Theme.Sub, acc, 0.55f)
                        : (skipped ? Theme.Warn : (planned ? Theme.Sub : Theme.Faint));
                    TextRenderer.DrawText(g, Labels[i], f,
                        Rectangle.Round(new RectangleF(r.X + Ui.Fp(4) + dot + Ui.Fp(6), r.Y, r.Width - (Ui.Fp(4) + dot + Ui.Fp(6)) - Ui.Fp(8), h)),
                        fg,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                    x += w + gap;
                }
            }
        }

        /// <summary>Hero 里的核心带:P/E 分色、CCD 之间留缝、游戏占用高亮。</summary>
        private sealed class CoreMap : Ctl
        {
            private long usedMask;
            private int mode;
            private string caption = "";
            public Color Accent = Color.Empty;

            public long UsedMask
            {
                get { return usedMask; }
                set { if (usedMask != value) { usedMask = value; Invalidate(); } }
            }

            public int Mode
            {
                get { return mode; }
                set { if (mode != value) { mode = value; Invalidate(); } }
            }

            public string Caption
            {
                get { return caption; }
                set { if (caption != value) { caption = value ?? ""; Invalidate(); } }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Prep(g);
                if (Width <= 0 || Height <= 0) return;

                CpuCore[] cores = CpuTopology.Cores();
                int capH = Ui.Px(15);
                int capGap = Ui.Px(6);
                // 核心条与控制条下方说明之间留固定间距,文字不再贴着色块。
                float bandH = Height - capH - capGap;
                float capY = Height - capH;
                Color acc = Accent.A == 0 ? Theme.Accent : Accent;

                // 每个物理核心一格;末级缓存编号变化处多留一段缝,CCD 边界一眼可见。
                if (cores.Length > 0 && bandH >= Ui.Px(6))
                {
                    float gap = Ui.Fp(2);
                    float total = 0;
                    for (int i = 1; i < cores.Length; i++)
                        total += cores[i].Llc != cores[i - 1].Llc ? gap * 3 : gap;
                    float[] weights = { 1.00f, 1.10f, 0.94f, 1.04f, 0.86f, 1.10f, 0.91f, 1.00f,
                                        1.05f, 1.04f, 0.96f, 1.10f, 1.08f, 0.96f, 1.09f, 0.94f };
                    float weightSum = 0;
                    for (int i = 0; i < cores.Length; i++) weightSum += weights[i % weights.Length];
                    float unit = (Width - total) / weightSum;
                    Color[] idleLight = {
                        Theme.Hex("#D9D3CC"), Theme.Hex("#E2DCD5"), Theme.Hex("#E4DED8"), Theme.Hex("#E6E0DA"),
                        Theme.Hex("#CCC6BD"), Theme.Hex("#EAE4DD"), Theme.Hex("#DFD8D1"), Theme.Hex("#E5DFD7"),
                        Theme.Hex("#E3DCD4"), Theme.Hex("#DCD7D0"), Theme.Hex("#DBD5CE"), Theme.Hex("#DFD9D0"),
                        Theme.Hex("#DFD8D1"), Theme.Hex("#DBD6CD"), Theme.Hex("#D3CEC5"), Theme.Hex("#D1CCC3") };
                    Color[] idleDark = {
                        Theme.Hex("#2B2A28"), Theme.Hex("#2E2C2B"), Theme.Hex("#302F2E"), Theme.Hex("#323030"),
                        Theme.Hex("#222220"), Theme.Hex("#373635"), Theme.Hex("#2D2C2C"), Theme.Hex("#2E2D2A"),
                        Theme.Hex("#312F2F"), Theme.Hex("#2B2A28"), Theme.Hex("#2B2A29"), Theme.Hex("#292827"),
                        Theme.Hex("#2B2A29"), Theme.Hex("#2A2926"), Theme.Hex("#252422"), Theme.Hex("#272625") };

                    float x = 0;
                    float radius = Math.Min(Ui.Fp(4), bandH * 0.28f);
                    for (int i = 0; i < cores.Length; i++)
                    {
                        if (i > 0) x += cores[i].Llc != cores[i - 1].Llc ? gap * 3 : gap;
                        float cell = Math.Max(Ui.Fp(2), unit * weights[i % weights.Length]);

                        bool used = UsedMask != 0 && (cores[i].Mask & UsedMask) != 0;
                        Color fill;
                        if (used)
                        {
                            // 正在参与加速的核心用饱和朱砂,和未使用的灰格拉开明显差距。
                            fill = Mode == 1 ? Theme.Mix(acc, Color.White, 0.10f)
                                             : Theme.Mix(acc, Color.White, Theme.Dark ? 0.16f : 0.04f);
                            if (Theme.Dark) fill = Theme.Mix(fill, Color.White, 0.08f);
                        }
                        else fill = Theme.Dark ? idleDark[i % idleDark.Length] : idleLight[i % idleLight.Length];

                        var cellRect = new RectangleF(x, 0, cell, bandH);
                        Ui.Fill(g, cellRect, radius, fill);
                        if (used)
                        {
                            // 一圈很淡的高光边,让亮点更"发光"但仍贴合卡片。
                            Ui.Stroke(g, cellRect, radius,
                                Theme.Alpha(Color.White, Theme.Dark ? 80 : 130), 1f);
                        }
                        x += cell;
                    }
                }

                if (Caption.Length > 0)
                {
                    TextRenderer.DrawText(g, Caption, Theme.F(8f, FontStyle.Regular),
                        new Rectangle(0, (int)capY, Width, capH), Theme.Sub,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }
        }

        /// <summary>顶部主卡:角标和缝线由 Card 统一绘制,这里只保留模式强调色引用。</summary>
        private sealed class HeroCard : Card
        {
            public Color Accent = Color.Empty;
        }

        /// <summary>显卡传感器条:四列小标题 + 数值。</summary>
        private sealed class InfoStrip : Ctl
        {
            public string[] Caps = new string[0];
            public string[] Vals = new string[0];

            public void SetValues(string[] v)
            {
                Vals = v;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Prep(g);
                if (Caps.Length == 0) return;

                float w = (float)Width / Caps.Length;
                for (int i = 0; i < Caps.Length; i++)
                {
                    var capR = new Rectangle((int)(i * w), 0, (int)w, (int)(Height * 0.44f));
                    var valR = new Rectangle((int)(i * w), (int)(Height * 0.40f), (int)w, (int)(Height * 0.60f));
                    TextRenderer.DrawText(g, Caps[i], Theme.F(8f, FontStyle.Regular), capR, Theme.Sub,
                        Ui.Flags(ContentAlignment.MiddleCenter, false));
                    TextRenderer.DrawText(g, Vals.Length > i ? Vals[i] : "—", Theme.Num(11f), valR, Theme.Text,
                        Ui.Flags(ContentAlignment.MiddleCenter, false));

                    if (i > 0)
                    {
                        int lx = (int)(i * w);
                        using (var pen = new Pen(Theme.Alpha(Theme.Border, Theme.Dark ? 170 : 220), 1f))
                            g.DrawLine(pen, lx, Height * 0.2f, lx, Height * 0.8f);
                    }
                }
            }
        }
    }

    // =====================================================================
    //  叠加层页
    // =====================================================================
    public class OverlayPage : Page
    {
        private readonly Card ovCard, rtssCard, itemCard, hintCard, prevCard;
        private readonly TextLabel ovTitle, onTitle, onSub, lockTitle, lockSub, hotkey;
        private readonly TextLabel styleTitle, backdropTitle, themeTitle, cornerTitle, itemTitle, itemNote, hintTitle, prevTitle, statusLbl;
        private readonly TextLabel rtssTitle, rtssSub;
        // RTSS 接管叠加层时换成这张卡:只放 RTSS OSD 的样式,自绘那套设置全部收起。
        private readonly TextLabel rtssCardTitle, rtssCardSub, rtssColorTitle, rtssLayoutTitle, rtssNote;
        private readonly TextLabel rtssOnTitle, rtssOnSub;
        private readonly Toggle rtssOnToggle;
        private readonly Slider rtssScale;
        private readonly Segmented rtssColor, rtssLayout;
        private bool rtssMode;
        private readonly Toggle onToggle, lockToggle, rtssToggle;
        // RTSS 没装/没开时,这一行右边多一个「安装 / 启动」按钮,设置页里就能装好。
        private readonly FlatButton rtssBtn;
        private bool rtssBusy;
        // 与设置页一致:进度只记字段,整行文案统一渲染,避免停在“97% + 已安装”。
        private int rtssPercent;
        private string rtssStage = "";
        private readonly Segmented style, backdrop, theme, corner;
        private readonly Slider scale;
        private readonly OverlayPreview preview;

        public override void Warm()
        {
            if (preview != null) preview.Warm();
        }
        private readonly Chip[] chips = new Chip[10];
        private readonly ToolTip rtssTip;

        private static readonly string[] ItemKeys =
        {
            "fps", "low", "frametime", "cpu", "gpu", "gputemp", "ram", "rampct", "clock", "session"
        };
        private static readonly string[] CornerKeys = { "auto", "tl", "tr", "bl", "br" };
        private static readonly string[] BackdropKeys = { "hud", "subtle", "none" };
        private static readonly string[] ThemeKeys = OverlayPalette.ThemeKeys;

        public OverlayPage(MainForm host) : base(host)
        {
            ovCard = NewCard();
            rtssCard = NewCard();
            itemCard = NewCard();
            hintCard = NewCard();
            prevCard = NewCard();

            ovTitle = Header(I18n.T("ov.title"));
            onTitle = RowTitle(I18n.T("ov.on"));
            onSub = RowSub(I18n.T("ov.on.sub"));

            onToggle = new Toggle();
            onToggle.SetSilent(host.EffectiveOverlayOn);
            onToggle.CheckedChanged += delegate
            {
                if (Host.EffectiveOverlayOn == onToggle.Checked) return;
                if (rtssOnToggle != null) rtssOnToggle.SetSilent(onToggle.Checked);
                Host.ToggleOverlay();
            };

            styleTitle = RowTitle(I18n.T("ov.style"));
            style = new Segmented();
            style.Items = new string[] { I18n.T("ov.style.h"), I18n.T("ov.style.v"), I18n.T("ov.style.mini") };
            style.SetSilent(StyleIndex(host.St.OverlayStyle));
            style.Changed += delegate
            {
                string key = StyleKey(style.Selected);
                bool changed = Host.St.OverlayStyle != key;
                Host.St.OverlayStyle = key;
                // 每一种样式的默认摆位不同(横向居中 / 竖向靠左 / 简洁居中),
                // 换样式就把上次拖动保存的坐标清掉,让它按新样式重新摆放。
                // P1：OverlayKeepPos=true 时保留用户拖动后的位置。
                if (changed && !Host.St.OverlayKeepPos) { Host.St.OverlayX = -1; Host.St.OverlayY = -1; }
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            backdropTitle = RowTitle(I18n.T("ov.backdrop"));
            backdrop = new Segmented();
            backdrop.Items = new string[]
            {
                I18n.T("ov.backdrop.hud"), I18n.T("ov.backdrop.subtle"), I18n.T("ov.backdrop.none")
            };
            backdrop.SetSilent(BackdropIndex(host.St.OverlayBackdrop));
            backdrop.Changed += delegate
            {
                string key = BackdropKeys[backdrop.Selected];
                if (Host.St.OverlayBackdrop == key) return;
                Host.St.OverlayBackdrop = key;
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            themeTitle = RowTitle(I18n.T("ov.theme"));
            theme = new Segmented();
            theme.Items = new string[]
            {
                I18n.T("ov.theme.cinnabar"), I18n.T("ov.theme.green"),
                I18n.T("ov.theme.pink"), I18n.T("ov.theme.cyan"), I18n.T("ov.theme.mono"),
                I18n.T("ov.theme.custom")
            };
            theme.SetSilent(ThemeIndex(host.St.OverlayTheme));
            theme.Changed += delegate
            {
                string key = ThemeKeys[theme.Selected];
                // 自定义项交给 Clicked:这样已经在“调色”时再点一次也能重新打开面板。
                if (key == "custom") return;
                if (Host.St.OverlayTheme == key) return;
                Host.St.OverlayTheme = key;
                if (rtssColor != null) rtssColor.SetSilent(theme.Selected);
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };
            theme.Clicked += delegate(int i)
            {
                if (i == ThemeKeys.Length - 1) UseCustomColors();
            };

            scale = new Slider();
            scale.Min = 70;
            scale.Max = 200;
            scale.Unit = "%";
            scale.Label = I18n.T("ov.scale");
            scale.SetSilent((int)Math.Round(host.St.OverlayScale * 100));
            scale.Changed += delegate
            {
                Host.St.OverlayScale = scale.Value / 100.0;
                Host.SaveSettingsSoon();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            cornerTitle = RowTitle(I18n.T("ov.corner"));
            corner = new Segmented();
            corner.Items = new string[]
            {
                I18n.T("ov.corner.auto"), I18n.T("ov.corner.tl"), I18n.T("ov.corner.tr"),
                I18n.T("ov.corner.bl"), I18n.T("ov.corner.br")
            };
            corner.SetSilent(CornerIndex(host.St.OverlayCorner));
            corner.Changed += delegate
            {
                string key = CornerKeys[corner.Selected];
                if (Host.St.OverlayCorner == key) return;
                Host.St.OverlayCorner = key;
                // 固定角位时坐标不再使用;清掉旧的拖动坐标,回到"自动"时也会重新按样式摆位。
                // P1：开启“保留位置”后不清坐标，切换角位仍沿用当前拖动位置。
                if (!Host.St.OverlayKeepPos) { Host.St.OverlayX = -1; Host.St.OverlayY = -1; }
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            lockTitle = RowTitle(I18n.T("ov.lock"));
            lockSub = RowSub(I18n.T("ov.lock.sub"));
            lockToggle = new Toggle();
            lockToggle.SetSilent(host.St.OverlayLocked);
            lockToggle.CheckedChanged += delegate
            {
                Host.St.OverlayLocked = lockToggle.Checked;
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                // 桌面状态下解锁时立刻唤出叠加层供拖动，重新锁定时自动收起。
                Host.SyncOverlay();
            };

            hotkey = new TextLabel();
            hotkey.Size = 8.5f;
            hotkey.ForeColor = Theme.Faint;
            hotkey.Wrap = true;
            hotkey.Align = ContentAlignment.TopLeft;
            hotkey.Text = I18n.T("ov.hotkey");

            // RTSS 在跑的时候叠加层整个交给它的 OSD,没装/没开也能正常用自绘。
            rtssTitle = RowTitle(I18n.T("ov.rtss"));
            rtssSub = RowSub(I18n.T("ov.rtss.sub"));
            rtssSub.Ellipsis = true;
            rtssToggle = new Toggle();
            rtssToggle.SetSilent(host.St.RtssOsd);
            rtssToggle.CheckedChanged += delegate
            {
                if (Host.St.RtssOsd == rtssToggle.Checked) return;
                Host.St.RtssOsd = rtssToggle.Checked;
                Host.St.Save();
                if (Host.St.RtssOsd)
                {
                    if (Host.Ov != null) Host.Ov.ApplySettings();
                }
                else
                {
                    // 立即切回内置 HUD；不等下一次采样或另一次设置变化。
                    Rtss.Clear();
                    if (Host.Ov != null) Host.Ov.ApplySettings();
                }
                UpdateRtssSub();
                UpdateRtssMode();
            };
            rtssTip = new ToolTip();
            rtssTip.SetToolTip(rtssTitle, I18n.T("ov.rtss.tip"));
            rtssTip.SetToolTip(rtssSub, I18n.T("ov.rtss.tip"));

            rtssBtn = new FlatButton();
            rtssBtn.FontPt = 9f;
            rtssBtn.Click += delegate { OnRtssButton(); };

            ovCard.Controls.Add(ovTitle);
            ovCard.Controls.Add(onTitle);
            ovCard.Controls.Add(onSub);
            ovCard.Controls.Add(onToggle);
            ovCard.Controls.Add(styleTitle);
            ovCard.Controls.Add(style);
            ovCard.Controls.Add(backdropTitle);
            ovCard.Controls.Add(backdrop);
            ovCard.Controls.Add(themeTitle);
            ovCard.Controls.Add(theme);
            ovCard.Controls.Add(scale);
            ovCard.Controls.Add(cornerTitle);
            ovCard.Controls.Add(corner);
            ovCard.Controls.Add(lockTitle);
            ovCard.Controls.Add(lockSub);
            ovCard.Controls.Add(lockToggle);
            ovCard.Controls.Add(rtssTitle);
            ovCard.Controls.Add(rtssSub);
            ovCard.Controls.Add(rtssToggle);
            ovCard.Controls.Add(rtssBtn);

            // RTSS 接管叠加层时显示这张卡:字号/颜色/排版都以内嵌标签写进 OSD,
            // 用户不用再打开 RTSS 单独调。位置仍由 RTSS 的全局设置决定。
            rtssCardTitle = Header(I18n.T("ov.rtss.card"));
            rtssCardSub = RowSub(I18n.T("ov.rtss.card.sub"));
            rtssCardSub.Ellipsis = true;
            rtssCardSub.Wrap = false;

            // 换成 RTSS 卡也要能开关叠加层,不然进 RTSS 模式后这一页只剩样式可调。
            rtssOnTitle = RowTitle(I18n.T("ov.on"));
            rtssOnSub = RowSub(I18n.T("ov.rtss.on.sub"));
            rtssOnToggle = new Toggle();
            rtssOnToggle.SetSilent(host.EffectiveOverlayOn);
            rtssOnToggle.CheckedChanged += delegate
            {
                if (Host.EffectiveOverlayOn == rtssOnToggle.Checked) return;
                onToggle.SetSilent(rtssOnToggle.Checked);
                Host.ToggleOverlay();
            };

            rtssScale = new Slider();
            rtssScale.Min = 50;
            rtssScale.Max = 200;
            rtssScale.Unit = "%";
            rtssScale.Label = I18n.T("ov.rtss.scale");
            rtssScale.SetSilent(RtssScaleOf(host.St));
            rtssScale.Changed += delegate
            {
                // 50/100/200 在 RTSS 里有专用精灵,吸附到 25 的档位最清晰。
                int v = (int)Math.Round(rtssScale.Value / 25.0) * 25;
                if (v < 50) v = 50;
                if (v > 200) v = 200;
                rtssScale.Value = v;
                Host.St.RtssScale = v;
                Host.SaveSettingsSoon();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            rtssColorTitle = RowTitle(I18n.T("ov.theme"));
            rtssColor = new Segmented();
            rtssColor.Items = new string[]
            {
                I18n.T("ov.theme.cinnabar"), I18n.T("ov.theme.green"),
                I18n.T("ov.theme.pink"), I18n.T("ov.theme.cyan"), I18n.T("ov.theme.mono"),
                I18n.T("ov.theme.custom")
            };
            rtssColor.SetSilent(ThemeIndex(host.St.OverlayTheme));
            rtssColor.Changed += delegate
            {
                string key = ThemeKeys[rtssColor.Selected];
                if (key == "custom") return;
                if (Host.St.OverlayTheme == key) return;
                Host.St.OverlayTheme = key;
                if (theme != null) theme.SetSilent(rtssColor.Selected);
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };
            rtssColor.Clicked += delegate(int i)
            {
                if (i == ThemeKeys.Length - 1) UseCustomColors();
            };

            rtssLayoutTitle = RowTitle(I18n.T("ov.rtss.layout"));
            rtssLayout = new Segmented();
            rtssLayout.Items = new string[]
            {
                I18n.T("ov.rtss.layout.stack"), I18n.T("ov.rtss.layout.row")
            };
            rtssLayout.SetSilent(host.St.RtssStacked ? 0 : 1);
            rtssLayout.Changed += delegate
            {
                bool stacked = rtssLayout.Selected == 0;
                if (Host.St.RtssStacked == stacked) return;
                Host.St.RtssStacked = stacked;
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };

            rtssNote = new TextLabel();
            rtssNote.Size = 8.5f;
            rtssNote.ForeColor = Theme.Faint;
            rtssNote.Wrap = true;
            rtssNote.Align = ContentAlignment.TopLeft;
            rtssNote.Text = I18n.T("ov.rtss.note");

            rtssCard.Controls.Add(rtssCardTitle);
            rtssCard.Controls.Add(rtssCardSub);
            rtssCard.Controls.Add(rtssOnTitle);
            rtssCard.Controls.Add(rtssOnSub);
            rtssCard.Controls.Add(rtssOnToggle);
            rtssCard.Controls.Add(rtssScale);
            rtssCard.Controls.Add(rtssColorTitle);
            rtssCard.Controls.Add(rtssColor);
            rtssCard.Controls.Add(rtssLayoutTitle);
            rtssCard.Controls.Add(rtssLayout);
            rtssCard.Controls.Add(rtssNote);

            hintTitle = Header(I18n.T("ov.notes"));

            // 常驻状态行:独占全屏下叠加层其实被系统挡住了,Toast 又正好被游戏盖住,
            // 所以回到设置页时得有一句能一直看到的话,告诉用户现在是哪种情况、该怎么改。
            statusLbl = new TextLabel();
            statusLbl.Size = 9f;
            statusLbl.Style = FontStyle.Bold;
            statusLbl.ForeColor = Theme.Sub;
            statusLbl.Wrap = true;
            statusLbl.Align = ContentAlignment.TopLeft;
            statusLbl.Text = I18n.T("ov.status.idle");
            hintCard.Controls.Add(statusLbl);

            hintCard.Controls.Add(hintTitle);
            hintCard.Controls.Add(hotkey);

            itemTitle = Header(I18n.T("ov.items"));
            itemCard.Controls.Add(itemTitle);

            for (int i = 0; i < chips.Length; i++)
            {
                chips[i] = new Chip();
                chips[i].Text = I18n.T("ov.item." + ItemKeys[i]);
                chips[i].Selected = ItemValue(host.St, i);
                int idx = i;
                chips[i].Click += delegate
                {
                    chips[idx].Selected = !chips[idx].Selected;
                    chips[idx].Invalidate();
                    SetItem(Host.St, idx, chips[idx].Selected);
                    Host.St.Save();
                    if (Host.Ov != null) Host.Ov.ApplySettings();
                    preview.Invalidate();
                };
                itemCard.Controls.Add(chips[i]);
            }

            itemNote = new TextLabel();
            itemNote.Size = 8.5f;
            itemNote.ForeColor = Theme.Faint;
            itemNote.Wrap = true;
            itemNote.Align = ContentAlignment.TopLeft;
            itemNote.Text = I18n.T("ov.hint");
            hintCard.Controls.Add(itemNote);

            prevTitle = Header(I18n.T("ov.preview"));
            preview = new OverlayPreview(host.St);
            preview.BackColor = Theme.Card;
            prevCard.Controls.Add(prevTitle);
            prevCard.Controls.Add(preview);

            Controls.Add(ovCard);
            Controls.Add(rtssCard);
            Controls.Add(itemCard);
            Controls.Add(hintCard);
            Controls.Add(prevCard);

            LayoutCards();
            UpdateRtssSub();
            UpdateRtssMode();
        }

        private static Card NewCard()
        {
            var c = new Card();
            // 卡片自身用卡片色:子控件继承同一个 BackColor,
            // 自绘标签铺底时才不会在卡片上打出背景色的方块。
            c.BackColor = Theme.Card;
            return c;
        }

        private static TextLabel Header(string text)
        {
            var l = new TextLabel();
            // 与其它页的区块标题保持同一字号(行标题 9.8,区块标题 10.2)。
            l.Size = 10.2f;
            l.Style = FontStyle.Bold;
            l.ForeColor = Theme.Text;
            l.Text = text;
            return l;
        }

        private static TextLabel RowTitle(string text)
        {
            var l = new TextLabel();
            l.Size = 10f;
            l.Text = text;
            return l;
        }

        private static TextLabel RowSub(string text)
        {
            var l = new TextLabel();
            l.Size = 8.5f;
            l.ForeColor = Theme.Sub;
            l.Ellipsis = true;
            l.Text = text;
            return l;
        }

        private static int StyleIndex(string s)
        {
            if (s == "v") return 1;
            if (s == "mini") return 2;
            return 0;
        }

        private static string StyleKey(int i)
        {
            if (i == 1) return "v";
            if (i == 2) return "mini";
            return "h";
        }

        private static int CornerIndex(string s)
        {
            for (int i = 0; i < CornerKeys.Length; i++) if (CornerKeys[i] == s) return i;
            return 0;
        }

        private static int RtssScaleOf(Settings st)
        {
            int v = st.RtssScale;
            if (v < 50) v = 50;
            if (v > 200) v = 200;
            return v;
        }

        private static int BackdropIndex(string s)
        {
            for (int i = 0; i < BackdropKeys.Length; i++)
                if (string.Equals(BackdropKeys[i], s, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        /// <summary>切到“调色”：第一次先用当前预设填色，之后始终保留上次调好的颜色。</summary>
        private void UseCustomColors()
        {
            if (Host.St.OverlayTheme != "custom")
            {
                if (!Host.St.OvCustomReady)
                {
                    OverlayPalette.SeedCustom(Host.St, OverlayPalette.FromSettings(Host.St));
                    Host.St.OvCustomReady = true;
                }
                Host.St.OverlayTheme = "custom";
                Host.St.Save();
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            }
            if (theme != null) theme.SetSilent(ThemeIndex("custom"));
            if (rtssColor != null) rtssColor.SetSilent(ThemeIndex("custom"));
            OpenColorEditor();
        }

        private void OpenColorEditor()
        {
            Action live = delegate
            {
                if (Host.Ov != null) Host.Ov.ApplySettings();
                preview.Invalidate();
            };
            using (var dlg = new OverlayColorDialog(Host.St, live))
            {
                if (dlg.ShowDialog(Host) != DialogResult.OK)
                {
                    // 取消:对话框已回滚颜色,这里同步分段选择。
                    if (theme != null) theme.SetSilent(ThemeIndex(Host.St.OverlayTheme));
                    if (rtssColor != null) rtssColor.SetSilent(ThemeIndex(Host.St.OverlayTheme));
                    live();
                    return;
                }
                Host.St.OverlayTheme = "custom";
                Host.St.Save();
                live();
            }
        }

        private static int ThemeIndex(string s)
        {
            for (int i = 0; i < ThemeKeys.Length; i++)
                if (string.Equals(ThemeKeys[i], s, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        private static bool ItemValue(Settings st, int i)
        {
            switch (i)
            {
                case 0: return st.ShowFps;
                case 1: return st.ShowLow;
                case 2: return st.ShowFrameTime;
                case 3: return st.ShowCpu;
                case 4: return st.ShowGpu;
                case 5: return st.ShowGpuTemp;
                case 6: return st.ShowRam;
                case 7: return st.ShowRamPct;
                case 8: return st.ShowClock;
                default: return st.ShowSession;
            }
        }

        private static void SetItem(Settings st, int i, bool v)
        {
            switch (i)
            {
                case 0: st.ShowFps = v; break;
                case 1: st.ShowLow = v; break;
                case 2: st.ShowFrameTime = v; break;
                case 3: st.ShowCpu = v; break;
                case 4: st.ShowGpu = v; break;
                case 5: st.ShowGpuTemp = v; break;
                case 6: st.ShowRam = v; break;
                case 7: st.ShowRamPct = v; break;
                case 8: st.ShowClock = v; break;
                default: st.ShowSession = v; break;
            }
        }

        private string lastStatusText = "";
        private Color lastStatusColor = Color.Empty;
        // 这个游戏是否被关了「全屏优化」。每秒都去查进程路径 + 注册表没必要,
        // 按 pid 缓存,换游戏了自然重查。
        private int fsoPid = -1;
        private bool fsoOff;

        private bool FullscreenOptOff(int pid)
        {
            if (pid != fsoPid)
            {
                fsoPid = pid;
                fsoOff = pid > 0 && Compat.FullscreenOptOff(Compat.GameExePath(pid));
            }
            return fsoOff;
        }

        /// <summary>
        /// 常驻状态行:关闭 / 等待游戏 / 显示中 / 被独占全屏挡住。
        /// 独占全屏下叠加层确实上不了屏,Toast 又正好被游戏盖住,
        /// 回到这个页面时至少能一直看到原因和改法。
        /// </summary>
        public override void Refresh(SysSample s)
        {
            bool rtss = UpdateRtssMode();
            if (!rtss) UpdateRtssSub();
            if (statusLbl == null) return;
            bool on = Host.EffectiveOverlayOn;
            bool game = s != null && s.GamePid > 0;
            string name = s == null ? "" : (s.GameTitle.Length > 0 ? s.GameTitle : s.GameName);
            bool blocked = on && game && Monitor.IsExclusiveFullscreen(s.GamePid);

            string text;
            Color color;
            if (!on)
            {
                text = I18n.T("ov.status.off");
                color = Theme.Faint;
            }
            else if (blocked)
            {
                // 开着 RTSS 就不算"被挡住":同一份读数由 RTSS 注入游戏的
                // present 链去画,独占全屏照样看得到,不必再劝用户改显示模式。
                if (rtss)
                {
                    text = I18n.T("ov.status.exclusive.rtss", name.Length > 0 ? name : I18n.T("mon.game.generic"));
                    color = Theme.Accent;
                }
                else
                {
                    // 关掉「全屏优化」会让游戏的全屏变成真独占全屏。这时光改游戏显示模式
                    // 不够,还要把优化开关恢复,所以分成两条提示,别让用户白改。
                    text = I18n.T(FullscreenOptOff(s.GamePid) ? "ov.status.exclusive.fse" : "ov.status.exclusive");
                    color = Theme.Warn;
                }
            }
            else if (game)
            {
                text = I18n.T(rtss ? "ov.status.on.rtss" : "ov.status.on", name.Length > 0 ? name : I18n.T("mon.game.generic"));
                color = Theme.Accent;
            }
            else
            {
                text = I18n.T("ov.status.idle");
                color = Theme.Sub;
            }

            if (text == lastStatusText && color == lastStatusColor) return;
            lastStatusText = text;
            lastStatusColor = color;
            statusLbl.Text = text;
            statusLbl.ForeColor = color;
        }

        /// <summary>
        /// 叠加层现在由谁画:RTSS 在跑(且没被关掉)就整个交给它,设置卡也跟着换成
        /// RTSS 样式;否则还是 FrameForge 自己画。状态一变立刻换卡、换预览。
        /// </summary>
        private bool UpdateRtssMode()
        {
            if (ovCard == null || rtssCard == null) return false;
            bool on = Host.St.RtssOsd && Rtss.Running
                && (Host.Ov == null || !Host.Ov.RtssPublicationFailed);
            ovCard.Visible = !on;
            rtssCard.Visible = on;
            // 两张卡各有一个开关,切卡或快捷键切换时把状态对齐(SetSilent 不触发事件)。
            if (onToggle != null) onToggle.SetSilent(Host.EffectiveOverlayOn);
            if (rtssOnToggle != null) rtssOnToggle.SetSilent(Host.EffectiveOverlayOn);
            if (preview != null && preview.RtssMode != on)
            {
                preview.RtssMode = on;
                preview.Invalidate();
            }
            if (on != rtssMode)
            {
                rtssMode = on;
                LayoutCards();
            }
            return on;
        }

        /// <summary>RTSS 那一行的副标题:已连接 / 装了没开 / 没装,一眼看出有没有后备通道。</summary>
        private void UpdateRtssSub()
        {
            if (rtssSub == null) return;
            // 安装过程中只渲染进度,不去查共享内存(后台线程正在装)。
            if (rtssBusy)
            {
                UpdateRtssBusyRow();
                return;
            }
            UpdateRtssButton();
            if (!Host.St.RtssOsd)
            {
                rtssSub.Text = I18n.T("ov.rtss.sub");
                rtssSub.ForeColor = Theme.Sub;
                return;
            }
            if (Rtss.Running)
            {
                bool fallback = Host.Ov != null && Host.Ov.RtssPublicationFailed;
                rtssSub.Text = I18n.T(fallback ? "ov.rtss.fallback" : "ov.rtss.running");
                rtssSub.ForeColor = fallback ? Theme.Warn : Theme.Accent;
            }
            else if (Rtss.Installed)
            {
                rtssSub.Text = I18n.T("ov.rtss.installed");
                rtssSub.ForeColor = Theme.Warn;
            }
            else
            {
                // 没装不算错误:窗口化/无边框时自己的叠加层照常显示,这里只说明没有全屏后备。
                rtssSub.Text = I18n.T("ov.rtss.missing");
                rtssSub.ForeColor = Theme.Faint;
            }
        }

        /// <summary>安装中的这一行:按钮转圈,副标题走进度。</summary>
        private void UpdateRtssBusyRow()
        {
            if (rtssBtn != null)
            {
                bool show = Host.St.RtssOsd;
                if (show != rtssBtnShown)
                {
                    rtssBtnShown = show;
                    rtssBtn.Visible = show;
                    LayoutCards();
                }
                if (show)
                {
                    rtssBtn.Text = I18n.T("ov.rtss.installing");
                    rtssBtn.Primary = true;
                    rtssBtn.Enabled = false;
                    rtssBtn.Busy = true;
                }
            }
            rtssSub.Text = Rtss.StageText(rtssPercent, rtssStage);
            rtssSub.ForeColor = Theme.Sub;
        }

        // ---------------- RTSS 安装 / 启动 ----------------

        private bool rtssBtnShown;

        /// <summary>没连上 RTSS 时,这一行右边多一个按钮:没装就装,装了没开就启动。</summary>
        private void UpdateRtssButton()
        {
            if (rtssBtn == null) return;
            bool show = Host.St.RtssOsd && !Rtss.Running;
            if (show != rtssBtnShown)
            {
                rtssBtnShown = show;
                rtssBtn.Visible = show;
                LayoutCards();
            }
            if (!show) return;
            bool installed = Rtss.Installed;
            rtssBtn.Busy = false;
            rtssBtn.Text = I18n.T(installed ? "ov.rtss.start" : "ov.rtss.install");
            rtssBtn.Primary = !installed;
            rtssBtn.Enabled = true;
        }

        /// <summary>按钮只做两件事:装(自动下载+静默安装+启动)或启动已装好的 RTSS。</summary>
        private void OnRtssButton()
        {
            if (rtssBusy) return;
            if (Rtss.Installed)
            {
                if (!Rtss.Launch() && !Rtss.OpenDownloadPage()) Log.Write("rtss: launch failed");
                return;
            }

            rtssBusy = true;
            rtssStage = "download";
            rtssPercent = 0;
            UpdateRtssBusyRow();
            Rtss.InstallAsync(RtssProgress);
        }

        /// <summary>安装回调来自后台线程,切回 UI 线程再动控件。</summary>
        private void RtssProgress(int percent, string stage)
        {
            if (!IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate { ApplyRtssProgress(percent, stage); });
            }
            catch (InvalidOperationException) { }
        }

        private void ApplyRtssProgress(int percent, string stage)
        {
            if (!rtssBusy) return;
            if (stage == "done" || stage == "fail")
            {
                rtssBusy = false;
                rtssStage = "";
                Rtss.RefreshDetection();
                // 失败才退回官方下载页;成功时 RTSS 已由安装流程拉起,不再额外操作。
                if (stage == "fail" && !Rtss.OpenDownloadPage()) Log.Write("rtss: open page failed");
                UpdateRtssSub();
                return;
            }
            rtssStage = stage;
            rtssPercent = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
            UpdateRtssBusyRow();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && rtssTip != null)
            {
                try { rtssTip.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        private void LayoutCards()
        {
            if (Width <= 0 || Height <= 0) return;
            int gap = Ui.Px(12);
            int itemH = Ui.Px(102);
            // 说明卡只留状态、快捷键和一行限制说明,不再单独占用标题行。
            int hintH = Ui.Px(96);
            int cardH = Height - itemH - hintH - gap * 2;
            int minCardH = Ui.Px(336);
            if (cardH < minCardH)
            {
                cardH = minCardH;
                hintH = Math.Max(Ui.Px(88), Height - itemH - cardH - gap * 2);
            }

            // 预览是主工作区，设置放在右侧；窄窗口优先保留设置的可操作性。
            int leftW = (int)(Width * 0.46);
            int rightW = Width - leftW - gap;
            if (rightW < Ui.Px(260))
            {
                leftW = Width;
                rightW = 0;
            }
            int settingsX = rightW > 0 ? rightW + gap : 0;
            ovCard.SetBounds(settingsX, 0, leftW, cardH);
            bool showPrev = rightW >= Ui.Px(260);
            prevCard.Visible = showPrev;
            if (showPrev) prevCard.SetBounds(0, 0, rightW, cardH);
            itemCard.SetBounds(0, cardH + gap, Width, itemH);
            hintCard.SetBounds(0, cardH + itemH + gap * 2, Width, hintH);

            int pad = Ui.Px(22);
            int right = ovCard.Width - pad;
            int toggleW = Ui.Px(48);

            prevTitle.SetBounds(pad, Ui.Px(12), prevCard.Width - pad * 2, Ui.Px(20));
            preview.SetBounds(pad, Ui.Px(38), prevCard.Width - pad * 2, Math.Max(Ui.Px(120), cardH - Ui.Px(54)));

            ovTitle.SetBounds(pad, Ui.Px(10), ovCard.Width - pad * 2, Ui.Px(20));

            int extra = Math.Max(0, cardH - minCardH);
            int top = extra / 9;
            int step = (extra - top) / 8;
            int off1 = top, off2 = top + step, off3 = top + step * 2, off4 = top + step * 3;
            int off5 = top + step * 4, off6 = top + step * 5, off7 = top + step * 6, off8 = top + step * 7;

            int leftText = ovCard.Width - pad * 2 - toggleW - Ui.Px(12);
            onTitle.SetBounds(pad, Ui.Px(38) + off1, leftText, Ui.Px(19));
            onSub.SetBounds(pad, Ui.Px(57) + off1, leftText, Ui.Px(17));
            onToggle.SetBounds(right - toggleW, Ui.Px(42) + off1, toggleW, Ui.Px(24));

            int segW = Math.Min(Ui.Px(286), ovCard.Width - pad * 2 - Ui.Px(74));
            if (segW < Ui.Px(170)) segW = Ui.Px(170);
            int lblW = Ui.Px(68);
            int segH = Ui.Px(28);

            styleTitle.SetBounds(pad, Ui.Px(82) + off2, lblW, Ui.Px(24));
            style.SetBounds(right - segW, Ui.Px(79) + off2, segW, segH);

            backdropTitle.SetBounds(pad, Ui.Px(116) + off3, lblW, Ui.Px(24));
            backdrop.SetBounds(right - segW, Ui.Px(113) + off3, segW, segH);

            themeTitle.SetBounds(pad, Ui.Px(150) + off4, lblW, Ui.Px(24));
            theme.SetBounds(right - segW, Ui.Px(147) + off4, segW, segH);

            scale.SetBounds(pad, Ui.Px(182) + off5, ovCard.Width - pad * 2, Ui.Px(40));

            cornerTitle.SetBounds(pad, Ui.Px(228) + off6, lblW, Ui.Px(24));
            corner.SetBounds(right - segW, Ui.Px(225) + off6, segW, segH);

            lockTitle.SetBounds(pad, Ui.Px(262) + off7, leftText, Ui.Px(19));
            lockSub.SetBounds(pad, Ui.Px(281) + off7, leftText, Ui.Px(17));
            lockToggle.SetBounds(right - toggleW, Ui.Px(266) + off7, toggleW, Ui.Px(24));

            // 按钮(安装/启动)夹在文字和开关之间,出现时把文字让窄一点。
            int rtBtnW = Ui.Px(86);
            int rtBtnX = right - toggleW - Ui.Px(10) - rtBtnW;
            int rtText = rtssBtnShown ? Math.Max(Ui.Px(80), rtBtnX - Ui.Px(10) - pad) : leftText;
            rtssTitle.SetBounds(pad, Ui.Px(304) + off8, rtText, Ui.Px(19));
            rtssSub.SetBounds(pad, Ui.Px(323) + off8, rtText, Ui.Px(17));
            rtssToggle.SetBounds(right - toggleW, Ui.Px(308) + off8, toggleW, Ui.Px(24));
            rtssBtn.SetBounds(rtBtnX, Ui.Px(305) + off8, rtBtnW, Ui.Px(26));

            // RTSS 样式卡与自绘卡同一位置,两者按当前由谁画叠加层互斥显示。
            rtssCard.SetBounds(settingsX, 0, leftW, cardH);
            rtssCard.Visible = rtssMode;
            ovCard.Visible = !rtssMode;
            rtssCardTitle.SetBounds(pad, Ui.Px(12), leftW - pad * 2, Ui.Px(20));
            rtssOnTitle.SetBounds(pad, Ui.Px(44), leftText, Ui.Px(20));
            rtssOnSub.SetBounds(pad, Ui.Px(62), leftText, Ui.Px(18));
            rtssOnToggle.SetBounds(right - toggleW, Ui.Px(46), toggleW, Ui.Px(24));
            rtssCardSub.SetBounds(pad, Ui.Px(88), leftW - pad * 2, Ui.Px(18));
            int rSegW = Math.Min(Ui.Px(300), leftW - pad * 2 - Ui.Px(80));
            if (rSegW < Ui.Px(160)) rSegW = Ui.Px(160);
            rtssScale.SetBounds(pad, Ui.Px(114), leftW - pad * 2, Ui.Px(44));
            rtssColorTitle.SetBounds(pad, Ui.Px(164), Ui.Px(74), Ui.Px(28));
            rtssColor.SetBounds(leftW - pad - rSegW, Ui.Px(160), rSegW, Ui.Px(30));
            rtssLayoutTitle.SetBounds(pad, Ui.Px(206), Ui.Px(74), Ui.Px(28));
            rtssLayout.SetBounds(leftW - pad - rSegW, Ui.Px(202), rSegW, Ui.Px(30));
            rtssNote.SetBounds(pad, Ui.Px(246), leftW - pad * 2, Math.Max(Ui.Px(28), cardH - Ui.Px(258)));

            // 说明卡不再重复一个「说明」标题,状态行直接顶到卡片上沿。
            hintTitle.Visible = false;
            int sy = Ui.Px(12);
            int sh = Ui.Px(32);
            statusLbl.SetBounds(pad, sy, Width - pad * 2, sh);
            int hy = sy + sh + Ui.Px(4);
            hotkey.SetBounds(pad, hy, Width - pad * 2, Ui.Px(20));
            int ny = hy + Ui.Px(24);
            int noteH = hintH - ny - Ui.Px(6);
            bool showNote = noteH >= Ui.Px(18);
            itemNote.Visible = showNote;
            if (showNote) itemNote.SetBounds(pad, ny, Width - pad * 2, noteH);

            itemTitle.SetBounds(pad, Ui.Px(10), Width - pad * 2, Ui.Px(20));
            int n = chips.Length;
            int perRow = 5;
            int rows = (n + perRow - 1) / perRow;
            int cw = (Width - pad * 2 - gap * (perRow - 1)) / perRow;
            int chipH = Ui.Px(28);
            int blockH = rows * chipH + (rows - 1) * Ui.Px(6);
            int chipY = (itemH - blockH) / 2 + Ui.Px(10);
            for (int i = 0; i < n; i++)
            {
                int col = i % perRow, row = i / perRow;
                chips[i].SetBounds(pad + col * (cw + gap), chipY + row * (chipH + Ui.Px(6)), cw, chipH);
            }
        }

        /// <summary>
        /// 叠加层效果预览:直接复用 Overlay.PaintPreview 绘制核心，与游戏内实机观感完全一致。
        /// </summary>
        private sealed class OverlayPreview : Ctl
        {
            private readonly Settings st;

            /// <summary>RTSS 接管时预览按 RTSS 多色分层排版绘制。</summary>
            public bool RtssMode;

            public OverlayPreview(Settings s)
            {
                st = s;
                BackColor = Theme.Card;
            }

            // 预览底图按控件尺寸缓存:缩放一次,重绘/切页时只做位图拷贝。
            private Bitmap art;
            private Size artSize;

            protected override void Dispose(bool disposing)
            {
                if (disposing && art != null) { art.Dispose(); art = null; }
                base.Dispose(disposing);
            }

            public void Warm()
            {
                using (var bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp)) DrawArt(g);
            }

            private void DrawArt(Graphics g)
            {
                Bitmap src = Theme.PlayArt;
                if (src == null) return;
                if (art == null || artSize.Width != Width || artSize.Height != Height)
                {
                    if (art != null) { art.Dispose(); art = null; }
                    art = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                    using (Graphics gg = Graphics.FromImage(art))
                    {
                        gg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        gg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        float scale = Math.Max((float)Width / src.Width, (float)Height / src.Height);
                        int sw = Math.Max(1, (int)(Width / scale));
                        int sh = Math.Max(1, (int)(Height / scale));
                        int sx = Math.Max(0, (src.Width - sw) / 2);
                        int sy = Math.Max(0, (src.Height - sh) / 2);
                        gg.DrawImage(src, new Rectangle(0, 0, Width, Height), sx, sy, sw, sh, GraphicsUnit.Pixel);
                    }
                    artSize = new Size(Width, Height);
                }
                g.DrawImageUnscaled(art, 0, 0);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Prep(g);
                if (Width < 80 || Height < 60) return;
                var r = new RectangleF(0, 0, Width - 1, Height - 1);
                float rad = Ui.Fp(9);
                using (GraphicsPath p = Ui.Round(r, rad))
                {
                    g.SetClip(p);
                    DrawArt(g);

                    // 顶部轻压一层柔暗渐变，贴近实际游戏顶部天空/场景对比度。
                    using (var b = new LinearGradientBrush(new RectangleF(0, 0, Width, Height * 0.42f),
                               Color.FromArgb(64, 0, 0, 0), Color.FromArgb(0, 0, 0, 0),
                               LinearGradientMode.Vertical))
                        g.FillRectangle(b, 0, 0, Width, Height * 0.42f);

                    Overlay.PaintPreview(g, st, new Rectangle(0, 0, Width, Height), RtssMode);
                    g.ResetClip();
                }
                using (GraphicsPath p = Ui.Round(r, rad))
                using (var pen = new Pen(Theme.Border, 1f))
                    g.DrawPath(pen, p);
            }
        }
    }

    // =====================================================================
    //  设置页
    // =====================================================================
    public class SettingsPage : Page
    {
        private readonly Card genCard, memCard, fpsCard, rtssCard, adminCard, aboutCard, hotCard;
        private readonly Segmented segLang, segTheme;
        private readonly Toggle tgAuto, tgTray, tgMemAuto, tgBoostProfile, tgUpdates, tgRealBoost, tgShowGraph, tgOsdToast;
        private readonly Segmented segMemMode;
        private readonly Slider sldThreshold;
        private readonly TextLabel memInfo, fpsStatus, fpsNote, adminStatus, adminNote, aboutName, aboutNotice, aboutEnv;
        private readonly TextLabel[] adminItems = new TextLabel[3];
        private readonly TextLabel[] adminMarks = new TextLabel[3];
        private readonly Hairline adminLine;
        private readonly FlatButton btnFps, btnRetryFps, btnRtss, btnRtssUninstall, btnAdmin, btnLog, btnWhitelist, btnRestore, btnCheckUpdate;
        private readonly TextLabel langTitle, themeTitle, autoTitle, autoSub, trayTitle, traySub;
        private readonly FlatButton btnAutoRepair, btnDiagnostics;
        private AutostartResult shownStartup;
        private bool shownStartupBusy, showStartupAction;
        private readonly TextLabel boostProfileTitle, boostProfileSub;
        private readonly TextLabel realBoostTitle, realBoostSub;
        private readonly TextLabel showGraphTitle, osdToastTitle;
        private readonly TextLabel updateTitle, updateSub;
        private readonly ToolTip tips = new ToolTip();
        private readonly TextLabel memAutoTitle;
        private readonly TextLabel rtssTitle, rtssSub;
        private readonly TextLabel hotOvTitle, hotBoostTitle, hotFlTitle;
        private readonly FlatButton hotOvKey, hotBoostKey, hotFlKey;
        // RTSS 的下载与静默安装要跑几十秒,期间状态行显示进度,不能被每秒一次的刷新覆盖。
        private bool rtssBusy;
        // 进度只记在这里,整行文案统一由 UpdateRtssStatus 渲染:
        // 以前进度行和状态行各写各的,安装成功后画面会停在“97% + 已安装”。
        private int rtssPercent;
        private string rtssStage = "";

        public SettingsPage(MainForm host) : base(host)
        {
            genCard = NewCard();
            memCard = NewCard();
            fpsCard = NewCard();
            rtssCard = NewCard();
            adminCard = NewCard();
            aboutCard = NewCard();
            hotCard = NewCard();

            CardHeader(genCard, I18n.T("set.general"));
            CardHeader(memCard, I18n.T("set.mem"));
            CardHeader(fpsCard, I18n.T("set.fps"));
            CardHeader(rtssCard, I18n.T("set.rtss"));
            CardHeader(adminCard, I18n.T("set.admin"));
            CardHeader(aboutCard, I18n.T("set.about"));
            CardHeader(hotCard, I18n.T("set.hotkeys"));

            // 常规
            langTitle = RowTitle(I18n.T("set.lang"));
            segLang = new Segmented();
            segLang.Items = new string[] { "中文", "English" };
            segLang.SetSilent(I18n.IsEn ? 1 : 0);
            segLang.Changed += delegate
            {
                string lang = segLang.Selected == 1 ? "en" : "zh";
                if (Host.St.Language == lang) return;
                Host.St.Language = lang;
                Host.St.Save();
                Host.RebuildUi();
            };

            themeTitle = RowTitle(I18n.T("set.theme"));
            segTheme = new Segmented();
            segTheme.Items = new string[] { I18n.T("set.theme.light"), I18n.T("set.theme.dark") };
            segTheme.SetSilent(host.St.Dark ? 1 : 0);
            segTheme.Changed += delegate
            {
                bool dark = segTheme.Selected == 1;
                if (Host.St.Dark == dark) return;
                Host.St.Dark = dark;
                Host.St.Save();
                Host.ApplyTheme();
            };

            autoTitle = RowTitle(I18n.T("set.autostart"));
            autoSub = RowSub("");
            autoSub.Ellipsis = true;
            autoSub.Align = ContentAlignment.MiddleRight;
            tgAuto = new Toggle { Enabled = false };
            tgAuto.CheckedChanged += delegate { Host.SetAutostart(tgAuto.Checked); };
            btnAutoRepair = new FlatButton { FontPt = 8.5f, Visible = false };
            btnAutoRepair.Click += delegate
            {
                if (Host.AutoStartup.Latest.State == AutostartState.Repair) Host.SetAutostart(true);
                else
                {
                    Host.AutoStartup.Enqueue(null);
                    UpdateAutostart();
                }
            };

            trayTitle = RowTitle(I18n.T("set.tray"));
            traySub = RowSub(I18n.T("set.tray.sub"));
            tgTray = new Toggle();
            tgTray.SetSilent(host.St.CloseToTray);
            tgTray.CheckedChanged += delegate
            {
                Host.St.CloseToTray = tgTray.Checked;
                Host.SaveSettingsSoon();
            };

            genCard.Controls.Add(langTitle);
            genCard.Controls.Add(segLang);
            genCard.Controls.Add(themeTitle);
            genCard.Controls.Add(segTheme);
            genCard.Controls.Add(autoTitle);
            genCard.Controls.Add(autoSub);
            genCard.Controls.Add(tgAuto);
            genCard.Controls.Add(btnAutoRepair);
            genCard.Controls.Add(trayTitle);
            genCard.Controls.Add(traySub);
            genCard.Controls.Add(tgTray);

            // 加速自动化(与加速页的模式选择独立)
            boostProfileTitle = RowTitle(I18n.T("boost.profile"));
            boostProfileSub = RowSub(I18n.T("boost.profile.sub"));
            tgBoostProfile = new Toggle();
            tgBoostProfile.SetSilent(host.St.BoostProfile);
            tgBoostProfile.CheckedChanged += delegate
            {
                Host.St.BoostProfile = tgBoostProfile.Checked;
                Host.SaveSettingsSoon();
            };

            genCard.Controls.Add(boostProfileTitle);
            genCard.Controls.Add(boostProfileSub);
            genCard.Controls.Add(tgBoostProfile);

            // 版本更新
            updateTitle = RowTitle(I18n.T("set.update"));
            updateSub = RowSub(I18n.T("set.update.sub"));
            tgUpdates = new Toggle();
            tgUpdates.SetSilent(host.St.CheckUpdates);
            tgUpdates.CheckedChanged += delegate
            {
                Host.St.CheckUpdates = tgUpdates.Checked;
                Host.SaveSettingsSoon();
                if (tgUpdates.Checked) Host.CheckUpdates(true);
            };

            genCard.Controls.Add(updateTitle);
            genCard.Controls.Add(updateSub);
            genCard.Controls.Add(tgUpdates);

            // 实时加速:常驻提升前台程序与同名进程,开关立即生效。
            realBoostTitle = RowTitle(I18n.T("set.realboost"));
            realBoostSub = RowSub(I18n.T("set.realboost.sub"));
            tgRealBoost = new Toggle();
            tgRealBoost.SetSilent(host.St.RealBoost);
            tgRealBoost.CheckedChanged += delegate
            {
                Host.St.RealBoost = tgRealBoost.Checked;
                Host.SaveSettingsSoon();
                if (Host.RealBoost == null) return;
                if (tgRealBoost.Checked)
                {
                    Host.RealBoost.Start();
                    GlobalBoost.RealBoostState result = Host.RealBoost.State;
                    if (!result.Active && !string.IsNullOrEmpty(result.DegradedReason))
                        Host.Toast(I18n.T(MainForm.BoostFailureKey(result.DegradedReason)));
                }
                else Host.RealBoost.Stop();
            };

            genCard.Controls.Add(realBoostTitle);
            genCard.Controls.Add(realBoostSub);
            genCard.Controls.Add(tgRealBoost);

            // HUD 帧时间曲线与游戏内 OSD 提示
            showGraphTitle = RowTitle(I18n.T("hud.show_graph"));
            tgShowGraph = new Toggle();
            tgShowGraph.SetSilent(host.St.ShowFrameGraph);
            tgShowGraph.CheckedChanged += delegate
            {
                Host.St.ShowFrameGraph = tgShowGraph.Checked;
                Host.SaveSettingsSoon();
                Host.SyncOverlay();
            };
            tips.SetToolTip(showGraphTitle, I18n.T("hud.show_graph_sub"));
            tips.SetToolTip(tgShowGraph, I18n.T("hud.show_graph_sub"));

            osdToastTitle = RowTitle(I18n.T("hud.osd_toast"));
            tgOsdToast = new Toggle();
            tgOsdToast.SetSilent(host.St.InGameOsdToast);
            tgOsdToast.CheckedChanged += delegate
            {
                Host.St.InGameOsdToast = tgOsdToast.Checked;
                Host.SaveSettingsSoon();
                Host.SyncOverlay();
            };
            tips.SetToolTip(osdToastTitle, I18n.T("hud.osd_toast_sub"));
            tips.SetToolTip(tgOsdToast, I18n.T("hud.osd_toast_sub"));

            genCard.Controls.Add(showGraphTitle);
            genCard.Controls.Add(tgShowGraph);
            genCard.Controls.Add(osdToastTitle);
            genCard.Controls.Add(tgOsdToast);

            // 内存
            memAutoTitle = RowTitle(I18n.T("set.memauto"));
            tgMemAuto = new Toggle();
            tgMemAuto.SetSilent(host.St.MemAuto);
            tgMemAuto.CheckedChanged += delegate
            {
                Host.St.MemAuto = tgMemAuto.Checked;
                Host.SaveSettingsSoon();
            };

            segMemMode = new Segmented();
            segMemMode.Items = new string[]
            {
                I18n.T("set.memmode.threshold"), I18n.T("set.memmode.interval")
            };
            segMemMode.SetSilent(host.St.MemAutoMode == "interval" ? 1 : 0);
            segMemMode.Changed += delegate
            {
                Host.St.MemAutoMode = segMemMode.Selected == 1 ? "interval" : "threshold";
                Host.SaveSettingsSoon();
                SyncMemMode();
            };

            // 阈值与间隔共用一个滑杆:切模式时改量程、单位与标签。
            sldThreshold = new Slider();
            sldThreshold.Changed += delegate
            {
                if (Host.St.MemAutoMode == "interval") Host.St.MemIntervalMin = sldThreshold.Value;
                else Host.St.MemThreshold = sldThreshold.Value;
                Host.SaveSettingsSoon();
            };

            memInfo = new TextLabel();
            memInfo.Size = 8.5f;
            memInfo.ForeColor = Theme.Sub;
            memInfo.Ellipsis = true;

            memCard.Controls.Add(memAutoTitle);
            memCard.Controls.Add(tgMemAuto);
            memCard.Controls.Add(segMemMode);
            memCard.Controls.Add(sldThreshold);
            memCard.Controls.Add(memInfo);
            SyncMemMode();

            // 帧率引擎
            fpsStatus = new TextLabel();
            fpsStatus.Size = 9.5f;
            fpsStatus.Ellipsis = true;
            fpsNote = new TextLabel();
            fpsNote.Size = 8.5f;
            fpsNote.ForeColor = Theme.Sub;
            fpsNote.Wrap = true;
            fpsNote.Text = I18n.T("set.fps.note");
            btnFps = new FlatButton();
            btnFps.FontPt = 9f;
            btnFps.Text = I18n.T("set.fps.download");
            btnFps.Click += delegate { Host.DownloadPresentMon(); };
            btnRetryFps = new FlatButton();
            btnRetryFps.Primary = false;
            btnRetryFps.FontPt = 9f;
            btnRetryFps.Text = I18n.T("set.fps.retry");
            btnRetryFps.Click += delegate
            {
                if (Host.Fps != null && Host.Fps.Retry()) UpdateStatus();
            };

            fpsCard.Controls.Add(fpsStatus);
            fpsCard.Controls.Add(fpsNote);
            fpsCard.Controls.Add(btnFps);
            fpsCard.Controls.Add(btnRetryFps);

            // RTSS 叠加层:独占全屏时自己的分层窗口画不上去,只能借 RTSS 的 OSD。
            // 没装可以在这里直接装(下载 + 校验 + 静默安装),装了没开就一键启动。
            rtssTitle = new TextLabel();
            rtssTitle.Size = 9.5f;
            rtssTitle.Ellipsis = true;
            rtssSub = new TextLabel();
            rtssSub.Size = 8.5f;
            rtssSub.ForeColor = Theme.Sub;
            rtssSub.Ellipsis = true;
            rtssSub.Text = I18n.T("set.rtss.note");
            // 启停共用一个按钮:没装是“安装”,装了没开是“启动”,开着就是“禁用”。
            btnRtss = new FlatButton();
            btnRtss.FontPt = 9f;
            btnRtss.Text = I18n.T("ov.rtss.install");
            btnRtss.Click += delegate { OnRtssClick(); };

            btnRtssUninstall = new FlatButton();
            btnRtssUninstall.FontPt = 9f;
            btnRtssUninstall.Primary = false;
            btnRtssUninstall.Text = I18n.T("set.rtss.uninstall");
            btnRtssUninstall.Click += delegate { OnRtssUninstall(); };

            rtssCard.Controls.Add(rtssTitle);
            rtssCard.Controls.Add(rtssSub);
            rtssCard.Controls.Add(btnRtss);
            rtssCard.Controls.Add(btnRtssUninstall);

            // 管理员
            adminStatus = new TextLabel();
            adminStatus.Size = 9f;
            adminStatus.ForeColor = Theme.Sub;
            adminStatus.Wrap = true;
            adminStatus.Align = ContentAlignment.TopLeft;
            adminNote = new TextLabel();
            adminNote.Size = 8.5f;
            adminNote.ForeColor = Theme.Faint;
            adminNote.Wrap = true;
            adminNote.Align = ContentAlignment.TopLeft;
            adminNote.Text = I18n.T("set.admin.note");

            // 拿到管理员权限后具体能多做什么:三行清单,卡片下半截不再空一大片。
            string[] caps =
            {
                I18n.T("set.admin.cap.mem"),
                I18n.T("set.admin.cap.power"),
                I18n.T("set.admin.cap.timer")
            };
            for (int i = 0; i < caps.Length; i++)
            {
                var it = new TextLabel();
                it.Size = 8.8f;
                it.ForeColor = Theme.Sub;
                it.Ellipsis = true;
                it.Text = "·  " + caps[i];
                adminItems[i] = it;
                adminCard.Controls.Add(it);

                var mk = new TextLabel();
                mk.Size = 8.8f;
                mk.Align = ContentAlignment.MiddleRight;
                adminMarks[i] = mk;
                adminCard.Controls.Add(mk);
            }

            adminLine = new Hairline();
            adminCard.Controls.Add(adminLine);
            btnAdmin = new FlatButton();
            btnAdmin.Primary = false;
            btnAdmin.FontPt = 9f;
            btnAdmin.Text = I18n.T("set.admin.restart");
            btnAdmin.Click += delegate { MemEngine.RestartElevated(""); };

            // 保护名单与还原:一个避免误伤平台进程,一个兜底把系统改回去。
            btnWhitelist = new FlatButton();
            btnWhitelist.Primary = false;
            btnWhitelist.FontPt = 9f;
            btnWhitelist.Text = I18n.T("set.whitelist");
            btnWhitelist.Click += delegate { Host.EditWhitelist(); };

            btnRestore = new FlatButton();
            btnRestore.Primary = false;
            btnRestore.FontPt = 9f;
            btnRestore.Text = I18n.T("set.restoreall");
            btnRestore.Click += delegate { Host.RestoreAll(); };

            adminCard.Controls.Add(adminStatus);
            adminCard.Controls.Add(adminNote);
            adminCard.Controls.Add(btnAdmin);
            adminCard.Controls.Add(btnWhitelist);
            adminCard.Controls.Add(btnRestore);

            // 快捷键
            hotOvTitle = RowTitle(I18n.T("set.hotkey.overlay"));
            hotOvKey = ShortcutButton(2);
            hotBoostTitle = RowTitle(I18n.T("set.hotkey.boost"));
            hotBoostKey = ShortcutButton(1);
            hotFlTitle = RowTitle(I18n.T("set.hotkey.filter"));
            hotFlKey = ShortcutButton(3);
            hotCard.Controls.Add(hotOvTitle);
            hotCard.Controls.Add(hotOvKey);
            hotCard.Controls.Add(hotBoostTitle);
            hotCard.Controls.Add(hotBoostKey);
            hotCard.Controls.Add(hotFlTitle);
            hotCard.Controls.Add(hotFlKey);

            // 关于
            aboutName = new TextLabel();
            aboutName.Size = 10f;
            aboutName.Style = FontStyle.Bold;
            aboutName.Text = I18n.T("set.version");
            btnDiagnostics = new FlatButton { Text = I18n.T("set.diag.copy"), FontPt = 9f, Primary = false };
            btnDiagnostics.AccessibleDescription = I18n.T("set.diag.hint");
            tips.SetToolTip(btnDiagnostics, btnDiagnostics.AccessibleDescription);
            btnDiagnostics.Click += delegate { Host.CopyDiagnostics(); };
            aboutNotice = new TextLabel();
            aboutNotice.Size = 8.5f;
            aboutNotice.ForeColor = Theme.Sub;
            aboutNotice.Wrap = true;
            aboutNotice.Align = ContentAlignment.TopLeft;
            aboutNotice.Text = I18n.T("set.notice");
            aboutEnv = new TextLabel();
            aboutEnv.Size = 8.5f;
            aboutEnv.ForeColor = Theme.Faint;
            aboutEnv.Wrap = true;
            aboutEnv.Align = ContentAlignment.TopLeft;
            aboutEnv.Text = I18n.T("set.about.env");
            btnLog = new FlatButton();
            btnLog.Primary = false;
            btnLog.FontPt = 9f;
            btnLog.Text = I18n.T("set.log");
            btnLog.Click += delegate { Host.OpenLogFolder(); };

            // 自动检查默认是关的,这里给一个随时可点的入口,手动检查失败也会弹出原因。
            btnCheckUpdate = new FlatButton();
            btnCheckUpdate.Primary = false;
            btnCheckUpdate.FontPt = 9f;
            btnCheckUpdate.Text = I18n.T("upd.checknow");
            btnCheckUpdate.Click += delegate { Host.CheckUpdates(true); };

            aboutCard.Controls.Add(aboutName);
            aboutCard.Controls.Add(btnDiagnostics);
            aboutCard.Controls.Add(aboutNotice);
            aboutCard.Controls.Add(aboutEnv);
            aboutCard.Controls.Add(btnLog);
            aboutCard.Controls.Add(btnCheckUpdate);

            Controls.Add(genCard);
            Controls.Add(hotCard);
            Controls.Add(memCard);
            Controls.Add(fpsCard);
            Controls.Add(rtssCard);
            Controls.Add(adminCard);
            Controls.Add(aboutCard);

            UpdateStatus();
            LayoutCards();
        }

        // ---------------- Actions 调用 ----------------

        public void SyncState()
        {
            UpdateStatus();
        }

        public void SyncRealBoost()
        {
            if (tgRealBoost != null && Host != null && Host.St != null)
                tgRealBoost.SetSilent(Host.St.RealBoost);
        }

        public void SetDownloadState(bool busy, int pct)
        {
            btnFps.Busy = busy;
            btnFps.Enabled = !busy;
            btnFps.Text = busy
                ? (pct > 0 ? pct + "%" : I18n.T("set.fps.download"))
                : I18n.T("set.fps.download");
        }

        private FlatButton ShortcutButton(int action)
        {
            var button = new FlatButton { FontPt = 8.5f };
            button.Click += delegate { Host.RebindHotkey(action); };
            return button;
        }

        internal void UpdateHotkeys()
        {
            SetShortcutStatus(hotBoostKey, 1);
            SetShortcutStatus(hotOvKey, 2);
            SetShortcutStatus(hotFlKey, 3);
        }

        private void SetShortcutStatus(FlatButton button, int action)
        {
            if (button == null) return;
            int error = Host.HotkeyError(action);
            string text = Host.St.Hotkey(action);
            string details = error == HotkeyBindings.Conflict ? I18n.T("set.hotkey.inuse")
                : error == HotkeyBindings.Unbound ? I18n.T("set.hotkey.unavailable") : I18n.T("set.hotkey.error", error);
            button.Text = error == 0 ? text : text + "  !";
            string hint = I18n.T("set.hotkey.edit");
            if (error != 0) hint += Environment.NewLine + details;
            button.AccessibleDescription = hint;
            tips.SetToolTip(button, hint);
        }

        internal void UpdateAutostart()
        {
            var worker = Host.AutoStartup;
            var result = worker.Latest;
            bool busy = worker.Busy;
            if (ReferenceEquals(result, shownStartup) && busy == shownStartupBusy) return;
            shownStartup = result;
            shownStartupBusy = busy;
            btnDiagnostics.Enabled = !busy;
            bool repair = result.State == AutostartState.Repair;
            bool unknown = result.State == AutostartState.Unknown;
            bool conflict = result.State == AutostartState.Conflict;
            tgAuto.SetSilent(result.State == AutostartState.On || (repair && result.HasEntry));
            tgAuto.Enabled = !busy && !unknown && !conflict;
            showStartupAction = !busy && (repair || unknown || conflict);
            btnAutoRepair.Visible = showStartupAction;
            btnAutoRepair.Text = I18n.T(repair ? "set.autostart.repair" : "set.autostart.retry");
            autoSub.ForeColor = !busy && (showStartupAction || result.Failed) ? Theme.Warn : Theme.Sub;
            if (busy) autoSub.Text = I18n.T("set.autostart.busy");
            else if (conflict) autoSub.Text = I18n.T("set.autostart.conflict.short");
            else if (result.ErrorCode != 0) autoSub.Text = "0x" + result.ErrorCode.ToString("X8");
            else if (result.Failed || unknown) autoSub.Text = I18n.T("set.autostart.verify.short");
            else if (repair) autoSub.Text = I18n.T(result.Issue == StartupIssue.LegacyRun ? "set.autostart.legacy.short" :
                result.Issue == StartupIssue.Moved ? "set.autostart.moved.short" : "set.autostart.invalid.short");
            else autoSub.Text = I18n.T(result.State == AutostartState.On ? "set.autostart.ready" : "set.autostart.off");
            LayoutStartupStatus();
            string detail = conflict ? I18n.T("set.autostart.conflict") : I18n.T("set.autostart.sub");
            if (result.Detail.Length != 0) detail += Environment.NewLine + result.Detail;
            tgAuto.AccessibleName = autoTitle.Text;
            tgAuto.AccessibleDescription = detail;
            btnAutoRepair.AccessibleDescription = detail;
            tips.SetToolTip(autoTitle, detail);
            tips.SetToolTip(tgAuto, detail);
            tips.SetToolTip(autoSub, detail);
            tips.SetToolTip(btnAutoRepair, detail);
        }

        private void LayoutStartupStatus()
        {
            int right = showStartupAction ? btnAutoRepair.Left : tgAuto.Left;
            int left = autoTitle.Right + Ui.Px(6);
            autoSub.SetBounds(left, Ui.Px(110), Math.Max(0, right - left - Ui.Px(10)), Ui.Px(22));
        }

        public void UpdateStatus()
        {
            UpdateAutostart();
            UpdateHotkeys();
            if (Host.Fps != null)
            {
                FpsStatus st = Host.Fps.Status;
                bool? installed = FpsEngine.InstalledForUi;
                string status = "set.fps.nogame";
                string note = "set.fps.note";
                Color color = Theme.Text;
                if (st == FpsStatus.NeedAdmin)
                {
                    status = "set.fps.needadmin";
                    note = "set.fps.permission_note";
                    color = Theme.Warn;
                }
                else if (st == FpsStatus.NotInstalled || installed == false)
                {
                    status = "set.fps.missing";
                    color = Theme.Warn;
                }
                else if (st == FpsStatus.Paused || st == FpsStatus.Failed)
                {
                    status = st == FpsStatus.Paused ? "set.fps.paused" : "set.fps.recovering";
                    note = "set.fps.no_samples_note";
                    color = Theme.Warn;
                }
                else if (st == FpsStatus.Waiting)
                {
                    status = "set.fps.waiting";
                    color = Theme.Sub;
                }
                else if (st == FpsStatus.Running) status = "set.fps.active";
                else if (!installed.HasValue)
                {
                    status = "upd.checking";
                    color = Theme.Faint;
                }
                fpsStatus.Text = I18n.T(status) + (st == FpsStatus.Running ? "   ·   PresentMon " + FpsEngine.Version : "");
                fpsStatus.ForeColor = color;
                fpsNote.Text = I18n.T(note);
                btnRetryFps.Enabled = Host.Fps.CanRetry;
            }
            else btnRetryFps.Enabled = false;

            bool admin = MemEngine.IsAdmin;
            adminStatus.Text = admin ? I18n.T("set.admin.on") : I18n.T("set.admin.off");
            adminStatus.ForeColor = admin ? Theme.Text : Theme.Warn;
            btnAdmin.Visible = !admin;

            for (int i = 0; i < adminMarks.Length; i++)
            {
                adminMarks[i].Text = admin ? I18n.T("set.admin.cap.ok") : I18n.T("set.admin.cap.no");
                adminMarks[i].ForeColor = admin ? Theme.Accent : Theme.Faint;
            }

            UpdateRtssStatus();
            SyncRealBoost();
        }

        /// <summary>
        /// RTSS 一行:安装中 / 运行中 / 装了没开 / 没装。
        /// 整行文案只在这里写,进度回调只改字段,所以不会再出现两行互相矛盾的状态。
        /// </summary>
        private void UpdateRtssStatus()
        {
            if (rtssTitle == null) return;

            bool installed = Rtss.Installed;
            bool uninstalling = rtssBusy && rtssStage == "uninstall";
            btnRtss.Enabled = !rtssBusy;
            btnRtss.Busy = rtssBusy;
            // 卸载中只留状态行,按钮收起来,免得用户以为还能再点一次。
            btnRtss.Visible = !uninstalling;
            btnRtssUninstall.Visible = installed && !rtssBusy;
            rtssSub.ForeColor = Theme.Sub;

            if (rtssBusy)
            {
                string title = "set.rtss.installing";
                if (rtssStage == "start") title = "ov.rtss.starting";
                if (rtssStage == "stop") title = "set.rtss.stopping";
                if (uninstalling) title = "set.rtss.uninstalling";
                // 装完到 RTSS 起来这几秒,标题也跟着说“正在启动”,不然会和下面那行打架。
                rtssTitle.Text = I18n.T(title);
                rtssTitle.ForeColor = Theme.Warn;
                btnRtss.Text = I18n.T(rtssStage == "stop" ? "set.rtss.stopping" : "ov.rtss.installing");
                btnRtss.Primary = true;
                // 启动/停止这几秒按钮收起来:这时候连点,会把还没起来的实例又杀一遍。
                btnRtss.Visible = !uninstalling && rtssStage != "start" && rtssStage != "stop";
                rtssSub.Text = Rtss.StageText(rtssPercent, rtssStage);
                LayoutRtssButtons();
                InvalidateRtss();
                return;
            }

            if (Rtss.Running)
            {
                rtssTitle.Text = I18n.T("set.rtss.running");
                rtssTitle.ForeColor = Theme.Accent;
                // 同一个按钮:运行中它就是“禁用”。
                btnRtss.Text = I18n.T("set.rtss.disable");
                btnRtss.Primary = false;
                rtssSub.Text = I18n.T("set.rtss.note");
            }
            else if (installed)
            {
                rtssTitle.Text = I18n.T("set.rtss.installed");
                rtssTitle.ForeColor = Theme.Warn;
                btnRtss.Text = I18n.T("ov.rtss.start");
                btnRtss.Primary = true;
                rtssSub.Text = I18n.T("set.rtss.note");
            }
            else
            {
                rtssTitle.Text = I18n.T("set.rtss.missing");
                rtssTitle.ForeColor = Theme.Text;
                btnRtss.Text = I18n.T("ov.rtss.install");
                btnRtss.Primary = true;
                rtssSub.Text = I18n.T("set.rtss.note");
            }
            LayoutRtssButtons();
            InvalidateRtss();
        }

        /// <summary>
        /// 自绘控件改了文字不会自己重画(每秒的整页刷新最多晚一秒才轮到),
        /// 启停切换这种一眼就能看出来的地方当场刷一次。
        /// </summary>
        private void InvalidateRtss()
        {
            rtssTitle.Invalidate();
            rtssSub.Invalidate();
            btnRtss.Invalidate();
            btnRtssUninstall.Invalidate();
        }

        /// <summary>状态行与按钮同一行;说明单独一行铺满卡片宽度。</summary>
        private void LayoutRtssButtons()
        {
            if (btnRtss == null) return;
            int pad = Ui.Px(24);
            int right = rtssCard.ClientSize.Width - pad;
            int bw1 = Ui.Px(110), bh1 = Ui.Px(30);
            int bw2 = Ui.Px(72), bh2 = Ui.Px(26), gapB = Ui.Px(8);
            int rowY = Ui.Px(40);
            int unX = right - bw2;
            btnRtssUninstall.SetBounds(unX, rowY + Ui.Px(2), bw2, bh2);
            int mainX = btnRtssUninstall.Visible ? unX - gapB - bw1 : right - bw1;
            btnRtss.SetBounds(mainX, rowY, bw1, bh1);
            // 状态文字只占到按钮左边,长英文不会钻到按钮底下。
            int textRight = btnRtss.Visible ? mainX : right;
            int titleW = textRight - pad - Ui.Px(12);
            if (titleW > 0) rtssTitle.SetBounds(pad, Ui.Px(42), titleW, Ui.Px(22));
            rtssSub.SetBounds(pad, Ui.Px(74), right - pad, Ui.Px(24));
        }

        /// <summary>一个按钮管三件事:没装就装,装了没开就启动,开着就禁用。</summary>
        private void OnRtssClick()
        {
            if (rtssBusy) return;

            if (!Rtss.Installed)
            {
                rtssBusy = true;
                rtssStage = "download";
                rtssPercent = 0;
                UpdateRtssStatus();
                Rtss.InstallAsync(RtssProgress);
                return;
            }

            RunRtssJob(!Rtss.Running);
        }

        /// <summary>
        /// 启停整段都放在后台做成串行任务:前一次没结束前按钮不可点。
        /// 以前是点一下就发一次启动/结束请求,连点几次就会撞上还没退干净的旧实例,
        /// RTSS 起来又秒退,最后怎么点都起不来。
        /// </summary>
        private void RunRtssJob(bool start)
        {
            if (rtssBusy) return;
            rtssBusy = true;
            rtssStage = start ? "start" : "stop";
            rtssPercent = 100;
            UpdateRtssStatus();

            var t = new System.Threading.Thread(delegate()
            {
                bool ok = false;
                try
                {
                    if (start)
                    {
                        ok = Rtss.Launch() && WaitRtss(true, 12000);
                        // 起不来就把残留的钩子加载器一并清掉,下一次点才有机会成功。
                        if (!ok) Rtss.Stop();
                    }
                    else
                    {
                        Rtss.Stop();
                        ok = WaitRtss(false, 8000);
                    }
                }
                catch (Exception ex) { Log.Write("rtss job: " + ex.Message); }

                if (!IsHandleCreated) return;
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (rtssStage == "start" || rtssStage == "stop")
                        {
                            rtssBusy = false;
                            rtssStage = "";
                        }
                        UpdateRtssStatus();
                        if (start && !ok) Host.Toast(I18n.T("set.rtss.startfail"));
                    });
                }
                catch (InvalidOperationException) { }
            });
            t.IsBackground = true;
            t.Name = "rtss-job";
            t.Start();
        }

        /// <summary>等 RTSS 到达预期的开/关状态,超时就如实返回 false。</summary>
        private static bool WaitRtss(bool want, int ms)
        {
            for (int waited = 0; ; waited += 250)
            {
                if (Rtss.Running == want) return true;
                if (waited >= ms) return Rtss.Running == want;
                System.Threading.Thread.Sleep(250);
            }
        }

        /// <summary>
        /// 卸载:先弹第二道确认(要重启电脑),确认后才调 RTSS 自己的卸载器。
        /// 卸载器可能要重启才能把注入的钩子彻底清掉,所以结束前会再问一次要不要现在重启。
        /// </summary>
        private void OnRtssUninstall()
        {
            if (rtssBusy) return;
            DialogResult r = MessageBox.Show(this,
                I18n.T("set.rtss.uninstall.ask"),
                I18n.T("set.rtss.uninstall.title"),
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.OK) return;

            rtssBusy = true;
            rtssStage = "uninstall";
            rtssPercent = 100;
            UpdateRtssStatus();
            Rtss.UninstallAsync(OnRtssUninstalled);
        }

        /// <summary>卸载回调来自后台线程,切回 UI 线程再动控件。</summary>
        private void OnRtssUninstalled(bool ok)
        {
            if (!IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate { ApplyRtssUninstalled(ok); });
            }
            catch (InvalidOperationException) { }
        }

        private void ApplyRtssUninstalled(bool ok)
        {
            rtssBusy = false;
            rtssStage = "";
            Rtss.RefreshDetection();
            UpdateRtssStatus();

            if (!ok)
            {
                MessageBox.Show(this, I18n.T("set.rtss.uninstall.fail"),
                    I18n.T("set.rtss.uninstall.title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 卸载完不是马上生效:RTSS 注入的钩子要重启才彻底消失。
            if (MessageBox.Show(this, I18n.T("set.rtss.reboot.ask"),
                    I18n.T("set.rtss.reboot.title"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                System.Diagnostics.Process.Start(Native.System32("shutdown.exe"), "/r /t 10 /c \"FrameForge: restarting after RTSS uninstall\"");
            }
            catch (Exception ex)
            {
                Log.Write("rtss reboot: " + ex.Message);
                MessageBox.Show(this, I18n.T("set.rtss.reboot.manual"),
                    I18n.T("set.rtss.reboot.title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>安装回调来自后台线程,切回 UI 线程再动控件。</summary>
        private void RtssProgress(int percent, string stage)
        {
            if (!IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate { ApplyRtssProgress(percent, stage); });
            }
            catch (InvalidOperationException) { }
        }

        private void ApplyRtssProgress(int percent, string stage)
        {
            if (!rtssBusy) return;
            if (stage == "done" || stage == "fail")
            {
                // 结束态只清标志,文案统一交给 UpdateRtssStatus 决定。
                rtssBusy = false;
                rtssStage = "";
                Rtss.RefreshDetection();
                if (stage == "fail" && !Rtss.OpenDownloadPage()) Log.Write("rtss: open page failed");
                UpdateRtssStatus();
                return;
            }
            rtssStage = stage;
            rtssPercent = percent < 0 ? 0 : (percent > 100 ? 100 : percent);
            UpdateRtssStatus();
            SyncRealBoost();
        }

        /// <summary>切换触发方式:按阈值看占用,按时间看间隔。</summary>
        private void SyncMemMode()
        {
            bool byTime = Host.St.MemAutoMode == "interval";
            sldThreshold.Label = byTime ? I18n.T("set.meminterval") : I18n.T("set.threshold");
            sldThreshold.Unit = byTime ? I18n.T("set.min") : "%";
            if (byTime)
            {
                sldThreshold.Min = 5;
                sldThreshold.Max = 60;
                sldThreshold.SetSilent(Host.St.MemIntervalMin);
            }
            else
            {
                sldThreshold.Min = 60;
                sldThreshold.Max = 95;
                sldThreshold.SetSilent(Host.St.MemThreshold);
            }
        }

        public override void Refresh(SysSample s)
        {
            if (s == null) return;
            memInfo.Text = Fmt.Pair(s.RamUsed, s.RamTotal) + (s.RamPct >= 0 ? "   ·   " + s.RamPct.ToString("0") + "%" : "");
            // RTSS 也可能在托盘里被手动开关,每秒对一次,按钮文案不会和实际状态脱节。
            UpdateRtssStatus();
            SyncRealBoost();
        }

        // ---------------- 布局 ----------------

        private static Card NewCard()
        {
            var c = new Card();
            // 卡片自身用卡片色:子控件继承同一个 BackColor,
            // 自绘标签铺底时才不会在卡片上打出背景色的方块。
            c.BackColor = Theme.Card;
            return c;
        }

        private static TextLabel CardHeader(Card c, string text)
        {
            var l = new TextLabel();
            // 区块标题要比行标题(9.8)略大一档,层级才不会倒过来。
            l.Size = 10.2f;
            l.Style = FontStyle.Bold;
            l.ForeColor = Theme.Text;
            l.Text = text;
            l.Name = "header";
            c.Controls.Add(l);
            return l;
        }

        private static TextLabel RowTitle(string text)
        {
            var l = new TextLabel();
            l.Size = 9.8f;
            l.Text = text;
            return l;
        }

        private static TextLabel RowSub(string text)
        {
            var l = new TextLabel();
            l.Size = 8.2f;
            l.ForeColor = Theme.Sub;
            l.Ellipsis = true;
            l.Text = text;
            return l;
        }

        /// <summary>快捷键右侧的按键提示,右对齐弱化显示。</summary>
        private static TextLabel RowKey(string text)
        {
            var l = new TextLabel();
            l.Size = 8.5f;
            l.ForeColor = Theme.Faint;
            l.Align = ContentAlignment.MiddleRight;
            l.Text = text;
            return l;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        /// <summary>进入设置时重查外部状态；不在每次页面刷新时访问计划任务。</summary>
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && tgAuto != null)
            {
                Host.AutoStartup.Enqueue(null);
                UpdateStatus();
            }
        }

        private void LayoutCards()
        {
            if (Width <= 0 || Height <= 0) return;
            int gap = Ui.Px(16);
            int colW = (Width - gap) / 2;
            int rightX = colW + gap;
            int rightW = Width - rightX;

            int genH = Ui.Px(342);
            int hotH = Ui.Px(148);
            int aboutH = Height - genH - hotH - gap * 2;
            if (aboutH < Ui.Px(164))
            {
                aboutH = Ui.Px(164);
                hotH = Math.Max(Ui.Px(142), Height - genH - aboutH - gap * 2);
                genH = Math.Max(Ui.Px(322), Height - hotH - aboutH - gap * 2);
            }

            int memH = Ui.Px(168);
            int fpsH = Ui.Px(150);
            int rtssH = Ui.Px(112);
            int adminH = Height - memH - fpsH - rtssH - gap * 3;
            if (adminH < Ui.Px(160))
            {
                adminH = Ui.Px(160);
                memH = Math.Max(Ui.Px(168), Height - fpsH - rtssH - adminH - gap * 3);
            }

            genCard.SetBounds(0, 0, colW, genH);
            hotCard.SetBounds(0, genH + gap, colW, hotH);
            aboutCard.SetBounds(0, genH + hotH + gap * 2, colW, aboutH);
            memCard.SetBounds(rightX, 0, rightW, memH);
            fpsCard.SetBounds(rightX, memH + gap, rightW, fpsH);
            rtssCard.SetBounds(rightX, memH + fpsH + gap * 2, rightW, rtssH);
            adminCard.SetBounds(rightX, memH + fpsH + rtssH + gap * 3, rightW, adminH);

            int pad = Ui.Px(24);
            int toggleW = Ui.Px(48);
            int segW = Ui.Px(168);

            PlaceHeader(genCard, pad);
            langTitle.SetBounds(pad, Ui.Px(40), Ui.Px(80), Ui.Px(28));
            segLang.SetBounds(colW - pad - segW, Ui.Px(38), segW, Ui.Px(30));
            themeTitle.SetBounds(pad, Ui.Px(78), Ui.Px(80), Ui.Px(28));
            segTheme.SetBounds(colW - pad - segW, Ui.Px(76), segW, Ui.Px(30));

            // 常规卡的单行开关不再配副标题:标题本身就说明了作用,省下的一行让卡片更紧凑。
            traySub.Visible = false;
            boostProfileSub.Visible = false;
            updateSub.Visible = false;

            int autoX = colW - pad - toggleW;
            autoTitle.SetBounds(pad, Ui.Px(110), Ui.Px(146), Ui.Px(22));
            btnAutoRepair.SetBounds(autoX - Ui.Px(115), Ui.Px(109), Ui.Px(108), Ui.Px(23));
            tgAuto.SetBounds(autoX, Ui.Px(110), toggleW, Ui.Px(22));
            LayoutStartupStatus();

            trayTitle.SetBounds(pad, Ui.Px(138), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(22));
            tgTray.SetBounds(colW - pad - toggleW, Ui.Px(138), toggleW, Ui.Px(22));

            boostProfileTitle.SetBounds(pad, Ui.Px(166), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(22));
            tgBoostProfile.SetBounds(colW - pad - toggleW, Ui.Px(166), toggleW, Ui.Px(22));

            updateTitle.SetBounds(pad, Ui.Px(194), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(22));
            tgUpdates.SetBounds(colW - pad - toggleW, Ui.Px(194), toggleW, Ui.Px(22));

            showGraphTitle.SetBounds(pad, Ui.Px(222), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(22));
            tgShowGraph.SetBounds(colW - pad - toggleW, Ui.Px(222), toggleW, Ui.Px(22));

            osdToastTitle.SetBounds(pad, Ui.Px(250), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(22));
            tgOsdToast.SetBounds(colW - pad - toggleW, Ui.Px(250), toggleW, Ui.Px(22));

            realBoostTitle.SetBounds(pad, Ui.Px(280), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(20));
            realBoostSub.SetBounds(pad, Ui.Px(301), colW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(16));
            tgRealBoost.SetBounds(colW - pad - toggleW, Ui.Px(282), toggleW, Ui.Px(24));

            PlaceHeader(memCard, pad);
            // 模式选择放在标题下方左侧,右侧留给开关,两者不再抢同一块位置。
            int segMemW = Ui.Px(160);
            memAutoTitle.SetBounds(pad, Ui.Px(44), rightW - pad * 2 - toggleW - Ui.Px(10), Ui.Px(20));
            tgMemAuto.SetBounds(rightW - pad - toggleW, Ui.Px(46), toggleW, Ui.Px(24));
            segMemMode.SetBounds(pad, Ui.Px(68), segMemW, Ui.Px(26));
            sldThreshold.SetBounds(pad, Ui.Px(100), rightW - pad * 2, Ui.Px(40));
            memInfo.SetBounds(pad, memH - Ui.Px(22), rightW - pad * 2, Ui.Px(18));

            PlaceHeader(fpsCard, pad);
            fpsStatus.SetBounds(pad, Ui.Px(44), rightW - pad * 2, Ui.Px(20));
            fpsNote.SetBounds(pad, Ui.Px(66), rightW - pad * 2, Ui.Px(40));
            int bw = Ui.Px(132), bh = Ui.Px(30);
            btnFps.SetBounds(rightW - pad - bw, fpsH - bh - Ui.Px(14), bw, bh);
            // 两个独立入口：无样本重试不重新下载；下载失败不会替代已安装组件的采集状态。
            int retryW = Math.Max(1, Math.Min(Ui.Px(104), rightW - pad * 2 - bw - Ui.Px(8)));
            btnRetryFps.SetBounds(rightW - pad - bw - Ui.Px(8) - retryW, fpsH - bh - Ui.Px(14), retryW, bh);

            PlaceHeader(rtssCard, pad);
            // 状态行与按钮同一行,说明放到下一行,不再和按钮抢宽度。
            LayoutRtssButtons();

            // 管理员卡与关于卡会吃掉窗口剩余的整块高度:把多出来的空白
            // 均摊进各行之间的间距,内容铺满卡片,标题下方不会空一大截。
            PlaceHeader(adminCard, pad);
            // 卡片够高才铺开权限清单;窗口太矮时只留状态、说明和按钮,不硬塞导致重叠。
            bool caps = adminH >= Ui.Px(248);
            int adminExtra = Math.Max(0, adminH - Ui.Px(caps ? 248 : 160));
            // 重启按钮挪到状态行右侧,说明文字就能占满整行,不会被挤成省略号。
            int statusY = Ui.Px(44) + adminExtra / 8;
            // 固定让出按钮宽度:状态标签不能盖到按钮上,否则按钮只剩上下两条边。
            adminStatus.SetBounds(pad, statusY, rightW - pad * 2 - bw - Ui.Px(10), Ui.Px(22));
            btnAdmin.SetBounds(rightW - pad - bw, statusY - Ui.Px(4), bw, bh);

            int noteY = statusY + Ui.Px(38);
            adminNote.SetBounds(pad, noteY, rightW - pad * 2, Ui.Px(36));

            adminLine.Visible = caps;
            for (int i = 0; i < adminItems.Length; i++)
            {
                adminItems[i].Visible = caps;
                adminMarks[i].Visible = caps;
            }

            if (caps)
            {
                // 权限清单铺在说明和底部按钮之间,多出来的高度按行距均摊。
                int listTop = noteY + Ui.Px(42) + adminExtra / 8;
                int step = Ui.Px(22) + adminExtra / 24;
                adminLine.SetBounds(pad, listTop, rightW - pad * 2, Ui.Px(1));
                for (int i = 0; i < adminItems.Length; i++)
                {
                    int y = listTop + Ui.Px(9) + i * step;
                    adminItems[i].SetBounds(pad, y, rightW - pad * 2 - Ui.Px(62), Ui.Px(20));
                    adminMarks[i].SetBounds(rightW - pad - Ui.Px(58), y, Ui.Px(58), Ui.Px(20));
                }
            }

            int rowY2 = adminH - bh - Ui.Px(16);
            btnWhitelist.SetBounds(pad, rowY2, bw, bh);
            btnRestore.SetBounds(pad + bw + Ui.Px(8), rowY2, rightW - pad * 2 - bw - Ui.Px(8), bh);

            PlaceHeader(hotCard, pad);
            int keyW = Ui.Px(150);
            hotOvTitle.SetBounds(pad, Ui.Px(44), colW - pad * 2 - keyW - Ui.Px(8), Ui.Px(26));
            hotOvKey.SetBounds(colW - pad - keyW, Ui.Px(44), keyW, Ui.Px(26));
            hotBoostTitle.SetBounds(pad, Ui.Px(76), colW - pad * 2 - keyW - Ui.Px(8), Ui.Px(26));
            hotBoostKey.SetBounds(colW - pad - keyW, Ui.Px(76), keyW, Ui.Px(26));
            hotFlTitle.SetBounds(pad, Ui.Px(108), colW - pad * 2 - keyW - Ui.Px(8), Ui.Px(26));
            hotFlKey.SetBounds(colW - pad - keyW, Ui.Px(108), keyW, Ui.Px(26));

            PlaceHeader(aboutCard, pad);
            // 关于卡最小只需 174 逻辑像素:版本、声明、环境各一行,按钮收在卡内。
            // 之前按 228 算,窗口高度不够时按钮会被卡片下沿裁掉。
            int aboutExtra = Math.Max(0, aboutH - Ui.Px(174));
            int versionY = Ui.Px(44) + aboutExtra / 8;
            int diagW = Ui.Px(142);
            aboutName.SetBounds(pad, versionY, colW - pad * 2 - diagW - Ui.Px(8), Ui.Px(22));
            btnDiagnostics.SetBounds(colW - pad - diagW, versionY - Ui.Px(3), diagW, Ui.Px(26));
            aboutNotice.SetBounds(pad, Ui.Px(70) + aboutExtra * 2 / 8, colW - pad * 2, Ui.Px(30));
            aboutEnv.SetBounds(pad, Ui.Px(104) + aboutExtra * 5 / 8, colW - pad * 2, Ui.Px(18));
            // 日志与“立即检查”并排,给更新一个不用进设置开关的入口。
            int btnHalf = (colW - pad * 2 - Ui.Px(8)) / 2;
            int aboutBtnY = Ui.Px(128) + aboutExtra * 7 / 8;
            btnLog.SetBounds(pad, aboutBtnY, btnHalf, bh);
            btnCheckUpdate.SetBounds(pad + btnHalf + Ui.Px(8), aboutBtnY, btnHalf, bh);
        }

        private static void PlaceHeader(Card c, int pad)
        {
            foreach (Control ctl in c.Controls)
            {
                if (ctl.Name == "header")
                {
                    ctl.SetBounds(pad, Ui.Px(12), c.Width - pad * 2, Ui.Px(20));
                    return;
                }
            }
        }
    }

    // =====================================================================
    //  滤镜页
    // =====================================================================
    public class FilterPage : Page
    {
        private readonly Card modeCard, presetCard, customCard;
        private readonly TextLabel modeTitle, modeNote, presetTitle, customTitle, compareTitle, compareSub;
        private readonly Segmented mode, presetGroup;
        private readonly Chip[] chips = new Chip[Filter.PresetKeys.Length];
        private readonly FilterPreview preview;

        public override void Warm()
        {
            if (preview != null) preview.Warm();
        }
        private readonly Slider sIntensity, sBright, sContrast, sSat, sWarm, sTint, sDark, sVibrance;
        private readonly FlatButton resetBtn, iccAdd, iccRename, iccRemove;
        private readonly TextLabel iccEmpty;
        private readonly TextLabel iccCount;
        private readonly List<Chip> iccChips = new List<Chip>();
        private readonly ToolTip tips;
        private readonly Timer brightTimer;
        private readonly Timer applyTimer;
        private int brightPending;
        private long brightnessRoute;
        private string iccError = "";
        // 0 = 通用,1 = 热门游戏,2 = ICC;只是分组显示,不写进设置。
        private int group;
        private const int MaxIcc = 8;

        public FilterPage(MainForm host) : base(host)
        {
            modeCard = NewCard();
            presetCard = NewCard();
            customCard = NewCard();

            modeTitle = Header(I18n.T("flt.title"));
            mode = new Segmented();
            mode.Items = new string[]
            {
                I18n.T("flt.mode.off"), I18n.T("flt.mode.game"), I18n.T("flt.mode.always")
            };
            mode.SetSilent(ModeIndex(host.St.FilterMode));
            mode.Changed += delegate
            {
                Host.EndGameFilterOverride();
                Host.St.FilterMode = mode.Selected;
                Host.St.Save();
                Host.ApplyFilter(true);
                // FF-038：HDR/ACM 下系统会绕过色调调整，切到开启时明确告知一次。
                if (Host.St.FilterMode > 0 && Sys.Filter.HdrActive && Sys.Filter.StatusKey != "flt.capture.paused")
                    Host.Toast(I18n.T("flt.hdr"));
                UpdateNote();
            };

            preview = new FilterPreview();

            modeNote = new TextLabel();
            modeNote.Size = 9f;
            modeNote.ForeColor = Theme.Sub;
            modeNote.Wrap = true;

            compareTitle = new TextLabel();
            compareTitle.Text = I18n.T("flt.compare.title");
            compareTitle.Size = 10.2f;
            compareTitle.Style = FontStyle.Bold;
            compareTitle.ForeColor = Theme.Text;
            compareTitle.Wrap = true;

            compareSub = new TextLabel();
            compareSub.Text = I18n.T("flt.compare.sub");
            compareSub.Size = 8.6f;
            compareSub.ForeColor = Theme.Sub;
            compareSub.Wrap = true;
            compareSub.Align = ContentAlignment.TopLeft;

            modeCard.Controls.Add(modeTitle);
            modeCard.Controls.Add(mode);
            modeCard.Controls.Add(preview);
            modeCard.Controls.Add(modeNote);
            modeCard.Controls.Add(compareTitle);
            modeCard.Controls.Add(compareSub);

            presetTitle = Header(I18n.T("flt.preset"));
            presetCard.Controls.Add(presetTitle);

            // 预设分两组显示:通用调色和按游戏调的方案混在一行会看不清重点。
            group = Filter.IsGamePreset(host.St.FilterPreset) ? 1 : 0;
            presetGroup = new Segmented();
            presetGroup.Items = new string[]
            {
                I18n.T("flt.group.general"), I18n.T("flt.group.game"), I18n.T("flt.group.icc")
            };
            presetGroup.SetSilent(group);
            presetGroup.Changed += delegate
            {
                group = presetGroup.Selected;
                LayoutCards();
            };
            presetCard.Controls.Add(presetGroup);

            tips = new ToolTip();
            tips.InitialDelay = 320;
            tips.AutoPopDelay = 15000;

            for (int i = 0; i < chips.Length; i++)
            {
                chips[i] = new Chip();
                chips[i].Text = I18n.T(Filter.PresetKeys[i]);
                chips[i].FontPt = 9f;
                chips[i].Selected = host.St.FilterPreset == i;
                int idx = i;
                chips[i].Click += delegate { PickPreset(idx); };
                if (Filter.IsGamePreset(i)) tips.SetToolTip(chips[i], I18n.T(Filter.PresetKeys[i] + ".tip"));
                presetCard.Controls.Add(chips[i]);
            }

            customTitle = Header(I18n.T("flt.custom"));
            resetBtn = new FlatButton();
            resetBtn.Primary = false;
            resetBtn.FontPt = 8.5f;
            resetBtn.Text = I18n.T("flt.reset");
            resetBtn.Click += delegate { ResetCustom(); };

            // ICC 是预设的第三个分组:点「＋」从文件导入,导入后随时可以重命名或移除。
            iccAdd = new FlatButton();
            iccAdd.Primary = true;
            iccAdd.FontPt = 11f;
            iccAdd.Text = "+";
            iccAdd.Click += delegate { BrowseIcc(); };
            tips.SetToolTip(iccAdd, I18n.T("flt.icc.add"));

            iccRename = new FlatButton();
            iccRename.Primary = false;
            iccRename.FontPt = 8.5f;
            iccRename.Text = I18n.T("flt.icc.rename");
            iccRename.Click += delegate { RenameOrRelinkIcc(); };

            iccRemove = new FlatButton();
            iccRemove.Primary = false;
            iccRemove.FontPt = 8.5f;
            iccRemove.Text = I18n.T("flt.icc.remove");
            iccRemove.Click += delegate { RemoveIcc(); };

            iccEmpty = new TextLabel();
            iccEmpty.Size = 8.5f;
            iccEmpty.ForeColor = Theme.Faint;
            iccEmpty.Align = ContentAlignment.MiddleCenter;
            iccEmpty.Text = I18n.T("flt.icc.empty");

            iccCount = new TextLabel();
            iccCount.Size = 8.5f;
            iccCount.ForeColor = Theme.Faint;
            iccCount.Text = "";

            presetCard.Controls.Add(iccAdd);
            presetCard.Controls.Add(iccRename);
            presetCard.Controls.Add(iccCount);
            presetCard.Controls.Add(iccRemove);
            presetCard.Controls.Add(iccEmpty);

            sIntensity = MakeSlider(I18n.T("flt.intensity"), 0, 100, "%", host.St.FilterIntensity);

            // 预览随拖动即时更新,真正写 DWM / Gamma LUT 则做短暂防抖,
            // 避免一次拖动连续重建系统颜色效果链。
            applyTimer = new Timer();
            applyTimer.Interval = 100;
            applyTimer.Tick += delegate
            {
                applyTimer.Stop();
                Host.ApplyFilter();
            };

            // 亮度直接写显示器硬件背光(DDC/CI),不再进滤镜矩阵。
            brightTimer = new Timer();
            brightTimer.Interval = 180;
            brightTimer.Tick += delegate
            {
                brightTimer.Stop();
                if (Display.RouteChanged(brightnessRoute)) { RefreshBrightness(); return; }
                if (!Display.TrySet(brightPending, brightnessRoute))
                {
                    Host.Toast(I18n.T("flt.bright.fail"));
                    RefreshBrightness();
                }
            };
            sBright = new Slider();
            sBright.Label = I18n.T("flt.brightness");
            sBright.Min = 0;
            sBright.Max = 100;
            sBright.Unit = "%";
            sBright.SetSilent(0);
            sBright.Changed += delegate
            {
                brightPending = sBright.Value;
                brightTimer.Stop();
                brightTimer.Start();
            };

            sContrast = MakeSlider(I18n.T("flt.contrast"), -100, 100, "", host.St.FilterContrast);
            sSat = MakeSlider(I18n.T("flt.saturation"), -100, 100, "", host.St.FilterSaturation);
            sWarm = MakeSlider(I18n.T("flt.warmth"), -100, 100, "", host.St.FilterWarmth);
            sTint = MakeSlider(I18n.T("flt.tint"), -100, 100, "", host.St.FilterTint);
            sDark = MakeSlider(I18n.T("flt.dark"), 0, 100, "", host.St.FilterDark);
            sVibrance = MakeSlider(I18n.T("flt.vibrance"), 0, 100, "", host.St.FilterVibrance);

            // 暗部场景平衡 / 数字振动各带一个独立开关,ICC 生效时也能单独叠加。
            sDark.ShowSwitch = true;
            sDark.Switched = host.St.FilterDarkOn;
            sDark.SwitchChanged += delegate { CommitCustom(); };
            sVibrance.ShowSwitch = true;
            sVibrance.Switched = host.St.FilterVibranceOn;
            sVibrance.SwitchChanged += delegate { CommitCustom(); };

            customCard.Controls.Add(customTitle);
            customCard.Controls.Add(resetBtn);
            customCard.Controls.Add(sIntensity);
            customCard.Controls.Add(sBright);
            customCard.Controls.Add(sContrast);
            customCard.Controls.Add(sSat);
            customCard.Controls.Add(sWarm);
            customCard.Controls.Add(sTint);
            customCard.Controls.Add(sDark);
            customCard.Controls.Add(sVibrance);

            Controls.Add(modeCard);
            Controls.Add(presetCard);
            Controls.Add(customCard);

            UpdateNote();
            UpdatePreview();
            RebuildIccChips();
            UpdateIcc();
            LayoutCards();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (brightTimer == null || applyTimer == null || sBright == null) return;
            if (!Visible)
            {
                brightTimer.Stop();
                if (applyTimer.Enabled)
                {
                    applyTimer.Stop();
                    Host.ApplyFilter();
                }
                return;
            }
            Display.Attach(Host.Handle);
            RefreshBrightness();
            Refresh(null);
        }

        private void RefreshBrightness()
        {
            brightTimer.Stop();
            int v, lo, hi;
            bool ok = Display.TryGet(out v, out lo, out hi);
            brightnessRoute = Display.BrightnessRoute;
            sBright.Enabled = ok;
            sBright.Label = I18n.T(ok ? "flt.brightness" : "flt.brightness.unsupported");
            tips.SetToolTip(sBright, ok ? Display.MonitorName : I18n.T("flt.brightness.unsupported"));
            if (ok)
            {
                sBright.Min = lo;
                sBright.Max = hi;
                sBright.Unit = hi == 100 ? "%" : "";
                sBright.SetSilent(v);
            }
            sBright.Invalidate();
        }

        public override void Refresh(SysSample sample)
        {
            if (!Visible) return;
            if (Display.RouteChanged(brightnessRoute)) RefreshBrightness();
            string before = iccError;
            UpdateIcc();
            if (!string.Equals(before, iccError, StringComparison.Ordinal))
            {
                // A vanished profile must stop affecting the live display, not just the preview.
                Host.ApplyFilter();
                UpdatePreview();
            }
            UpdateNote();
        }

        private static Card NewCard()
        {
            var c = new Card();
            // 卡片自身用卡片色:子控件继承同一个 BackColor,
            // 自绘标签铺底时才不会在卡片上打出背景色的方块。
            c.BackColor = Theme.Card;
            return c;
        }

        private static TextLabel Header(string text)
        {
            var l = new TextLabel();
            // 与其它页的区块标题保持同一字号(行标题 9.8,区块标题 10.2)。
            l.Size = 10.2f;
            l.Style = FontStyle.Bold;
            l.ForeColor = Theme.Text;
            l.Text = text;
            return l;
        }

        private Slider MakeSlider(string label, int min, int max, string unit, int value)
        {
            var s = new Slider();
            s.Label = label;
            s.Min = min;
            s.Max = max;
            s.Unit = unit;
            s.SetSilent(value);
            s.Changed += delegate { CommitCustom(); };
            return s;
        }

        private static int ModeIndex(int v)
        {
            if (v < 0) return 0;
            return v > 2 ? 2 : v;
        }

        private void PickPreset(int idx)
        {
            // 只能有一个滤镜:选预设就等于放弃 ICC。
            Host.St.FilterIcc = "";
            SelectPreset(idx);
            Host.St.Save();
            Host.ApplyFilter();
            UpdatePreview();
            UpdateIcc();
            UpdateNote();
        }

        /// <summary>把预设分组里的选中项切到 idx,ICC 被顶掉时也靠它把高亮挪回去。</summary>
        private void SelectPreset(int idx)
        {
            Host.EndGameFilterOverride();
            Host.St.FilterPreset = idx;
            for (int i = 0; i < chips.Length; i++)
            {
                bool on = i == idx;
                if (chips[i].Selected == on) continue;
                chips[i].Selected = on;
                chips[i].Invalidate();
            }
        }

        private void CommitCustom()
        {
            Host.EndGameFilterOverride();
            Host.St.FilterIntensity = sIntensity.Value;
            Host.St.FilterContrast = sContrast.Value;
            Host.St.FilterSaturation = sSat.Value;
            Host.St.FilterWarmth = sWarm.Value;
            Host.St.FilterTint = sTint.Value;
            Host.St.FilterDark = sDark.Value;
            Host.St.FilterDarkOn = sDark.Switched;
            Host.St.FilterVibrance = sVibrance.Value;
            Host.St.FilterVibranceOn = sVibrance.Switched;
            Host.SaveSettingsSoon();
            UpdatePreview();
            applyTimer.Stop();
            applyTimer.Start();
        }

        private void ResetCustom()
        {
            sIntensity.SetSilent(100);
            sContrast.SetSilent(0);
            sSat.SetSilent(0);
            sWarm.SetSilent(0);
            sTint.SetSilent(0);
            sDark.SetSilent(50);
            sDark.Switched = false;
            sVibrance.SetSilent(50);
            sVibrance.Switched = false;
            CommitCustom();
        }

        private void UpdatePreview()
        {
            preview.SetMatrix(Filter.Current(Host.St));
        }

        /// <summary>打开文件选择框,选中后走导入流程。</summary>
        private void BrowseIcc()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = I18n.T("flt.icc.upload");
                dlg.Filter = I18n.T("flt.icc.filter");
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(Host) != DialogResult.OK) return;
                ImportIccPath(dlg.FileName);
            }
        }

        /// <summary>
        /// 导入一个 .icc/.icm:先解析,解析不过只提示不动当前状态;
        /// 解析通过再让用户起名字,然后加入列表并立即生效。
        /// </summary>
        private void ImportIccPath(string path)
        {
            string err;
            if (Icc.Load(path, out err) == null)
            {
                // LUT 型配置文件单独给一句能照着办的提示,其余错误照旧带上技术原因。
                Host.Toast(err == "lut profile" ? I18n.T("flt.icc.lut") : I18n.T("flt.icc.bad") + " " + err);
                return;
            }

            string def = Settings.CleanIccName(System.IO.Path.GetFileNameWithoutExtension(path));
            if (def.Length == 0) def = I18n.T("flt.icc.name.default");
            string name;
            if (!DialogBox.Prompt(Host, I18n.T("flt.icc.name.title"), I18n.T("flt.icc.name.body"), def, out name)) return;
            name = Settings.CleanIccName(name);
            if (name.Length == 0) name = def;

            Settings.IccEntry hit = null;
            for (int i = 0; i < Host.St.IccList.Count; i++)
            {
                if (!string.Equals(Host.St.IccList[i].Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                hit = Host.St.IccList[i];
                break;
            }
            if (hit == null)
            {
                if (Host.St.IccList.Count >= MaxIcc)
                {
                    Host.Toast(I18n.T("flt.icc.full"));
                    return;
                }
                hit = new Settings.IccEntry();
                hit.Path = path;
                Host.St.IccList.Add(hit);
            }
            hit.Name = name;
            Host.St.FilterIcc = path;
            // 导入即启用,预设让位:两者只能有一个生效。
            SelectPreset(0);
            Host.St.Save();
            Host.ApplyFilter();
            UpdatePreview();
            RebuildIccChips();
            LayoutCards();
            UpdateIcc();
            UpdateNote();
            Host.Toast(I18n.T("flt.icc.ok", name));
        }

        /// <summary>点列表里的条目:点已选中的那个等于取消,回到纯 sRGB。</summary>
        private void PickIcc(string path)
        {
            if (string.Equals(Host.St.FilterIcc, path, StringComparison.OrdinalIgnoreCase))
                Host.St.FilterIcc = "";
            else
            {
                string error;
                if (Icc.Load(path, out error) == null)
                {
                    RelinkIcc(path);
                    return;
                }
                Host.St.FilterIcc = path;
                SelectPreset(0);
            }
            Host.St.Save();
            Host.ApplyFilter();
            UpdatePreview();
            UpdateIcc();
            UpdateNote();
        }

        private void RelinkIcc(string broken)
        {
            if (string.IsNullOrEmpty(broken)) return;
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = I18n.T("flt.icc.relink");
                dlg.Filter = I18n.T("flt.icc.filter");
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(Host) != DialogResult.OK) return;

                string replacement = dlg.FileName, error;
                if (Icc.Load(replacement, out error) == null)
                {
                    Host.Toast(I18n.T("flt.icc.bad") + " " + error);
                    return;
                }

                Settings.IccEntry stale = null, existing = null;
                foreach (Settings.IccEntry entry in Host.St.IccList)
                {
                    if (string.Equals(entry.Path, broken, StringComparison.OrdinalIgnoreCase)) stale = entry;
                    if (string.Equals(entry.Path, replacement, StringComparison.OrdinalIgnoreCase)) existing = entry;
                }
                if (stale == null) return;
                if (existing == null || existing == stale) stale.Path = replacement;
                // If it was imported before, select that entry instead of creating a duplicate.
                Host.St.FilterIcc = replacement;
                SelectPreset(0);
                Host.St.Save();
                Host.ApplyFilter();
                UpdatePreview();
                RebuildIccChips();
                UpdateIcc();
                UpdateNote();
                LayoutCards();
            }
        }

        private void RenameOrRelinkIcc()
        {
            string path = Host.St.FilterIcc;
            if (string.IsNullOrEmpty(path)) return;
            string error;
            if (Icc.Load(path, out error) == null) RelinkIcc(path);
            else RenameIcc(path);
        }

        private void RemoveIcc()
        {
            if (string.IsNullOrEmpty(Host.St.FilterIcc)) return;
            for (int i = 0; i < Host.St.IccList.Count; i++)
            {
                if (!string.Equals(Host.St.IccList[i].Path, Host.St.FilterIcc, StringComparison.OrdinalIgnoreCase)) continue;
                Host.St.IccList.RemoveAt(i);
                break;
            }
            Host.St.FilterIcc = "";
            Host.St.Save();
            Host.ApplyFilter();
            UpdatePreview();
            RebuildIccChips();
            LayoutCards();
            UpdateIcc();
            UpdateNote();
        }

        /// <summary>重命名已导入的 ICC:随时可以改,只动列表里的名字,不碰文件。</summary>
        private void RenameIcc(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            Settings.IccEntry hit = null;
            for (int i = 0; i < Host.St.IccList.Count; i++)
            {
                if (!string.Equals(Host.St.IccList[i].Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                hit = Host.St.IccList[i];
                break;
            }
            if (hit == null) return;

            string name;
            if (!DialogBox.Prompt(Host, I18n.T("flt.icc.rename.title"), I18n.T("flt.icc.rename.body"), hit.Name, out name))
                return;
            name = Settings.CleanIccName(name);
            if (name.Length == 0) name = I18n.T("flt.icc.name.default");
            hit.Name = name;
            Host.St.Save();
            RebuildIccChips();
            LayoutCards();
            UpdateIcc();
            Host.Toast(I18n.T("flt.icc.renamed", name));
        }

        /// <summary>列表里每个 profile 一个 chip,按导入顺序排。</summary>
        private void RebuildIccChips()
        {
            for (int i = 0; i < iccChips.Count; i++)
            {
                presetCard.Controls.Remove(iccChips[i]);
                iccChips[i].Dispose();
            }
            iccChips.Clear();

            for (int i = 0; i < Host.St.IccList.Count; i++)
            {
                Settings.IccEntry e = Host.St.IccList[i];
                var c = new Chip();
                c.Text = e.Name;
                c.FontPt = 9f;
                c.Selected = string.Equals(e.Path, Host.St.FilterIcc, StringComparison.OrdinalIgnoreCase);
                string path = e.Path;
                c.Click += delegate { PickIcc(path); };
                // 右键直接改名字,不用先选中;左键仍然是启用/停用。
                c.MouseDown += delegate(object s2, MouseEventArgs me)
                {
                    if (me.Button == MouseButtons.Right) RenameIcc(path);
                };
                tips.SetToolTip(c, e.Path + "\n" + I18n.T("flt.icc.tip"));
                presetCard.Controls.Add(c);
                iccChips.Add(c);
            }
        }

        private void UpdateIcc()
        {
            bool selected = !string.IsNullOrEmpty(Host.St.FilterIcc);
            string error = "";
            bool usable = selected && Icc.Load(Host.St.FilterIcc, out error) != null;
            iccError = selected && !usable ? error : "";
            for (int i = 0; i < iccChips.Count && i < Host.St.IccList.Count; i++)
            {
                bool chosen = string.Equals(Host.St.IccList[i].Path, Host.St.FilterIcc, StringComparison.OrdinalIgnoreCase);
                bool on = chosen && usable;
                string label = Host.St.IccList[i].Name + (chosen && !usable ? " !" : "");
                if (iccChips[i].Selected == on && iccChips[i].Text == label) continue;
                iccChips[i].Selected = on;
                iccChips[i].Text = label;
                iccChips[i].Invalidate();
            }
            iccRemove.Enabled = selected;
            iccRename.Enabled = selected;
            iccRename.Text = I18n.T(selected && !usable ? "flt.icc.relink" : "flt.icc.rename");
            iccCount.Text = I18n.T("flt.icc.count", iccChips.Count, MaxIcc);
            iccCount.Visible = group == 2 && iccChips.Count > 0;
            iccRename.Visible = group == 2 && iccChips.Count > 0;
            iccRemove.Visible = group == 2 && iccChips.Count > 0;
            iccEmpty.Visible = group == 2 && iccChips.Count == 0;
        }

        private void UpdateNote()
        {
            bool icc = !string.IsNullOrEmpty(Host.St.FilterIcc);
            bool invalidIcc = !string.IsNullOrEmpty(iccError);
            string status = Filter.StatusKey;
            bool unsupported = status == null && !Filter.Supported;
            string key = invalidIcc ? "flt.icc.unavailable" : status ?? (unsupported ? "flt.unsupported" : icc ? "flt.icc.note" : "flt.note");
            modeNote.Text = I18n.T(key);
            modeNote.ForeColor = invalidIcc || unsupported || Filter.GammaPartial
                || (Filter.GammaRequested && !Filter.GammaActive) ? Theme.Warn : Theme.Faint;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        /// <summary>按当前分组铺预设按钮:通用 5 列、游戏 4 列,ICC 换成拖放区,其余分组隐藏。</summary>
        private void LayoutChips()
        {
            if (Width <= 0) return;
            int pad = Ui.Px(24);
            bool icc = group == 2;

            iccAdd.Visible = icc;
            iccCount.Visible = icc && iccChips.Count > 0;
            iccRename.Visible = icc && iccChips.Count > 0;
            iccRemove.Visible = icc && iccChips.Count > 0;
            iccEmpty.Visible = icc && iccChips.Count == 0;
            for (int i = 0; i < iccChips.Count; i++) iccChips[i].Visible = icc;
            if (icc)
            {
                for (int i = 0; i < chips.Length; i++) chips[i].Visible = false;
                LayoutIcc(pad);
                return;
            }

            int perRow = group == 1 ? 4 : 5;
            int cgap = Ui.Px(7);
            int cw = (Width - pad * 2 - cgap * (perRow - 1)) / perRow;
            int ch = Ui.Px(24);
            // 预设区压缩成轻量工具条,把主要空间留给真正需要观察细节的预览。
            int top = Ui.Px(36) + (group == 1 ? Ui.Px(10) : 0);
            int used = 0;
            for (int i = 0; i < chips.Length; i++)
            {
                bool show = Filter.IsGamePreset(i) == (group == 1);
                chips[i].Visible = show;
                if (!show) continue;
                int row = used / perRow, col = used % perRow;
                chips[i].SetBounds(pad + col * (cw + cgap), top + row * (ch + Ui.Px(3)), cw, ch);
                used++;
            }
        }

        /// <summary>ICC 分组:右上角是「＋导入 / 重命名 / 移除」,下面是自己命名的条目。</summary>
        private void LayoutIcc(int pad)
        {
            int total = Width - pad * 2;
            int y = Ui.Px(46), bh = Ui.Px(28);
            int gap = Ui.Px(8);

            int addW = Ui.Px(34);
            int renW = I18n.IsEn ? Ui.Px(84) : Ui.Px(68);
            int remW = I18n.IsEn ? Ui.Px(66) : Ui.Px(56);
            int right = pad + total;
            iccAdd.SetBounds(right - addW, y, addW, bh);
            if (iccChips.Count > 0)
            {
                right -= addW + gap;
                iccRename.SetBounds(right - renW, y, renW, bh);
                right -= renW + gap;
                iccRemove.SetBounds(right - remW, y, remW, bh);
                right -= remW + gap;
            }

            iccCount.Text = I18n.T("flt.icc.count", iccChips.Count, MaxIcc);
            int textW = right - pad - Ui.Px(8);
            if (textW < Ui.Px(40)) textW = Ui.Px(40);
            iccCount.SetBounds(pad + Ui.Px(2), y + (bh - Ui.Px(20)) / 2, textW, Ui.Px(20));

            int top = y + bh + Ui.Px(14);
            FlowIcc(pad, top, total);
            iccEmpty.SetBounds(pad, top, total, Ui.Px(20));
        }

        /// <summary>按文字宽度把条目排成胶囊流,一行放不下就换行;返回行数。</summary>
        private int FlowIcc(int pad, int top, int total)
        {
            int gap = Ui.Px(8), ch = Ui.Px(30), x = 0, row = 0;
            Font f = Theme.Regular(9f);
            for (int i = 0; i < iccChips.Count; i++)
            {
                int cw = TextRenderer.MeasureText(iccChips[i].Text ?? "", f).Width + Ui.Px(28);
                if (cw < Ui.Px(84)) cw = Ui.Px(84);
                if (cw > total) cw = total;
                if (x > 0 && x + cw > total) { x = 0; row++; }
                iccChips[i].SetBounds(pad + x, top + row * (ch + gap), cw, ch);
                x += cw + gap;
            }
            return iccChips.Count == 0 ? 0 : row + 1;
        }

        /// <summary>只算行数,给卡片高度用。</summary>
        private int IccRows(int total)
        {
            int gap = Ui.Px(8), x = 0, row = 0;
            Font f = Theme.Regular(9f);
            for (int i = 0; i < iccChips.Count; i++)
            {
                int cw = TextRenderer.MeasureText(iccChips[i].Text ?? "", f).Width + Ui.Px(28);
                if (cw < Ui.Px(84)) cw = Ui.Px(84);
                if (cw > total) cw = total;
                if (x > 0 && x + cw > total) { x = 0; row++; }
                x += cw + gap;
            }
            return iccChips.Count == 0 ? 0 : row + 1;
        }

        /// <summary>按当前分组实际可见的芯片行数计算预设卡高度,换行后不会压到下方卡片。</summary>
        private int PresetHeight(int width)
        {
            int pad = Ui.Px(24);
            if (group == 2)
            {
                int iccRowCount = IccRows(width - pad * 2);
                // 导入按钮那一行 46~74,条目从 88 开始;一行条目时 142 高,每多一行加 38。
                return Ui.Px(142 + (iccRowCount > 1 ? (iccRowCount - 1) * 38 : 0));
            }
            int perRow = group == 1 ? 4 : 5;
            int shown = 0;
            for (int i = 0; i < chips.Length; i++)
                if (Filter.IsGamePreset(i) == (group == 1)) shown++;
            int rows = Math.Max(1, (shown + perRow - 1) / perRow);
            int top = Ui.Px(36) + (group == 1 ? Ui.Px(10) : 0);
            return top + rows * Ui.Px(24) + (rows - 1) * Ui.Px(3) + Ui.Px(14);
        }

        private void LayoutCards()
        {
            if (Width <= 0 || Height <= 0) return;
            int gap = Ui.Px(16);
            int modeH = Ui.Px(316);
            // 预设卡高度按实际芯片行数计算:固定 108 时三行预设会压到下面的自定义卡上。
            int presetH = PresetHeight(Width);
            // 自定义卡至少容纳四行滑杆(含标题下方按钮让出的首行高度)。
            int customH = Height - modeH - presetH - gap * 3;
            if (customH < Ui.Px(192))
            {
                customH = Ui.Px(192);
                modeH = Math.Max(Ui.Px(220), Height - presetH - customH - gap * 3);
            }

            modeCard.SetBounds(0, 0, Width, modeH);
            presetCard.SetBounds(0, modeH + gap, Width, presetH);
            customCard.SetBounds(0, modeH + presetH + gap * 2, Width, customH);

            int pad = Ui.Px(24);
            // 英文的 Popular games 比中文长,分组条按语言留宽度,否则最后一项会被截断。
            int segW = I18n.IsEn ? Ui.Px(348) : Ui.Px(252), segH = Ui.Px(32);
            modeTitle.SetBounds(pad, Ui.Px(12), Width - pad * 2 - segW - Ui.Px(12), Ui.Px(24));
            mode.SetBounds(Width - pad - segW, Ui.Px(9), segW, segH);

            int prevY = Ui.Px(48);
            int prevH = Math.Max(Ui.Px(140), modeH - prevY - Ui.Px(14));
            int prevW = Math.Min((int)((Width - pad * 2) * 0.64), (int)(prevH * 16.0 / 9.0));
            preview.SetBounds(pad, prevY, prevW, prevH);
            int noteX = pad + prevW + Ui.Px(18);
            int noteW = Math.Max(Ui.Px(120), Width - noteX - pad);
            modeNote.Align = ContentAlignment.TopLeft;
            modeNote.SetBounds(noteX, prevY + Ui.Px(2), noteW, Ui.Px(40));
            compareTitle.SetBounds(noteX, prevY + Ui.Px(50), noteW, Ui.Px(20));
            compareSub.SetBounds(noteX, prevY + Ui.Px(72), noteW, Math.Max(Ui.Px(40), prevH - Ui.Px(76)));

            presetTitle.SetBounds(pad, Ui.Px(12), Width - pad * 2 - segW - Ui.Px(16), Ui.Px(20));
            presetGroup.SetBounds(Width - pad - segW, Ui.Px(8), segW, Ui.Px(28));
            LayoutChips();

            customTitle.SetBounds(pad, Ui.Px(12), Ui.Px(200), Ui.Px(20));
            int bw = Ui.Px(96), bh = Ui.Px(26);
            resetBtn.SetBounds(Width - pad - bw, Ui.Px(9), bw, bh);

            Slider[] all = { sIntensity, sBright, sContrast, sWarm, sTint, sDark, sSat, sVibrance };
            int rows = (all.Length + 1) / 2;
            int colGap = Ui.Px(26);
            int colW = (Width - pad * 2 - colGap) / 2;
            int sh = Ui.Px(32), sy = Ui.Px(40);
            // 间距按卡片剩余高度分摊,避免自定义卡底部留出大片空白。
            int sgap = (customH - sy - sh * rows - Ui.Px(12)) / (rows - 1);
            if (sgap > Ui.Px(16)) sgap = Ui.Px(16);
            if (sgap < Ui.Px(4)) sgap = Ui.Px(4);
            for (int i = 0; i < all.Length; i++)
            {
                int col = i / rows, row = i % rows;
                all[i].SetBounds(pad + col * (colW + colGap), sy + row * (sh + sgap), colW, sh);
            }
        }
    }

    /// <summary>滤镜实时预览:原图与当前效果常驻分屏,拖动分界线比较细节。</summary>
    public class FilterPreview : Ctl
    {
        private float[] matrix = Filter.Identity();
        private float splitRatio = 0.5f;
        private bool draggingSplit;

        // 预览底图只画一次:用真实场景(天空/远山/地面/人物/HUD)代替抽象色带,
        // 亮部、暗部、肤色、绿色植被的变化都能直接看出来,而不是凭渐变条猜。
        private static Bitmap scene;

        // 按控件尺寸预缩放的底图:拖分界线/重绘时不再反复缩放大图。
        private Bitmap cover;
        private Size coverSize;

        public FilterPreview() { Cursor = Cursors.VSplit; }

        protected override void Dispose(bool disposing)
        {
            if (disposing && cover != null) { cover.Dispose(); cover = null; }
            base.Dispose(disposing);
        }

        public void Warm() { Cover(); }

        private Bitmap Cover()
        {
            Bitmap src = Scene();            if (src == null || Width < 8 || Height < 8) return null;
            if (cover != null && coverSize.Width == Width && coverSize.Height == Height) return cover;
            if (cover != null) { cover.Dispose(); cover = null; }
            cover = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(cover))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = Math.Max((float)Width / src.Width, (float)Height / src.Height);
                int sw = Math.Max(1, (int)(Width / scale));
                int sh = Math.Max(1, (int)(Height / scale));
                int sx = Math.Max(0, (src.Width - sw) / 2);
                int sy = Math.Max(0, (src.Height - sh) / 2);
                g.DrawImage(src, new Rectangle(0, 0, Width, Height), sx, sy, sw, sh, GraphicsUnit.Pixel);
            }
            coverSize = new Size(Width, Height);
            return cover;
        }

        public void SetMatrix(float[] m)
        {
            matrix = m == null ? Filter.Identity() : m;
            Invalidate();
        }

        /// <summary>矩阵等于恒等矩阵时预览没有任何变化,这时不显示分屏对比提示。</summary>
        private static bool IsIdentity(float[] m)
        {
            if (m == null || m.Length < 25) return true;
            float[] id = Filter.Identity();
            for (int i = 0; i < 25; i++)
                if (Math.Abs(m[i] - id[i]) > 0.001f) return false;
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !IsIdentity(matrix))
            {
                draggingSplit = true;
                Capture = true;
                UpdateSplit(e.X);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (draggingSplit) UpdateSplit(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            draggingSplit = false;
            Capture = false;
        }

        private void UpdateSplit(int x)
        {
            splitRatio = x / Math.Max(1f, Width);
            if (splitRatio < 0.08f) splitRatio = 0.08f;
            if (splitRatio > 0.92f) splitRatio = 0.92f;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Prep(g);
            if (Width < 8 || Height < 8) return;

            bool split = !IsIdentity(matrix);
            float splitX = Width * splitRatio;
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Ui.Round(r, Ui.Fp(8)))
            {
                if (split)
                {
                    // 原图与滤镜常驻相邻,拖动分界线即可比较,不再需要按住等待。
                    g.SetClip(new RectangleF(0, 0, splitX, Height));
                    DrawScene(g, p, Filter.Identity());
                    g.SetClip(new RectangleF(splitX, 0, Width - splitX, Height));
                    DrawScene(g, p, matrix);
                    g.ResetClip();

                    using (var pen = new Pen(Color.FromArgb(225, 255, 255, 255), Math.Max(1f, Ui.Fp(1.5f))))
                        g.DrawLine(pen, splitX, 0, splitX, Height);
                    float hr = Ui.Fp(18);
                    using (var b = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
                        g.FillEllipse(b, splitX - hr / 2f, Height / 2f - hr / 2f, hr, hr);
                    using (var pen = new Pen(Color.FromArgb(110, 35, 45, 60), Ui.Fp(1.2f)))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                        g.DrawLine(pen, splitX - Ui.Fp(4), Height / 2f - Ui.Fp(3), splitX - Ui.Fp(4), Height / 2f + Ui.Fp(3));
                        g.DrawLine(pen, splitX + Ui.Fp(4), Height / 2f - Ui.Fp(3), splitX + Ui.Fp(4), Height / 2f + Ui.Fp(3));
                    }
                }
                else
                {
                    DrawScene(g, p, matrix);
                }
                using (var pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, p);
            }

            Font f = Theme.Bold(8f);
            if (split)
            {
                DrawTag(g, f, I18n.T("flt.ab.left"), Ui.Px(8), Ui.Px(5));
                string right = I18n.T("flt.ab.right");
                DrawTag(g, f, right, Width - g.MeasureString(right, f).Width - Ui.Px(18), Ui.Px(5));
            }

            // 右下角操作提示:没有滤镜效果时直说,避免"按住没反应"的错觉
            string tip = I18n.T("flt.ab.none");
            if (!IsIdentity(matrix)) tip = I18n.T("flt.ab");
            SizeF sz = g.MeasureString(tip, f);
            DrawTag(g, f, tip, Width - sz.Width - Ui.Px(18), Height - sz.Height - Ui.Px(7));
        }

        /// <summary>
        /// 把缓存的游戏画面按 5×5 颜色矩阵画进预览框。
        /// GDI+ 的 ColorMatrix 与 Win32 放大镜一样按行向量右乘,而 Filter 内部是列向量布局,
        /// 这里必须先用 Filter.Transpose 转置,否则预览方向会和实屏相反(旧版灰度预览正常、
        /// 实屏变绿就是这个原因)。
        /// </summary>
        private void DrawScene(Graphics g, GraphicsPath path, float[] m)
        {
            Bitmap src = Cover();
            if (src == null) return;
            if (m == null || m.Length < 25) m = Filter.Identity();

            float[] t = Filter.Transpose(m);
            var cm = new ColorMatrix();
            cm.Matrix00 = t[0]; cm.Matrix01 = t[1]; cm.Matrix02 = t[2]; cm.Matrix03 = t[3]; cm.Matrix04 = t[4];
            cm.Matrix10 = t[5]; cm.Matrix11 = t[6]; cm.Matrix12 = t[7]; cm.Matrix13 = t[8]; cm.Matrix14 = t[9];
            cm.Matrix20 = t[10]; cm.Matrix21 = t[11]; cm.Matrix22 = t[12]; cm.Matrix23 = t[13]; cm.Matrix24 = t[14];
            cm.Matrix30 = t[15]; cm.Matrix31 = t[16]; cm.Matrix32 = t[17]; cm.Matrix33 = t[18]; cm.Matrix34 = t[19];
            cm.Matrix40 = t[20]; cm.Matrix41 = t[21]; cm.Matrix42 = t[22]; cm.Matrix43 = t[23]; cm.Matrix44 = t[24];

            GraphicsState state = g.Save();
            try
            {
                // 对比模式下外面已经按左右半屏裁过,这里只做交集,不能把那个裁剪覆盖掉。
                g.SetClip(path, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    // 底图已经按控件尺寸缩放好,这里只做 1:1 贴图 + 颜色矩阵。
                    g.DrawImage(src, new Rectangle(0, 0, Width, Height),
                        0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
                }
            }
            finally { g.Restore(state); }
        }

        /// <summary>
        /// 生成一张 480×270 的"一帧游戏画面":黄昏天空、夕阳、远山、湖面倒影、
        /// 草坡、树影、人物剪影与 HUD。按 2 倍分辨率合成,缩小后边缘更干净。
        /// </summary>
        private static Bitmap Scene()
        {
            // 优先用内置的水墨游戏画面;资源缺失时才退回程序生成的场景。
            if (Theme.PlayArt != null) return Theme.PlayArt;
            if (scene != null) return scene;
            const int W = 480, H = 270;
            var bmp = new Bitmap(W * 2, H * 2, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.ScaleTransform(2f, 2f);

                    // 天空:顶端冷蓝,靠近地平线转暖,色温与饱和度调整在这里最直观。
                    using (var sky = new LinearGradientBrush(
                        new Rectangle(0, 0, W, H * 2 / 3 + 1),
                        Color.FromArgb(22, 36, 70), Color.FromArgb(238, 152, 88), LinearGradientMode.Vertical))
                        g.FillRectangle(sky, 0, 0, W, H * 2 / 3);

                    // 夕阳:多层同心圆叠出柔和光晕,不用 PathGradientBrush(会在边缘留一圈灰边)。
                    float sx = W * 0.70f, sy = H * 0.27f;
                    for (int i = 24; i >= 1; i--)
                    {
                        float rr = 9f + i * 3.3f;
                        using (var glow = new SolidBrush(Color.FromArgb(5, 255, 214, 160)))
                            g.FillEllipse(glow, sx - rr, sy - rr, rr * 2, rr * 2);
                    }
                    using (var sun = new SolidBrush(Color.FromArgb(255, 250, 232)))
                        g.FillEllipse(sun, sx - 13, sy - 13, 26, 26);

                    // 远山两层:远层偏冷偏淡,近层更深,用来看暗部层次会不会被压平。
                    var far = new PointF[]
                    {
                        new PointF(0, H * 0.55f), new PointF(W * 0.14f, H * 0.37f),
                        new PointF(W * 0.29f, H * 0.47f), new PointF(W * 0.44f, H * 0.32f),
                        new PointF(W * 0.60f, H * 0.46f), new PointF(W * 0.78f, H * 0.35f),
                        new PointF(W, H * 0.50f), new PointF(W, H), new PointF(0, H)
                    };
                    using (var br = new SolidBrush(Color.FromArgb(104, 120, 146))) g.FillPolygon(br, far);

                    var mid = new PointF[]
                    {
                        new PointF(0, H * 0.62f), new PointF(W * 0.18f, H * 0.50f),
                        new PointF(W * 0.34f, H * 0.58f), new PointF(W * 0.52f, H * 0.47f),
                        new PointF(W * 0.70f, H * 0.58f), new PointF(W, H * 0.52f),
                        new PointF(W, H), new PointF(0, H)
                    };
                    using (var br = new SolidBrush(Color.FromArgb(56, 72, 92))) g.FillPolygon(br, mid);

                    // 湖面加夕阳倒影:一块高饱和暖色,饱和度和色温的变化一眼可见。
                    using (var haze = new LinearGradientBrush(
                        new Rectangle(0, (int)(H * 0.52f), W, (int)(H * 0.14f) + 1),
                        Color.FromArgb(0, 236, 196, 168), Color.FromArgb(70, 236, 196, 168), LinearGradientMode.Vertical))
                        g.FillRectangle(haze, 0, H * 0.52f, W, H * 0.14f);
                    // 湖面:横向从冷灰过渡到夕阳暖色,再叠一层向下变暗的水深,不产生方形色块。
                    using (var lake = new LinearGradientBrush(
                        new Rectangle(0, (int)(H * 0.62f), W, (int)(H * 0.12f) + 1),
                        Color.FromArgb(116, 104, 114, 136), Color.FromArgb(120, 208, 156, 122), LinearGradientMode.Horizontal))
                        g.FillRectangle(lake, 0, H * 0.62f, W, H * 0.12f);
                    using (var deep = new LinearGradientBrush(
                        new Rectangle(0, (int)(H * 0.62f), W, (int)(H * 0.12f) + 1),
                        Color.FromArgb(0, 20, 30, 40), Color.FromArgb(74, 20, 30, 40), LinearGradientMode.Vertical))
                        g.FillRectangle(deep, 0, H * 0.62f, W, H * 0.12f);
                    using (var refl = new SolidBrush(Color.FromArgb(110, 255, 208, 150)))
                    {
                        g.FillRectangle(refl, sx - 13f, H * 0.626f, 26f, 2f);
                        g.FillRectangle(refl, sx - 9f, H * 0.651f, 18f, 2f);
                    }
                    using (var rip = new Pen(Color.FromArgb(66, 255, 220, 180), 1f))
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            float yy = H * 0.638f + i * H * 0.012f;
                            float ww = 30f - i * 4f;
                            g.DrawLine(rip, sx - ww / 2f, yy, sx + ww / 2f, yy);
                        }
                    }

                    // 前景草地:人物脚下留一点亮面,避免整块死黑。
                    using (var ground = new LinearGradientBrush(
                        new Rectangle(0, (int)(H * 0.70f), W, (int)(H * 0.30f) + 1),
                        Color.FromArgb(92, 112, 66), Color.FromArgb(18, 25, 20), LinearGradientMode.Vertical))
                        g.FillRectangle(ground, 0, H * 0.70f, W, H * 0.30f);
                    // 岸线:把湖面和草地轻轻分开,避免两条色带直接相接。
                    using (var shore = new Pen(Color.FromArgb(80, 24, 32, 30), 1f))
                        g.DrawLine(shore, 0, H * 0.70f, W, H * 0.70f);

                    // 草叶与树影都是暗部细节,滤镜压暗部时最容易糊掉。
                    var rnd = new Random(20241122);
                    using (var grass = new Pen(Color.FromArgb(110, 30, 42, 26), 1f))
                    {
                        for (int i = 0; i < 130; i++)
                        {
                            float gx = (float)rnd.NextDouble() * W;
                            float gy = H * 0.70f + (float)rnd.NextDouble() * H * 0.10f;
                            float gh = 2f + (float)rnd.NextDouble() * 5f;
                            g.DrawLine(grass, gx, gy, gx + (float)rnd.NextDouble() * 2f - 1f, gy - gh);
                        }
                    }
                    Tree(g, 4, H * 0.735f, 34, 62, Color.FromArgb(16, 23, 20));
                    Tree(g, 42, H * 0.725f, 24, 44, Color.FromArgb(22, 30, 24));
                    Tree(g, W - 38, H * 0.745f, 30, 56, Color.FromArgb(16, 23, 20));
                    Tree(g, W - 70, H * 0.730f, 20, 38, Color.FromArgb(22, 30, 24));

                    // 人物:背对夕阳的剪影,头、肩、躯干和双腿分开画,轮廓更像真人。
                    float px = W * 0.30f, py = H * 0.745f;
                    using (var body = new SolidBrush(Color.FromArgb(22, 24, 30)))
                    {
                        // 双腿
                        g.FillPolygon(body, new PointF[]
                        {
                            new PointF(px + 2, py - 17), new PointF(px + 9, py - 17),
                            new PointF(px + 8, py), new PointF(px + 3, py)
                        });
                        g.FillPolygon(body, new PointF[]
                        {
                            new PointF(px + 11, py - 17), new PointF(px + 18, py - 17),
                            new PointF(px + 19, py), new PointF(px + 14, py)
                        });
                        // 躯干
                        g.FillPolygon(body, new PointF[]
                        {
                            new PointF(px + 1, py - 35), new PointF(px + 19, py - 35),
                            new PointF(px + 17, py - 15), new PointF(px + 3, py - 15)
                        });
                        // 手臂与枪
                        g.FillPolygon(body, new PointF[]
                        {
                            new PointF(px + 15, py - 34), new PointF(px + 20, py - 32),
                            new PointF(px + 18, py - 23), new PointF(px + 14, py - 25)
                        });
                        g.FillRectangle(body, px + 17, py - 28, 19f, 2.5f);
                        g.FillRectangle(body, px + 13, py - 29, 2.5f, 7f);
                        // 头
                        g.FillEllipse(body, px + 4, py - 47, 12, 12);
                    }
                    using (var rim = new Pen(Color.FromArgb(170, 255, 202, 156), 1.2f))
                    {
                        rim.StartCap = LineCap.Round; rim.EndCap = LineCap.Round;
                        g.DrawArc(rim, px + 4, py - 47, 12, 12, -70, 130);
                        g.DrawLine(rim, px + 19, py - 35, px + 17, py - 15);
                        g.DrawLine(rim, px + 35, py - 29, px + 36, py - 26);
                    }

                    // HUD:血条、护甲、弹药、小地图与准星,顺便检验 UI 不会被滤镜染得认不出来。
                    using (var hud = new SolidBrush(Color.FromArgb(212, 232, 238, 242)))
                    {
                        g.FillRectangle(hud, 18, H - 36, 104, 9);
                        g.FillRectangle(hud, 18, H - 22, 70, 4);
                        g.FillRectangle(hud, W - 76, H - 38, 58, 6);
                        g.FillRectangle(hud, W - 76, H - 26, 34, 4);
                    }
                    using (var hp = new SolidBrush(Color.FromArgb(232, 214, 68, 58)))
                        g.FillRectangle(hp, 18, H - 36, 74, 9);
                    using (var shield = new SolidBrush(Color.FromArgb(200, 96, 186, 226)))
                        g.FillRectangle(shield, 18, H - 22, 70, 4);

                    using (var mini = new SolidBrush(Color.FromArgb(128, 10, 14, 18)))
                        g.FillEllipse(mini, W - 72, 14, 56, 56);
                    using (var mp = new Pen(Color.FromArgb(160, 222, 228, 234), 1.2f))
                    {
                        g.DrawEllipse(mp, W - 72, 14, 56, 56);
                        g.DrawLine(mp, W - 44, 20, W - 44, 27);
                        g.DrawLine(mp, W - 44, 57, W - 44, 64);
                        g.DrawLine(mp, W - 66, 42, W - 59, 42);
                        g.DrawLine(mp, W - 29, 42, W - 22, 42);
                    }
                    using (var you = new SolidBrush(Color.FromArgb(210, 255, 214, 96)))
                        g.FillPolygon(you, new PointF[]
                        {
                            new PointF(W - 44, 34), new PointF(W - 40, 42),
                            new PointF(W - 48, 42)
                        });

                    using (var cross = new Pen(Color.FromArgb(205, 244, 248, 252), 1.4f))
                    {
                        g.DrawLine(cross, W / 2f - 12, H / 2f, W / 2f - 5, H / 2f);
                        g.DrawLine(cross, W / 2f + 5, H / 2f, W / 2f + 12, H / 2f);
                        g.DrawLine(cross, W / 2f, H / 2f - 12, W / 2f, H / 2f - 5);
                        g.DrawLine(cross, W / 2f, H / 2f + 5, W / 2f, H / 2f + 12);
                        g.DrawEllipse(cross, W / 2f - 1.4f, H / 2f - 1.4f, 2.8f, 2.8f);
                    }

                    // 暗角:压一压四角,让画面更像游戏实拍。
                    using (var p = new GraphicsPath())
                    {
                        p.AddRectangle(new Rectangle(0, 0, W, H));
                        using (var v = new PathGradientBrush(p))
                        {
                            v.CenterPoint = new PointF(W / 2f, H * 0.45f);
                            v.CenterColor = Color.Transparent;
                            v.SurroundColors = new Color[] { Color.FromArgb(140, 0, 0, 0) };
                            g.FillRectangle(v, 0, 0, W, H);
                        }
                    }
                }
                scene = bmp;
            }
            catch { scene = bmp; }
            return scene;
        }

        /// <summary>树影:一根树干加三层树冠,放在岸边当远景参照。</summary>
        private static void Tree(Graphics g, float x, float baseY, float w, float h, Color c)
        {
            using (var b = new SolidBrush(c))
            {
                g.FillRectangle(b, x + w * 0.45f, baseY - h * 0.32f, Math.Max(1.5f, w * 0.1f), h * 0.32f);
                for (int i = 0; i < 3; i++)
                {
                    float yy = baseY - h * (0.30f + i * 0.20f);
                    float ww = w * (1f - i * 0.22f);
                    g.FillPolygon(b, new PointF[]
                    {
                        new PointF(x + w / 2f, yy - h * 0.24f),
                        new PointF(x + w / 2f - ww / 2f, yy),
                        new PointF(x + w / 2f + ww / 2f, yy)
                    });
                }
            }
        }

        /// <summary>黑底白字的小标签。</summary>
        private void DrawTag(Graphics g, Font f, string text, float x, float y)
        {
            SizeF sz = g.MeasureString(text, f);
            var tr = new RectangleF(x, y, sz.Width + Ui.Px(10), sz.Height + Ui.Px(2));
            using (var bg = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                g.FillRectangle(bg, tr);
            using (var fg = new SolidBrush(Color.White))
                g.DrawString(text, f, fg, tr.X + Ui.Px(5), tr.Y);
        }
    }

    // =====================================================================
    //  战绩页
    // =====================================================================
    public class ReportPage : Page
    {
        private readonly Card detailCard, listCard, optCard;
        private readonly TextLabel detailTitle, listTitle, listSub, autoLbl;
        private readonly FlatButton btnExport, btnDelete, btnClear;
        private readonly Toggle tgAuto;
        private readonly Slider sMin;
        private readonly SessionDetail view;
        private readonly SessionList list;
        private SessionRecord sel;

        public ReportPage(MainForm host) : base(host)
        {
            optCard = NewCard();
            tgAuto = new Toggle();
            tgAuto.SetSilent(Host.St.ReportAuto);
            tgAuto.CheckedChanged += delegate
            {
                Host.St.ReportAuto = tgAuto.Checked;
                Host.SaveSettingsSoon();
            };
            autoLbl = new TextLabel();
            autoLbl.Size = 9.2f;
            autoLbl.ForeColor = Theme.Sub;
            autoLbl.Ellipsis = true;
            autoLbl.Text = I18n.T("set.report.auto");

            sMin = new Slider();
            sMin.Min = 5;
            sMin.Max = 300;
            sMin.Unit = " s";
            sMin.Label = I18n.T("set.report.min");
            sMin.SetSilent(Host.St.ReportMinSec);
            sMin.Changed += delegate
            {
                Host.St.ReportMinSec = sMin.Value;
                if (Host.Tracker != null) Host.Tracker.MinSeconds = sMin.Value;
                Host.SaveSettingsSoon();
            };

            optCard.Controls.Add(tgAuto);
            optCard.Controls.Add(autoLbl);
            optCard.Controls.Add(sMin);

            detailCard = NewCard();
            listCard = NewCard();

            detailTitle = Head(I18n.T("report.detail"));
            view = new SessionDetail();
            btnDelete = new FlatButton();
            btnDelete.Text = I18n.T("report.delete");
            btnDelete.Click += delegate
            {
                if (sel == null) return;
                Host.Sessions.Remove(sel.Id);
                sel = null;
                Reload();
            };

            detailCard.Controls.Add(detailTitle);
            detailCard.Controls.Add(view);
            detailCard.Controls.Add(btnDelete);

            listTitle = Head(I18n.T("report.history"));
            listSub = new TextLabel();
            listSub.Size = 8.6f;
            listSub.ForeColor = Theme.Faint;
            listSub.Ellipsis = true;

            btnExport = new FlatButton();
            btnExport.Text = I18n.T("report.export");
            btnExport.Click += delegate { ExportCsv(); };

            btnClear = new FlatButton();
            btnClear.Text = I18n.T("report.clear");
            btnClear.Click += delegate
            {
                int n = Host.Sessions != null ? Host.Sessions.All.Count : 0;
                if (n == 0) return;
                bool go = DialogBox.Ask(this, I18n.T("report.confirm.clear.title"),
                    I18n.T("report.confirm.clear.body", n.ToString()),
                    I18n.T("report.clear"), I18n.T("dialog.cancel"));
                if (!go) return;
                Host.Sessions.Clear();
                sel = null;
                Reload();
                Host.Toast(I18n.T("report.cleared"));
            };

            list = new SessionList();
            list.SelectionChanged += delegate(SessionRecord r) { sel = r; view.Record = r; btnDelete.Enabled = r != null; };

            listCard.Controls.Add(listTitle);
            listCard.Controls.Add(listSub);
            listCard.Controls.Add(btnExport);
            listCard.Controls.Add(btnClear);
            listCard.Controls.Add(list);

            Controls.Add(optCard);
            Controls.Add(detailCard);
            Controls.Add(listCard);

            Reload();
        }

        private Card NewCard()
        {
            var c = new Card();
            c.BackColor = Theme.Card;
            return c;
        }

        private static TextLabel Head(string text)
        {
            var l = new TextLabel();
            // 三处 Header 统一到 10.2:区块标题比行标题大,视觉层级才立得住。
            l.Size = 10.2f;
            l.Style = FontStyle.Bold;
            l.ForeColor = Theme.Text;
            l.Text = text;
            return l;
        }

        /// <summary>战绩变化(新对局结束、删除、清空)后重新读取存储。</summary>
        public void Reload()
        {
            SessionRecord[] all = Host.Sessions != null
                ? Host.Sessions.All.ToArray() : new SessionRecord[0];

            if (sel != null) sel = Host.Sessions != null ? Host.Sessions.Find(sel.Id) : null;
            if (sel == null && all.Length > 0) sel = all[0];

            list.Items = all;
            list.SelectedId = sel != null ? sel.Id : "";
            view.Record = sel;
            btnDelete.Enabled = sel != null;
            btnExport.Enabled = all.Length > 0;
            btnClear.Enabled = all.Length > 0;
            listSub.Text = I18n.T("report.entries", all.Length);
        }

        private void ExportCsv()
        {
            if (Host.Sessions == null || Host.Sessions.All.Count == 0) return;
            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "CSV (*.csv)|*.csv";
                dlg.FileName = "FrameForge-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv";
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Host.Sessions.Export(dlg.FileName);
                    Host.Toast(I18n.T("report.exported", System.IO.Path.GetFileName(dlg.FileName)));
                }
                catch (Exception ex) { Log.Write("export: " + ex.Message); }
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        private void LayoutCards()
        {
            if (Width <= 0 || Height <= 0) return;
            int gap = Ui.Px(16), optH = Ui.Px(60);
            optCard.SetBounds(0, 0, Width, optH);

            bool columns = Width >= Ui.Px(760);
            int detailW = Width, listW = Width;
            int detailH, listH;
            if (columns)
            {
                listW = Math.Max(Ui.Px(300), Math.Min(Ui.Px(360), Width * 34 / 100));
                detailW = Width - listW - gap;
                detailH = listH = Height - optH - gap;
                detailCard.SetBounds(0, optH + gap, detailW, detailH);
                listCard.SetBounds(detailW + gap, optH + gap, listW, listH);
            }
            else
            {
                int avail = Height - optH - gap * 2;
                detailH = Math.Min(Ui.Px(400), avail * 72 / 100);
                listH = avail - detailH;
                if (listH < Ui.Px(120)) { listH = Ui.Px(120); detailH = Math.Max(Ui.Px(120), avail - listH); }
                detailCard.SetBounds(0, optH + gap, Width, detailH);
                listCard.SetBounds(0, optH + gap + detailH + gap, Width, listH);
            }

            int pad = Ui.Px(24);
            tgAuto.SetBounds(pad, Ui.Px(16), Ui.Px(48), Ui.Px(26));
            autoLbl.SetBounds(pad + Ui.Px(58), Ui.Px(17), Math.Max(Ui.Px(80), Width / 2 - pad * 2 - Ui.Px(58)), Ui.Px(24));
            int sw = Math.Max(Ui.Px(160), Math.Min(Ui.Px(300), Width / 2 - pad));
            sMin.SetBounds(Width - pad - sw, Ui.Px(3), sw, Ui.Px(50));

            detailTitle.SetBounds(pad, Ui.Px(12), Ui.Px(200), Ui.Px(20));
            int bw = Ui.Px(96), bh = Ui.Px(28);
            btnDelete.SetBounds(detailW - pad - bw, Ui.Px(9), bw, bh);
            view.SetBounds(pad, Ui.Px(42), detailW - pad * 2, detailH - Ui.Px(54));

            int cw = columns ? Ui.Px(80) : Ui.Px(88);
            int listTitleW = columns ? Math.Max(Ui.Px(56), listW - pad * 2 - cw * 2 - Ui.Px(24)) : Ui.Px(110);
            listTitle.SetBounds(pad, Ui.Px(12), listTitleW, Ui.Px(20));
            listSub.Visible = !columns;
            listSub.SetBounds(pad + Ui.Px(110), Ui.Px(14), Math.Max(Ui.Px(60), listW - pad * 2 - Ui.Px(310)), Ui.Px(16));
            btnClear.SetBounds(listW - pad - cw, Ui.Px(9), cw, bh);
            btnExport.SetBounds(listW - pad - cw * 2 - Ui.Px(8), Ui.Px(9), cw, bh);
            list.SetBounds(pad, Ui.Px(42), listW - pad * 2, listH - Ui.Px(54));
        }
    }

    /// <summary>本局详情:三个大数字 + 六个指标,与退游弹窗同一套视觉。</summary>
    public class SessionDetail : Ctl
    {
        private SessionRecord rec;

        public SessionRecord Record
        {
            get { return rec; }
            set { rec = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Prep(g);
            if (Width < 40 || Height < 40) return;

            if (rec == null)
            {
                TextRenderer.DrawText(g, I18n.T("report.empty.title"), Theme.Bold(13f),
                    ClientRectangle, Theme.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }

            int gap = Ui.Px(8);
            // 卡片留出更宽松的上下边距,标题和小字之间才有呼吸空间。
            int heroH = Ui.Px(76);
            int heroW = (Width - gap * 2) / 3;
            Hero(g, 0, 0, heroW, heroH, I18n.T("report.stat.fps"), Num(rec.FpsAvg, "0"), I18n.T("report.fps.unit"));
            Hero(g, heroW + gap, 0, heroW, heroH, I18n.T("report.stat.low"), Num(rec.Low1, "0"), I18n.T("report.fps.unit"));
            Hero(g, (heroW + gap) * 2, 0, Width - (heroW + gap) * 2, heroH,
                I18n.T("report.duration"), rec.Duration, "");

            int y = heroH + gap;
            int th = Ui.Px(58);
            int tw = (Width - gap * 2) / 3;

            // 曲线吃掉剩余高度;窗口压得很矮时整块让给数字,保证指标先看得清。
            int reserved = heroH + gap + th + gap + th + Ui.Px(6) + Ui.Px(18);
            int chartH = Height - reserved - gap;
            if (chartH >= Ui.Px(48))
            {
                Chart(g, new Rectangle(0, y, Width, chartH));
                y += chartH + gap;
            }

            Tile(g, 0, y, tw, th, I18n.T("report.stat.cpu"), Pct(rec.CpuAvg), Pct(rec.CpuMax));
            Tile(g, tw + gap, y, tw, th, I18n.T(rec.GpuSystemScope ? "mon.gpu.windows" : "report.stat.gpu"), Pct(rec.GpuAvg), Pct(rec.GpuMax));
            Tile(g, (tw + gap) * 2, y, Width - (tw + gap) * 2, th, I18n.T("report.stat.temp"),
                Temp(rec.GpuTempAvg), Temp(rec.GpuTempMax));
            y += th + gap;
            Tile(g, 0, y, tw, th, I18n.T("report.stat.ram"), Mb(rec.RamAvg), Mb(rec.RamMax));
            Tile(g, tw + gap, y, tw, th, I18n.T(rec.VramSystemScope ? "mon.vram.all" : "report.stat.vram"), rec.VramMax == 0 ? "0 MB" : Mb(rec.VramMax), "");
            Tile(g, (tw + gap) * 2, y, Width - (tw + gap) * 2, th, I18n.T("report.stat.power"), I18n.T("report.w", rec.Power.ToString("0")), "");
            y += th + Ui.Px(6);

            string energy = I18n.T("report.energy", rec.Wh.ToString("0.0"))
                + "   ·   " + I18n.T("report.co2", rec.Co2.ToString("0"))
                + "   ·   " + I18n.T("report.at", rec.Start.ToString("MM-dd HH:mm"));
            if (y + Ui.Px(18) <= Height)
                TextRenderer.DrawText(g, energy, Theme.Regular(8.6f),
                    new Rectangle(0, y, Width, Height - y), Theme.Faint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        /// <summary>本局帧率曲线:和退游报告卡用同一套画法。</summary>
        private void Chart(Graphics g, Rectangle r)
        {
            var box = new RectangleF(r.X, r.Y, r.Width, r.Height);
            Ui.Fill(g, box, Ui.Fp(6), Theme.Bg);
            Ui.Stroke(g, new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1f, box.Height - 1f),
                Ui.Fp(6), Theme.Border, 1f);

            int pad = Ui.Px(14);
            TextRenderer.DrawText(g, FpsChart.Caption(rec), Theme.Bold(8.6f),
                new Rectangle(r.Left + pad, r.Top + Ui.Px(5), r.Width - pad * 2, Ui.Px(16)), Theme.Sub,
                TextFormatFlags.Left | TextFormatFlags.NoPrefix);

            double[] series = FpsChart.Series(rec);
            Rectangle plot = new Rectangle(r.Left + pad, r.Top + Ui.Px(23),
                r.Width - pad * 2, r.Height - Ui.Px(31));
            if (series == null || plot.Height < Ui.Px(12))
            {
                TextRenderer.DrawText(g, I18n.T("report.chart.none"), Theme.Regular(8.2f),
                    new Rectangle(r.Left + pad, r.Top + Ui.Px(18), r.Width - pad * 2, r.Height - Ui.Px(22)),
                    Theme.Faint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }

            double max = FpsChart.Peak(rec, series);
            TextRenderer.DrawText(g, I18n.T("report.chart.avg") + " " + Num(rec.FpsAvg, "0")
                    + "      " + I18n.T("report.chart.peak") + " " + max.ToString("0"),
                Theme.Regular(8.2f),
                new Rectangle(r.Left + pad, r.Top + Ui.Px(5), r.Width - pad * 2, Ui.Px(16)), Theme.Faint,
                TextFormatFlags.Right | TextFormatFlags.NoPrefix);
            FpsChart.Plot(g, plot, series, rec);
        }

        private void Hero(Graphics g, int x, int y, int w, int h, string caption, string value, string unit)
        {
            var r = new RectangleF(x, y, w, h);
            Ui.Fill(g, r, Ui.Fp(6), Theme.Bg);
            Ui.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), Ui.Fp(6), Theme.Border, 1f);

            int pad = Ui.Px(14);
            TextRenderer.DrawText(g, caption, Theme.Regular(8.4f),
                new Rectangle(x + pad, y + Ui.Px(8), w - pad * 2, Ui.Px(16)), Theme.Sub,
                TextFormatFlags.Left | TextFormatFlags.NoPrefix);

            // 大数字统一贴底,单位紧跟在数字后面、与数字同一条基线,不再孤零零落在卡片右下角。
            // 数值框高度按字体实际行高留足,避免高 DPI 下把字形下半截裁掉。
            int bottom = y + h - Ui.Px(9);
            int top = y + Ui.Px(24);
            int unitW = unit.Length > 0 ? Ui.Px(36) : 0;
            int avail = Math.Max(Ui.Px(40), w - pad * 2 - unitW);
            Font big = Theme.Num(22f);
            Size vs = TextRenderer.MeasureText(value, big);
            if (vs.Width > avail)
            {
                float size = 22f * avail / vs.Width;
                if (size < 13f) size = 13f;
                big = Theme.Num(size);
                vs = TextRenderer.MeasureText(value, big);
            }
            TextRenderer.DrawText(g, value, big,
                new Rectangle(x + pad, top, avail, Math.Max(Ui.Px(12), bottom - top)), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
            if (unit.Length > 0)
                TextRenderer.DrawText(g, unit, Theme.Regular(9f),
                    new Rectangle(x + pad + vs.Width + Ui.Px(5), bottom - Ui.Px(20), unitW, Ui.Px(17)), Theme.Faint,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
        }

        /// <summary>指标格:标题在上,主数值贴底靠左,「最高」弱化成小字靠右,两者共用一条基线。</summary>
        private void Tile(Graphics g, int x, int y, int w, int h, string caption, string value, string peak)
        {
            var r = new RectangleF(x, y, w, h);
            Ui.Fill(g, r, Ui.Fp(6), Theme.Bg);
            Ui.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1f, r.Height - 1f), Ui.Fp(6), Theme.Border, 1f);

            int pad = Ui.Px(14);
            int bottom = y + h - Ui.Px(7);
            // 数值框按字体实际行高留足高度,否则高 DPI 下字形下半截会被裁掉。
            int top = y + Ui.Px(24);
            TextRenderer.DrawText(g, caption, Theme.Regular(8.4f),
                new Rectangle(x + pad, y + Ui.Px(6), w - pad * 2, Ui.Px(16)), Theme.Sub,
                TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            if (peak.Length > 0)
                TextRenderer.DrawText(g, I18n.T("report.max") + " " + peak, Theme.Regular(8.2f),
                    new Rectangle(x + pad, bottom - Ui.Px(19), w - pad * 2, Ui.Px(17)), Theme.Faint,
                    TextFormatFlags.Right | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, value, Theme.Num(14f),
                new Rectangle(x + pad, top, w - pad * 2, Math.Max(Ui.Px(12), bottom - top)), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
        }

        private static string Num(double v, string f) { return v > 0 ? v.ToString(f) : I18n.T("report.none"); }
        private static string Pct(double v) { return v >= 0 ? v.ToString("0") + "%" : I18n.T("report.none"); }
        private static string Temp(double v) { return v > 0 ? v.ToString("0") + "°C" : I18n.T("report.none"); }
        private static string Mb(double v)
        {
            if (v <= 0) return I18n.T("report.none");
            return v >= 1024 ? (v / 1024.0).ToString("0.0") + " GB" : v.ToString("0") + " MB";
        }
    }

    /// <summary>战绩列表:自绘行,滚轮滚动,点击选中。</summary>
    public class SessionList : Ctl
    {
        private SessionRecord[] items = new SessionRecord[0];
        private string selectedId = "";
        private int scroll;

        public event Action<SessionRecord> SelectionChanged;

        public SessionRecord[] Items
        {
            set
            {
                items = value ?? new SessionRecord[0];
                scroll = 0;
                Invalidate();
            }
        }

        public string SelectedId
        {
            get { return selectedId; }
            set { selectedId = value ?? ""; Invalidate(); }
        }

        private int RowH() { return Ui.Px(58); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Prep(g);
            if (Width < 20 || Height < 20) return;

            if (items.Length == 0)
            {
                TextRenderer.DrawText(g, I18n.T("report.empty.title"), Theme.Bold(11f),
                    new Rectangle(0, 0, Width, Height / 2), Theme.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, I18n.T("report.empty.sub", HostMin().ToString()), Theme.Regular(8.6f),
                    new Rectangle(Ui.Px(24), Height / 2, Width - Ui.Px(48), Ui.Px(40)), Theme.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }

            int rowH = RowH();
            for (int i = 0; i < items.Length; i++)
            {
                int y = i * rowH - scroll;
                if (y > Height) break;
                if (y + rowH < 0) continue;
                SessionRecord r = items[i];
                bool on = r.Id == selectedId;
                var rr = new RectangleF(0, y + Ui.Px(3), Width, rowH - Ui.Px(6));
                if (on) Ui.Fill(g, rr, Ui.Fp(8), Theme.Alpha(Theme.Accent, 34));
                else Ui.Fill(g, rr, Ui.Fp(8), Theme.Bg);

                int pad = Ui.Px(12);
                int ico = Ui.Px(22);
                AppIcons.DrawApp(g, r.IconPath,
                    new Rectangle(pad, y + Ui.Px(9), ico, ico),
                    on ? Theme.Accent : Theme.Sub, AppGlyph.Gamepad);

                int textX = pad + ico + Ui.Px(10);
                int textW = Width - textX - Ui.Px(90);
                TextRenderer.DrawText(g, Safe(r.DisplayName), Theme.Bold(10.2f),
                    new Rectangle(textX, y + Ui.Px(6), textW, Ui.Px(20)),
                    on ? Theme.Accent : Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                string sub = r.Start.ToString("MM-dd HH:mm") + "   ·   " + r.Duration
                    + "   ·   " + I18n.T("report.avg") + " " + (r.FpsAvg > 0 ? r.FpsAvg.ToString("0") : "—")
                    + "   ·   1% Low " + (r.Low1 > 0 ? r.Low1.ToString("0") : "—");
                TextRenderer.DrawText(g, sub, Theme.Regular(8.3f),
                    new Rectangle(textX, y + Ui.Px(28), textW, Ui.Px(18)), Theme.Faint,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, r.FpsAvg > 0 ? r.FpsAvg.ToString("0") : "—", Theme.Num(13f),
                    new Rectangle(Width - Ui.Px(88), y + Ui.Px(10), Ui.Px(74), Ui.Px(24)), Theme.Sub,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private int HostMin()
        {
            // 空状态提示里的最短时长写成 30 秒即可,真实阈值来自设置页。
            return 30;
        }

        private static string Safe(string s) { return string.IsNullOrEmpty(s) ? I18n.T("report.none") : s; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (e.Y + scroll) / RowH();
            if (idx < 0 || idx >= items.Length) return;
            selectedId = items[idx].Id;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(items[idx]);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int max = items.Length * RowH() - Height;
            if (max < 0) max = 0;
            scroll -= e.Delta / 120 * Ui.Px(46);
            if (scroll < 0) scroll = 0;
            if (scroll > max) scroll = max;
            Invalidate();
        }
    }

    // =====================================================================
    //  我的游戏:自动扫描本机游戏,扫不到就手动添加 exe
    // =====================================================================
    public class GamesPage : Page
    {
        private readonly Card topCard, listCard;
        private readonly TextLabel title, sub, status, hintLbl;
        private readonly FlatButton scanBtn, addBtn, playBtn, pinBtn, delBtn, optBtn;
        private readonly GamesList list;

        private bool scanning;
        private DateTime lastScan = DateTime.MinValue;
        // 扫描线程回来时句柄可能还没建好(页面刚创建就自动扫描)。
        // 这时先把结果存下来,等句柄建好再回填,不然首批结果会丢。
        private InstalledGame[] pendingScan;
        private volatile bool pendingReady;

        public GamesPage(MainForm host) : base(host)
        {
            topCard = new Card();
            topCard.BackColor = Theme.Card;
            listCard = new Card();
            listCard.BackColor = Theme.Card;

            title = new TextLabel();
            title.Size = 15f;
            title.Style = FontStyle.Bold;
            title.Text = I18n.T("games.title");

            sub = new TextLabel();
            sub.Size = 8.6f;
            sub.ForeColor = Theme.Sub;
            sub.Ellipsis = true;
            sub.Text = I18n.T("games.sub");

            status = new TextLabel();
            status.Size = 8.4f;
            status.ForeColor = Theme.Faint;
            status.Ellipsis = true;

            // 底部操作栏左侧的提示,把「双击启动」这种隐藏操作说出来。
            hintLbl = new TextLabel();
            hintLbl.Size = 8.2f;
            hintLbl.ForeColor = Theme.Faint;
            hintLbl.Ellipsis = true;
            hintLbl.Text = I18n.T("games.hint");

            scanBtn = new FlatButton();
            scanBtn.Primary = false;
            scanBtn.FontPt = 9.2f;
            scanBtn.Text = I18n.T("games.scan");
            scanBtn.Click += delegate { Scan(); };

            addBtn = new FlatButton();
            addBtn.Primary = false;
            addBtn.FontPt = 9.2f;
            addBtn.Text = I18n.T("games.add");
            addBtn.Click += delegate { AddManual(); };

            list = new GamesList(Host);
            list.SelectionChanged += delegate { SyncActions(); };
            // §3.3：双击=启动保持不变，优化设置走行内图标与底部按钮。
            list.Activated += delegate { Launch(); };
            list.OptimizeActivated += delegate { OpenOptimize(); };

            playBtn = new FlatButton();
            playBtn.Primary = true;
            playBtn.FontPt = 9.2f;
            playBtn.Text = I18n.T("games.play");
            playBtn.Click += delegate { Launch(); };

            pinBtn = new FlatButton();
            pinBtn.Primary = false;
            pinBtn.FontPt = 9.2f;
            pinBtn.Text = I18n.T("games.pin");
            pinBtn.Click += delegate { TogglePin(); };

            delBtn = new FlatButton();
            delBtn.Primary = false;
            delBtn.FontPt = 9.2f;
            delBtn.Text = I18n.T("games.remove");
            delBtn.Click += delegate { RemoveSel(); };

            // §3.3 主入口：底部操作栏增加"优化设置"，选中态沿用 SyncActions 范式。
            optBtn = new FlatButton();
            optBtn.Primary = false;
            optBtn.FontPt = 9.2f;
            optBtn.Text = I18n.T("games.opt.entry");
            optBtn.Click += delegate { OpenOptimize(); };

            topCard.Controls.Add(title);
            topCard.Controls.Add(sub);
            topCard.Controls.Add(status);
            topCard.Controls.Add(scanBtn);
            topCard.Controls.Add(addBtn);

            listCard.Controls.Add(list);
            listCard.Controls.Add(hintLbl);
            listCard.Controls.Add(playBtn);
            listCard.Controls.Add(pinBtn);
            listCard.Controls.Add(delBtn);
            listCard.Controls.Add(optBtn);

            Controls.Add(topCard);
            Controls.Add(listCard);

            // 扫描结果和扫描时间都存进设置:页面打开时直接显示上次的结果,
            // 只有从来没扫过(或用户点「重新扫描」)才真的去读硬盘。
            lastScan = Host.St.GamesScannedAt;

            Reload();

            // 以「是否已有游戏」为准,而不是仅看时间戳:只要本地存过游戏就直接显示,
            // 绝不自动重扫(即便扫描时间因延迟保存丢失也不重扫)。只有列表为空这个
            // 真正没扫过的场景才自动扫一次。手动点「重新扫描」始终可用。
            if (Host.St.MyGames.Count == 0) Scan();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCards();
        }

        private void LayoutCards()
        {
            int w = Width, h = Height;
            if (w <= 0 || h <= 0) return;

            int gap = Ui.Px(16);
            int topH = Ui.Px(92);
            topCard.SetBounds(0, 0, w, topH);
            listCard.SetBounds(0, topH + gap, w, h - topH - gap);

            int pad = Ui.Px(24);
            int bh = Ui.Px(30), bw = Ui.Px(108);
            int textW = w - pad * 2 - bw * 2 - Ui.Px(20);
            if (textW < Ui.Px(120)) textW = Ui.Px(120);
            title.SetBounds(pad, Ui.Px(14), textW, Ui.Px(24));
            sub.SetBounds(pad, Ui.Px(40), textW, Ui.Px(18));
            status.SetBounds(pad, Ui.Px(62), w - pad * 2, Ui.Px(18));

            int rx = w - pad;
            addBtn.SetBounds(rx - bw, Ui.Px(22), bw, bh);
            scanBtn.SetBounds(rx - bw * 2 - Ui.Px(8), Ui.Px(22), bw, bh);

            int barH = Ui.Px(46);
            int innerH = listCard.Height - Ui.Px(14) - barH;
            if (innerH < Ui.Px(80)) innerH = Ui.Px(80);
            list.SetBounds(pad, Ui.Px(14), w - pad * 2, innerH);

            int by = Ui.Px(14) + innerH + Ui.Px(8);
            // 左侧是低频次级操作，右侧是唯一主操作“启动游戏”，中间保留提示。
            int abw = Ui.Px(84), abh = Ui.Px(30);
            int gapB = Ui.Px(8);
            delBtn.SetBounds(pad, by, abw, abh);
            pinBtn.SetBounds(pad + abw + gapB, by, abw, abh);
            playBtn.SetBounds(w - pad - abw, by, abw, abh);
            optBtn.SetBounds(w - pad - abw * 2 - gapB, by, abw, abh);

            int hintX = pinBtn.Right + Ui.Px(12);
            int hintW = Math.Max(0, optBtn.Left - hintX - Ui.Px(12));
            hintLbl.SetBounds(hintX, by, hintW, abh);
        }

        public override void Refresh(SysSample s)
        {
            // 别的页面可能改了锁定状态,这里顺手对齐徽标。
            if (!string.Equals(list.PinName, Host.PinnedGamePath(), StringComparison.OrdinalIgnoreCase))
            {
                list.PinName = Host.PinnedGamePath();
                SyncActions();
            }
        }

        private void Reload()
        {
            string keep = "";
            InstalledGame cur = list.Selected;
            if (cur != null) keep = cur.ExePath;

            InstalledGame[] all = Host.St.MyGameList();
            list.SetItems(all, keep);
            list.PinName = Host.PinnedGamePath();
            SyncActions();
            UpdateStatus(all.Length);
        }

        private void SyncActions()
        {
            InstalledGame g = list.Selected;
            playBtn.Enabled = g != null;
            pinBtn.Enabled = g != null;
            delBtn.Enabled = g != null;
            optBtn.Enabled = g != null;

            bool on = g != null && GameIdentity.FullPath(g.ExePath).Length > 0
                && string.Equals(Host.PinnedGamePath(), GameIdentity.FullPath(g.ExePath), StringComparison.OrdinalIgnoreCase);
            pinBtn.Text = I18n.T(on ? "games.pinned" : "games.pin");
        }

        /// <summary>策略弹窗保存/删除后的列表刷新入口，由 MainForm.SyncProfileChanged 统一调用（§3.6）。</summary>
        public void ReloadProfiles()
        {
            Reload();
            SyncActions();
        }

        /// <summary>打开单游戏策略弹窗；双击=启动的行为不变（§3.3）。</summary>
        private void OpenOptimize()
        {
            InstalledGame g = list.Selected;
            if (g == null) return;
            bool changed = GameProfileDialog.Edit(this, Host, g);
            if (changed) Host.SyncProfileChanged();
        }

        private void UpdateStatus(int count)
        {
            if (scanning)
            {
                status.Text = I18n.T("games.scanning");
                return;
            }
            string n = count.ToString();
            if (lastScan != DateTime.MinValue)
            {
                // 上次扫描不是今天,就把日期一起写出来,免得只显示时间让人以为是刚扫的。
                string when = lastScan.Date == DateTime.Today
                    ? lastScan.ToString("HH:mm")
                    : lastScan.ToString("MM-dd HH:mm");
                status.Text = I18n.T("games.count", n, when);
            }
            else if (count == 0)
                status.Text = I18n.T("games.never", n);
            else
                // 有已保存的游戏但扫描时间缺失(旧配置/延迟保存丢失):
                // 显示数量,别留空白让人误以为没扫描过。
                status.Text = I18n.T("games.count.plain", n);
        }

        /// <summary>后台扫描,结果回 UI 线程合并;不阻塞界面、不重复扫。</summary>
        private void Scan()
        {
            if (scanning) return;
            scanning = true;
            scanBtn.Enabled = false;
            scanBtn.Text = I18n.T("games.scanning.btn");
            status.Text = I18n.T("games.scanning");

            System.Threading.ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                InstalledGame[] found = null;
                try { found = GameScanner.Scan(); }
                catch (Exception ex) { Log.Write("gamescan: " + ex.Message); }

                try
                {
                    if (IsDisposed) return;
                    if (IsHandleCreated) BeginInvoke(new Action(delegate { OnScanned(found); }));
                    else
                    {
                        pendingScan = found;
                        pendingReady = true;
                    }
                }
                catch (Exception ex) { Log.Write("gamescan ui: " + ex.Message); }
            });
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!pendingReady) return;
            pendingReady = false;
            InstalledGame[] r = pendingScan;
            pendingScan = null;
            OnScanned(r);
        }

        private void OnScanned(InstalledGame[] found)
        {
            if (IsDisposed) return;
            scanning = false;
            scanBtn.Enabled = true;
            scanBtn.Text = I18n.T("games.scan");
            lastScan = DateTime.Now;
            Host.St.GamesScannedAt = lastScan;

            int added = 0;
            if (found != null)
            {
                for (int i = 0; i < found.Length; i++)
                {
                    if (Host.St.UpsertMyGame(found[i].Name, found[i].ExePath, found[i].Source)) added++;
                }
            }
            // 扫描时间和结果立即同步落盘,不能只靠 700ms 延迟定时器:
            // 用户扫完快速关窗/切页重建时定时器可能没触发,下次启动又重扫一遍。
            Host.St.Save();
            if (added > 0)
            {
                Host.SyncGameLibrary();
                Host.Toast(I18n.T("games.scanned", added));
            }
            Reload();
        }

        private void AddManual()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = I18n.T("games.add.title");
                dlg.Filter = "*.exe|*.exe";
                dlg.CheckFileExists = true;
                dlg.Multiselect = false;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                string path = dlg.FileName;
                string proc = "";
                try { proc = System.IO.Path.GetFileNameWithoutExtension(path); }
                catch { }
                if (string.IsNullOrEmpty(proc)) return;

                // 名字按游戏目录/内置库推断,不拿 exe 文件名当游戏名。
                string name = GameDb.DisplayName("", path);
                if (name.Length == 0) name = proc;

                Host.St.UpsertMyGame(name, path, "manual");
                // 用户亲手加进来的,以前误点的「不是游戏」标记作废。
                Host.St.UnblockName(proc);
                // 立刻落盘:手动添加的游戏不能因为延迟保存/崩溃而丢。
                try { Host.St.Save(); } catch (Exception) { }
                Host.SyncGameLibrary();
                Reload();
                list.SelectPath(path);
                SyncActions();
                Host.Toast(I18n.T("games.added", name));
            }
        }

        private void Launch()
        {
            InstalledGame g = list.Selected;
            if (g == null) return;
            string uri = (g.LaunchUri ?? "").Trim();
            if (uri.Length == 0 && string.IsNullOrEmpty(g.ExePath)) return;
            try
            {
                if (uri.Length > 0)
                {
                    try
                    {
                        var uriPsi = new System.Diagnostics.ProcessStartInfo();
                        uriPsi.FileName = uri;
                        uriPsi.UseShellExecute = true;
                        System.Diagnostics.Process.Start(uriPsi);
                        Host.Toast(I18n.T("games.launching", g.Name));
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("launch uri: " + ex.Message);
                        if (string.IsNullOrEmpty(g.ExePath)) throw;
                    }
                }
                var psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = g.ExePath;
                string dir = "";
                try { dir = System.IO.Path.GetDirectoryName(g.ExePath); }
                catch { }
                if (!string.IsNullOrEmpty(dir)) psi.WorkingDirectory = dir;
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
                Host.Toast(I18n.T("games.launching", g.Name));
            }
            catch (Exception ex)
            {
                Log.Write("launch game: " + ex.Message);
                Host.Toast(I18n.T("games.launch.fail"));
            }
        }

        private void TogglePin()
        {
            InstalledGame g = list.Selected;
            if (g == null || g.ProcName.Length == 0) return;
            Host.PinGame(g);
            SyncActions();
            list.Invalidate();
        }

        private void RemoveSel()
        {
            InstalledGame g = list.Selected;
            if (g == null) return;
            bool pinned = string.Equals(Host.PinnedGamePath(), GameIdentity.FullPath(g.ExePath), StringComparison.OrdinalIgnoreCase);

            // §4：移除游戏时若有专属策略，二次确认是否一并删除；默认"否"保留，便于重装后继续套用。
            bool profileRemoved = false;
            GameProfile prof = Host.Profiles != null
                ? Host.Profiles.FindForGame(g.ProcName, g.ExePath, g.Name, Host.St.MyGameList()) : null;
            if (prof != null)
            {
                DialogResult ask = MessageBox.Show(this,
                    I18n.T("games.opt.remove.ask", g.Name),
                    I18n.T("games.opt.remove.title"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (ask == DialogResult.Yes)
                {
                    profileRemoved = Host.Profiles.RemoveForGame(g.ProcName, g.ExePath, g.Name, Host.St.MyGameList());
                }
            }

            if (!Host.St.RemoveMyGame(g.ExePath)) return;
            if (pinned) Host.St.BoostPin = "";
            Host.SaveSettingsSoon();
            Host.SyncGameLibrary();
            if (profileRemoved) Host.SyncProfileChanged(); else Reload();
            Host.Toast(I18n.T("games.removed", g.Name));
        }
    }

    /// <summary>我的游戏列表:图标 + 名称 + exe 路径 + 来源/锁定标记,滚轮滚动。</summary>
    internal sealed class GamesList : Ctl
    {
        private readonly MainForm host;
        private readonly ToolTip tips = new ToolTip();
        private InstalledGame[] items = new InstalledGame[0];
        private int sel = -1;
        private int scroll;
        private int hover = -1;
        private string pinName = "";
        private string lastTip = "";
        // 行内图标点击后 modal 弹窗会吃掉第二次点击的时序，加一道短时护栏避免误触发启动。
        private DateTime lastOptimizeAt = DateTime.MinValue;

        public event Action SelectionChanged;
        public event Action Activated;
        /// <summary>§3.3：行内"优化设置"图标点击。</summary>
        public event Action OptimizeActivated;

        public string PinName
        {
            get { return pinName; }
            set { pinName = value ?? ""; Invalidate(); }
        }

        public InstalledGame Selected
        {
            get { return sel >= 0 && sel < items.Length ? items[sel] : null; }
        }

        public GamesList(MainForm host)
        {
            this.host = host;
            BackColor = Theme.Card;
            Cursor = Cursors.Hand;
        }

        private int RowH() { return Ui.Px(56); }

        /// <summary>§3.5：状态徽标数据源统一按三段式键查 ProfileStore，ProcName 只用于 pin。</summary>
        private GameProfile ProfileOf(InstalledGame g)
        {
            return g != null && host != null && host.Profiles != null
                ? host.Profiles.FindForGame(g.ProcName, g.ExePath, g.Name, items) : null;
        }

        /// <summary>换一批数据,尽量把选中项留在原来那一款上。</summary>
        public void SetItems(InstalledGame[] arr, string keepPath)
        {
            items = arr ?? new InstalledGame[0];
            int idx = -1;
            if (!string.IsNullOrEmpty(keepPath))
            {
                for (int i = 0; i < items.Length; i++)
                {
                    if (string.Equals(items[i].ExePath, keepPath, StringComparison.OrdinalIgnoreCase))
                    {
                        idx = i;
                        break;
                    }
                }
            }
            if (idx < 0 && items.Length > 0) idx = 0;
            sel = idx;
            if (items.Length == 0) scroll = 0;
            EnsureVisible();
            Invalidate();
        }

        public void SelectPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            for (int i = 0; i < items.Length; i++)
            {
                if (!string.Equals(items[i].ExePath, path, StringComparison.OrdinalIgnoreCase)) continue;
                sel = i;
                EnsureVisible();
                Invalidate();
                if (SelectionChanged != null) SelectionChanged();
                return;
            }
        }

        private void EnsureVisible()
        {
            if (sel < 0) return;
            int top = sel * RowH();
            if (top < scroll) scroll = top;
            else if (top + RowH() > scroll + Height) scroll = top + RowH() - Height;
            if (scroll < 0) scroll = 0;
        }

        private bool IsPinned(InstalledGame g)
        {
            return g != null && pinName.Length > 0 && GameIdentity.FullPath(g.ExePath) == pinName;
        }

        private static string SourceLabel(string src)
        {
            switch ((src ?? "").ToLowerInvariant())
            {
                case "steam": return I18n.T("games.src.steam");
                case "epic": return I18n.T("games.src.epic");
                case "gog": return I18n.T("games.src.gog");
                case "disk": return I18n.T("games.src.disk");
                case "manual": return I18n.T("games.src.manual");
                default: return I18n.T("games.src.reg");
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Prep(g);
            if (Width < 20 || Height < 20) return;

            if (items.Length == 0)
            {
                TextRenderer.DrawText(g, I18n.T("games.empty.title"), Theme.Bold(11f),
                    new Rectangle(0, 0, Width, Height / 2), Theme.Sub,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, I18n.T("games.empty.sub"), Theme.Regular(8.6f),
                    new Rectangle(Ui.Px(24), Height / 2 + Ui.Px(2), Width - Ui.Px(48), Ui.Px(44)),
                    Theme.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }

            int rowH = RowH();
            for (int i = 0; i < items.Length; i++)
            {
                int y = i * rowH - scroll;
                if (y > Height) break;
                if (y + rowH < 0) continue;

                InstalledGame it = items[i];
                bool on = i == sel;
                bool pinned = IsPinned(it);
                var rr = new RectangleF(0, y + Ui.Px(3), Width, rowH - Ui.Px(6));
                Ui.Fill(g, rr, Ui.Fp(8), on ? Theme.Alpha(Theme.Accent, 34)
                    : (i == hover ? Theme.Alpha(Theme.Sub, 16) : Theme.Bg));

                int pad = Ui.Px(12);
                int ico = Ui.Px(26);
                AppIcons.DrawApp(g, it.ExePath, new Rectangle(pad, y + Ui.Px(10), ico, ico),
                    on ? Theme.Accent : Theme.Sub, AppGlyph.Gamepad);

                int textX = pad + ico + Ui.Px(10);
                int textW = Width - textX - Ui.Px(84);
                TextRenderer.DrawText(g, it.Name, Theme.Bold(10.4f),
                    new Rectangle(textX, y + Ui.Px(7), textW, Ui.Px(20)),
                    on ? Theme.Accent : Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, it.ExePath, Theme.Regular(8.2f),
                    new Rectangle(textX, y + Ui.Px(28), textW, Ui.Px(16)), Theme.Faint,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | TextFormatFlags.PathEllipsis);

                TextRenderer.DrawText(g, SourceLabel(it.Source), Theme.Regular(8f),
                    new Rectangle(Width - Ui.Px(80), y + Ui.Px(5), Ui.Px(76), Ui.Px(18)),
                    Theme.Faint,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                // §3.3/§3.5：右侧 84px 预留区同时承载行内优化入口与策略徽标。
                // 图标用自绘"滑杆"而非字体图标，任何系统字体/主题下都不会变成方块。
                int ix = Width - Ui.Px(80);
                int iy = y + Ui.Px(30);
                int isz = Ui.Px(14);
                bool icoHot = i == hover;
                Color icoColor = icoHot ? Theme.Accent : Theme.Sub;
                Ui.Fill(g, new RectangleF(ix - Ui.Fp(2), iy - Ui.Fp(2), isz + Ui.Fp(4), isz + Ui.Fp(4)),
                    Ui.Fp(5), Theme.Alpha(icoColor, icoHot ? 34 : 14));
                using (var pen = new Pen(icoColor, 1f))
                {
                    g.DrawLine(pen, ix + Ui.Px(2), iy + Ui.Px(5), ix + isz - Ui.Px(2), iy + Ui.Px(5));
                    g.DrawLine(pen, ix + Ui.Px(2), iy + isz - Ui.Px(5), ix + isz - Ui.Px(2), iy + isz - Ui.Px(5));
                }
                using (var b = new SolidBrush(icoColor))
                {
                    g.FillEllipse(b, ix + isz / 2 - Ui.Fp(2), iy + Ui.Px(3), Ui.Fp(4), Ui.Fp(4));
                    g.FillEllipse(b, ix + isz / 3 - Ui.Fp(2), iy + isz - Ui.Px(7), Ui.Fp(4), Ui.Fp(4));
                }

                if (pinned)
                {
                    TextRenderer.DrawText(g, I18n.T("games.pinned"), Theme.Regular(8f),
                        new Rectangle(Width - Ui.Px(64), y + Ui.Px(28), Ui.Px(30), Ui.Px(18)),
                        Theme.Accent,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }

                GameProfile prof = ProfileOf(it);
                bool own = prof != null;
                var badgeRect = new RectangleF(Width - Ui.Px(34), y + Ui.Px(29), Ui.Px(32), Ui.Px(17));
                if (own) Ui.Fill(g, badgeRect, Ui.Fp(6), Theme.Alpha(Theme.Accent, 34));
                TextRenderer.DrawText(g, I18n.T(own ? "games.opt.badge.own" : "games.opt.badge.global"),
                    Theme.Regular(8f), Rectangle.Round(badgeRect),
                    own ? Theme.Accent : Theme.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetTip("");
            if (hover < 0) return;
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y + scroll) / RowH();
            if (idx < 0 || idx >= items.Length) idx = -1;
            UpdateTip(e, idx);
            if (idx == hover) return;
            hover = idx;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (e.Y + scroll) / RowH();
            if (idx < 0 || idx >= items.Length) return;

            bool onIcon = IsOptimizeHit(idx, e.X, e.Y);
            if (idx != sel)
            {
                sel = idx;
                Invalidate();
                if (SelectionChanged != null) SelectionChanged();
            }
            // 行内图标即入口；双击=启动仍由 OnMouseDoubleClick 处理，二者互不改写。
            if (onIcon && OptimizeActivated != null)
            {
                lastOptimizeAt = DateTime.UtcNow;
                OptimizeActivated();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (e.Y + scroll) / RowH();
            if (idx < 0 || idx >= items.Length) return;
            if (IsOptimizeHit(idx, e.X, e.Y)) return;
            if ((DateTime.UtcNow - lastOptimizeAt).TotalSeconds < 1.0) return;
            if (Activated != null) Activated();
        }

        private bool IsOptimizeHit(int idx, int x, int y)
        {
            if (idx < 0 || idx >= items.Length) return false;
            int top = idx * RowH() - scroll + Ui.Px(28);
            int left = Width - Ui.Px(82);
            int size = Ui.Px(18);
            return x >= left && x <= left + size && y >= top && y <= top + size;
        }

        /// <summary>悬停行内图标给出入口说明；悬停徽标给出上次保存时间（§3.5）。</summary>
        private void UpdateTip(MouseEventArgs e, int idx)
        {
            if (idx < 0) { SetTip(""); return; }
            if (IsOptimizeHit(idx, e.X, e.Y))
            {
                InstalledGame g = items[idx];
                string n = g != null && g.Name.Length > 0 ? g.Name : I18n.T("games.opt.unnamed");
                SetTip(I18n.T("games.opt.entry.tip", n));
                return;
            }
            GameProfile p = ProfileOf(items[idx]);
            SetTip(p != null && p.LastUsed != DateTime.MinValue
                ? I18n.T("games.opt.header.saved", p.LastUsed.ToString("yyyy-MM-dd HH:mm"))
                : "");
        }

        private void SetTip(string text)
        {
            if (text == lastTip) return;
            lastTip = text;
            tips.SetToolTip(this, text);
            if (text.Length == 0) tips.Hide(this);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int max = items.Length * RowH() - Height;
            if (max < 0) max = 0;
            scroll -= e.Delta / 120 * Ui.Px(46);
            if (scroll < 0) scroll = 0;
            if (scroll > max) scroll = max;
            Invalidate();
        }
    }
}
