using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using FrameForge.Sys;

namespace FrameForge.UI
{
    /// <summary>
    /// 叠加层「调色台」：左侧一列颜色角色，右侧取色区，预设放在取色区下方。
    /// 改动即时作用到叠加层，取消整体回滚；八个角色色仍写回 Settings，
    /// 自绘 HUD / RTSS / 设置页预览共用。
    /// </summary>
    public sealed class OverlayColorDialog : Form
    {
        private sealed class Chip
        {
            public string Name;
            public string[] Hex;      // 8 个 #RRGGBB
            public bool Builtin;
            public Rectangle Rect;
        }

        private static readonly string[] RoleKeys =
        {
            "ov.color.fps", "ov.color.low", "ov.color.frame", "ov.color.label",
            "ov.color.ambient", "ov.color.value", "ov.color.warn", "ov.color.hot"
        };

        // 内置预设（顺序同角色：FPS、低帧、帧时间、标签、氛围、数值、温度、高温）
        private static readonly string[][] Builtin =
        {
            new[] { "cinnabar", "", "", "", "", "", "", "", "" },
            new[] { "emerald", "#3DDC84", "#7BE8B0", "#9BE7C4", "#8FA39A", "#5BC49A", "#E6F4EC", "#FFC857", "#FF5C5C" },
            new[] { "neon", "#FF4FA3", "#FF8CC6", "#C77DFF", "#A99BB8", "#B388EB", "#F5EAFB", "#FFC857", "#FF4D4D" },
            new[] { "cyan", "#22D3EE", "#67E8F9", "#38BDF8", "#8AA4B5", "#5EEAD4", "#E6F7FB", "#FFC857", "#FF5C5C" },
            new[] { "white", "#FFFFFF", "#D0D3D8", "#E5E7EB", "#9AA0A8", "#B8BDC6", "#F5F6F8", "#FFC857", "#FF5C5C" }
        };

        private static readonly string[] Quick =
        {
            "#FF3B30", "#FF6A3D", "#FF9F0A", "#FFC857", "#C6F432", "#3DDC84",
            "#2DD4BF", "#22D3EE", "#3B82F6", "#8B5CF6", "#FF4FA3", "#FFFFFF"
        };

        private readonly Settings st;
        private readonly Action live;
        private readonly Color[] colors = new Color[8];

        // 打开时的快照，取消时整体回滚
        private readonly string snapTheme;
        private readonly bool snapReady;
        private readonly string snapActive;
        private readonly string[] snapHex = new string[8];

        private readonly List<Chip> chips = new List<Chip>();
        private readonly Rectangle[] roleRects = new Rectangle[8];
        private readonly Rectangle[] quickRects = new Rectangle[12];

        private Rectangle closeR, previewR, editSwatchR, svR, hueR, hexBoxR, sysR;
        private Rectangle rolesLabelR, swatchesLabelR, presetsLabelR;
        private int sel;
        private float hue, sat = 1f, val = 1f;
        private int drag;             // 1 = SV, 2 = 色相
        private int hoverChip = -1, hoverRole = -1, hoverQuick = -1;
        private bool hoverClose;
        private Bitmap svBmp;
        private float svBmpHue = -1f;

        private TextBox hex;
        private bool settingHex;
        private FlatButton btnSave, btnDel;

        public OverlayColorDialog(Settings settings) : this(settings, null) { }

        public OverlayColorDialog(Settings settings, Action livePreview)
        {
            st = settings;
            live = livePreview;

            snapTheme = settings.OverlayTheme;
            snapReady = settings.OvCustomReady;
            snapActive = settings.OvPresetActive ?? "";
            snapHex[0] = settings.OvFps; snapHex[1] = settings.OvLow; snapHex[2] = settings.OvFrame;
            snapHex[3] = settings.OvLabel; snapHex[4] = settings.OvAmbient; snapHex[5] = settings.OvValue;
            snapHex[6] = settings.OvWarn; snapHex[7] = settings.OvHot;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Theme.Card;
            DoubleBuffered = true;
            KeyPreview = true;
            ClientSize = new Size(Ui.Px(840), Ui.Px(640));

            OverlaySkin skin = OverlayPalette.Custom(settings);
            colors[0] = skin.Fps; colors[1] = skin.Low; colors[2] = skin.Frame; colors[3] = skin.Label;
            colors[4] = skin.Ambient; colors[5] = skin.Value; colors[6] = skin.Warn; colors[7] = skin.Hot;

            LoadHsv();
            BuildLayout();
            BuildChips();
            BuildControls();
            LayoutChips();
            UpdateButtons();
        }

        // ---------------- 布局 ----------------

        private void BuildLayout()
        {
            int pad = Ui.Px(30);
            int w = ClientSize.Width;

            closeR = new Rectangle(w - pad - Ui.Px(24), Ui.Px(20), Ui.Px(28), Ui.Px(28));

            // 左侧：实时预览 + 单列角色
            previewR = new Rectangle(pad, Ui.Px(84), Ui.Px(340), Ui.Px(116));
            rolesLabelR = new Rectangle(pad, Ui.Px(206), Ui.Px(300), Ui.Px(18));
            for (int i = 0; i < 8; i++)
                roleRects[i] = new Rectangle(pad, Ui.Px(228) + i * Ui.Px(40), Ui.Px(340), Ui.Px(36));

            // 右侧：当前角色 + 取色 + 常用色 + 预设
            int rx = Ui.Px(404);
            editSwatchR = new Rectangle(rx, Ui.Px(84), Ui.Px(40), Ui.Px(40));
            hexBoxR = new Rectangle(Ui.Px(600), Ui.Px(88), Ui.Px(104), Ui.Px(32));
            sysR = new Rectangle(Ui.Px(714), Ui.Px(88), Ui.Px(96), Ui.Px(32));

            svR = new Rectangle(rx, Ui.Px(144), Ui.Px(356), Ui.Px(196));
            hueR = new Rectangle(Ui.Px(770), Ui.Px(144), Ui.Px(24), Ui.Px(196));

            swatchesLabelR = new Rectangle(rx, Ui.Px(352), Ui.Px(220), Ui.Px(18));
            int qs = Ui.Px(24);
            int qgap = Ui.Px(10);
            for (int i = 0; i < 12; i++)
                quickRects[i] = new Rectangle(rx + i * (qs + qgap), Ui.Px(372), qs, qs);

            presetsLabelR = new Rectangle(rx, Ui.Px(412), Ui.Px(160), Ui.Px(20));
        }

        private void BuildControls()
        {
            hex = new TextBox();
            hex.BorderStyle = BorderStyle.None;
            hex.BackColor = Theme.CardAlt;
            hex.ForeColor = Theme.Text;
            hex.Font = Theme.F(10f, FontStyle.Regular);
            hex.MaxLength = 7;
            hex.CharacterCasing = CharacterCasing.Upper;
            hex.SetBounds(hexBoxR.X + Ui.Px(10), hexBoxR.Y + (hexBoxR.Height - Ui.Px(18)) / 2,
                hexBoxR.Width - Ui.Px(20), Ui.Px(18));
            hex.TextChanged += delegate
            {
                if (settingHex) return;
                string t = hex.Text;
                if (t.Length > 0 && t[0] != '#') t = "#" + t;
                if (!IsHex(t)) return;
                colors[sel] = FromHex(t, colors[sel]);
                LoadHsv();
                Commit(false);
            };
            hex.Leave += delegate { SyncHex(); };
            Controls.Add(hex);
            SyncHex();

            var btnSys = new FlatButton();
            btnSys.Primary = false;
            btnSys.FontPt = 8.5f;
            btnSys.Radius = 6;
            btnSys.Text = I18n.T("ov.cs.sys");
            btnSys.Click += delegate { SystemPick(); };
            btnSys.SetBounds(sysR.X, sysR.Y, sysR.Width, sysR.Height);
            Controls.Add(btnSys);

            btnSave = new FlatButton();
            btnSave.Primary = false;
            btnSave.FontPt = 8.5f;
            btnSave.Radius = 6;
            btnSave.Text = I18n.T("ov.preset.save");
            btnSave.Click += delegate { SavePreset(); };
            btnSave.SetBounds(Ui.Px(700), Ui.Px(408), Ui.Px(110), Ui.Px(28));
            Controls.Add(btnSave);

            btnDel = new FlatButton();
            btnDel.Primary = false;
            btnDel.FontPt = 8.5f;
            btnDel.Radius = 6;
            btnDel.Text = I18n.T("ov.preset.del");
            btnDel.Click += delegate { DeletePreset(); };
            btnDel.SetBounds(Ui.Px(610), Ui.Px(408), Ui.Px(80), Ui.Px(28));
            Controls.Add(btnDel);

            var btnReset = new FlatButton();
            btnReset.Primary = false;
            btnReset.FontPt = 9f;
            btnReset.Text = I18n.T("ov.colors.reset");
            btnReset.Click += delegate { ApplyChipColors(Builtin[0]); st.OvPresetActive = ""; };
            btnReset.SetBounds(Ui.Px(30), Ui.Px(574), Ui.Px(110), Ui.Px(36));
            Controls.Add(btnReset);

            var btnCancel = new FlatButton();
            btnCancel.Primary = false;
            btnCancel.FontPt = 9.5f;
            btnCancel.Text = I18n.T("dialog.cancel");
            btnCancel.Click += delegate { CancelAll(); };
            btnCancel.SetBounds(Ui.Px(600), Ui.Px(574), Ui.Px(96), Ui.Px(36));
            Controls.Add(btnCancel);

            var btnOk = new FlatButton();
            btnOk.Primary = true;
            btnOk.FontPt = 9.5f;
            btnOk.Text = I18n.T("ov.cs.apply");
            btnOk.Click += delegate { ApplyAndClose(); };
            btnOk.SetBounds(Ui.Px(706), Ui.Px(574), Ui.Px(104), Ui.Px(36));
            Controls.Add(btnOk);

            KeyDown += delegate(object o, KeyEventArgs k)
            {
                if (k.KeyCode == Keys.Escape) { CancelAll(); return; }
                if (hex != null && hex.Focused) return;
                if (k.KeyCode == Keys.Up) { SelectRole((sel + 7) % 8); k.Handled = true; }
                else if (k.KeyCode == Keys.Down) { SelectRole((sel + 1) % 8); k.Handled = true; }
                else if (k.KeyCode == Keys.Enter && !(ActiveControl is FlatButton)) { ApplyAndClose(); k.Handled = true; }
            };
        }

        private void BuildChips()
        {
            chips.Clear();
            for (int i = 0; i < Builtin.Length; i++)
            {
                var c = new Chip();
                c.Builtin = true;
                c.Name = I18n.T("ov.cs.p." + Builtin[i][0]);
                c.Hex = new string[8];
                if (i == 0)
                {
                    OverlaySkin s = OverlayPalette.For("cinnabar");
                    c.Hex[0] = OverlayPalette.Hex(s.Fps); c.Hex[1] = OverlayPalette.Hex(s.Low);
                    c.Hex[2] = OverlayPalette.Hex(s.Frame); c.Hex[3] = OverlayPalette.Hex(s.Label);
                    c.Hex[4] = OverlayPalette.Hex(s.Ambient); c.Hex[5] = OverlayPalette.Hex(s.Value);
                    c.Hex[6] = OverlayPalette.Hex(s.Warn); c.Hex[7] = OverlayPalette.Hex(s.Hot);
                    Builtin[0] = BuildCinnabarRow(c.Hex);
                }
                else
                {
                    for (int k = 0; k < 8; k++) c.Hex[k] = Builtin[i][k + 1];
                }
                chips.Add(c);
            }
            List<string[]> user = ParsePresets(st.OvPresets);
            for (int i = 0; i < user.Count; i++)
            {
                var c = new Chip();
                c.Name = user[i][0];
                c.Hex = new string[8];
                for (int k = 0; k < 8; k++) c.Hex[k] = user[i][k + 1];
                chips.Add(c);
            }
        }

        private static string[] BuildCinnabarRow(string[] h)
        {
            string[] r = new string[9];
            r[0] = "cinnabar";
            for (int i = 0; i < 8; i++) r[i + 1] = h[i];
            return r;
        }

        /// <summary>预设按两到三行排列；超出可视区的条目不再布局，避免压住底部按钮。</summary>
        private void LayoutChips()
        {
            int x = Ui.Px(404), y = Ui.Px(442);
            int h = Ui.Px(30), gap = Ui.Px(6);
            int maxX = ClientSize.Width - Ui.Px(30);
            int maxY = Ui.Px(550);
            Font f = Theme.F(9f, FontStyle.Regular);
            for (int i = 0; i < chips.Count; i++)
            {
                int tw = TextRenderer.MeasureText(chips[i].Name, f, new Size(1000, 100), TextFormatFlags.NoPadding).Width;
                int w = Ui.Px(12) + Ui.Px(30) + Ui.Px(8) + tw + Ui.Px(12);
                if (x + w > maxX) { x = Ui.Px(404); y += h + gap; }
                if (y + h > maxY) { chips[i].Rect = Rectangle.Empty; continue; }
                chips[i].Rect = new Rectangle(x, y, w, h);
                x += w + gap;
            }
        }

        // ---------------- 颜色状态 ----------------

        private void LoadHsv()
        {
            float h, s, v;
            RgbToHsv(colors[sel], out h, out s, out v);
            if (s > 0.001f && v > 0.001f) hue = h;
            sat = s;
            val = v;
        }

        public static void RgbToHsv(Color c, out float h, out float s, out float v)
        {
            float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            float d = max - min;
            v = max;
            s = max <= 0f ? 0f : d / max;
            if (d <= 0f) { h = 0f; return; }
            if (max == r) h = ((g - b) / d) % 6f;
            else if (max == g) h = (b - r) / d + 2f;
            else h = (r - g) / d + 4f;
            h *= 60f;
            if (h < 0f) h += 360f;
        }

        public static Color HsvToRgb(float h, float s, float v)
        {
            h = h % 360f;
            if (h < 0f) h += 360f;
            float c = v * s;
            float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
            float m = v - c;
            float r = 0f, g = 0f, b = 0f;
            if (h < 60f) { r = c; g = x; }
            else if (h < 120f) { r = x; g = c; }
            else if (h < 180f) { g = c; b = x; }
            else if (h < 240f) { g = x; b = c; }
            else if (h < 300f) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb(255, Clamp8((r + m) * 255f), Clamp8((g + m) * 255f), Clamp8((b + m) * 255f));
        }

        private static int Clamp8(float f)
        {
            int i = (int)Math.Round(f);
            return i < 0 ? 0 : (i > 255 ? 255 : i);
        }

        private void SyncHex()
        {
            if (hex == null) return;
            settingHex = true;
            hex.Text = OverlayPalette.Hex(colors[sel]);
            // 把光标放到末尾，避免打开面板时整段文字被系统蓝底选中。
            hex.Select(hex.TextLength, 0);
            settingHex = false;
        }

        private void WriteColors()
        {
            st.OvFps = OverlayPalette.Hex(colors[0]);
            st.OvLow = OverlayPalette.Hex(colors[1]);
            st.OvFrame = OverlayPalette.Hex(colors[2]);
            st.OvLabel = OverlayPalette.Hex(colors[3]);
            st.OvAmbient = OverlayPalette.Hex(colors[4]);
            st.OvValue = OverlayPalette.Hex(colors[5]);
            st.OvWarn = OverlayPalette.Hex(colors[6]);
            st.OvHot = OverlayPalette.Hex(colors[7]);
        }

        /// <summary>每次改色都即时写回设置并刷新叠加层，所见即所得；取消时再整体回滚。</summary>
        private void Commit(bool syncHex)
        {
            WriteColors();
            st.OverlayTheme = "custom";
            st.OvCustomReady = true;
            if (syncHex) SyncHex();
            if (live != null) { try { live(); } catch (Exception) { } }
            UpdateButtons();
            Invalidate();
        }

        private void SelectRole(int i)
        {
            if (i < 0 || i > 7) return;
            sel = i;
            LoadHsv();
            SyncHex();
            Invalidate();
        }

        private void ApplyChipColors(string[] hexes)
        {
            // hexes 可能带名称首位(9 项)或纯 8 项
            int off = hexes.Length == 9 ? 1 : 0;
            for (int i = 0; i < 8; i++) colors[i] = FromHex(hexes[i + off], colors[i]);
            LoadHsv();
            Commit(true);
        }

        private void SystemPick()
        {
            using (var cd = new ColorDialog())
            {
                cd.FullOpen = true;
                cd.Color = colors[sel];
                if (cd.ShowDialog(this) != DialogResult.OK) return;
                colors[sel] = Color.FromArgb(255, cd.Color.R, cd.Color.G, cd.Color.B);
                LoadHsv();
                Commit(true);
            }
        }

        private void ApplyAndClose()
        {
            st.OvPresetActive = MatchUserPreset();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void CancelAll()
        {
            // 回滚到打开前的状态
            st.OverlayTheme = snapTheme;
            st.OvCustomReady = snapReady;
            st.OvPresetActive = snapActive;
            st.OvFps = snapHex[0]; st.OvLow = snapHex[1]; st.OvFrame = snapHex[2]; st.OvLabel = snapHex[3];
            st.OvAmbient = snapHex[4]; st.OvValue = snapHex[5]; st.OvWarn = snapHex[6]; st.OvHot = snapHex[7];
            if (live != null) { try { live(); } catch (Exception) { } }
            DialogResult = DialogResult.Cancel;
            Close();
        }

        // ---------------- 预设 ----------------

        private int MatchChip()
        {
            for (int i = 0; i < chips.Count; i++)
            {
                bool same = true;
                for (int k = 0; k < 8; k++)
                {
                    if (!string.Equals(chips[i].Hex[k], OverlayPalette.Hex(colors[k]), StringComparison.OrdinalIgnoreCase))
                    { same = false; break; }
                }
                if (same) return i;
            }
            return -1;
        }

        private string MatchUserPreset()
        {
            int m = MatchChip();
            if (m >= 0 && !chips[m].Builtin) return chips[m].Name;
            return "";
        }

        private void UpdateButtons()
        {
            int m = MatchChip();
            bool userMatch = m >= 0 && !chips[m].Builtin;
            if (btnDel != null) btnDel.Visible = userMatch;
            if (btnSave != null) btnSave.Visible = true;
        }

        private void SavePreset()
        {
            string name;
            if (!DialogBox.Prompt(this, I18n.T("ov.preset.save"), I18n.T("ov.preset.name"), "", out name)) return;
            name = CleanName(name);
            if (name.Length == 0) return;

            List<string[]> list = ParsePresets(st.OvPresets);
            string[] rec = new string[9];
            rec[0] = name;
            for (int i = 0; i < 8; i++) rec[i + 1] = OverlayPalette.Hex(colors[i]);
            bool replaced = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i][0], name, StringComparison.OrdinalIgnoreCase)) { list[i] = rec; replaced = true; break; }
            }
            if (!replaced) list.Add(rec);
            st.OvPresets = JoinPresets(list);
            st.OvPresetActive = name;
            try { st.Save(); } catch (Exception) { }
            BuildChips();
            LayoutChips();
            UpdateButtons();
            Invalidate();
        }

        private void DeletePreset()
        {
            int m = MatchChip();
            if (m < 0 || chips[m].Builtin) return;
            string name = chips[m].Name;
            List<string[]> list = ParsePresets(st.OvPresets);
            for (int k = list.Count - 1; k >= 0; k--)
                if (string.Equals(list[k][0], name, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(k);
            st.OvPresets = JoinPresets(list);
            if (string.Equals(st.OvPresetActive, name, StringComparison.OrdinalIgnoreCase)) st.OvPresetActive = "";
            try { st.Save(); } catch (Exception) { }
            BuildChips();
            LayoutChips();
            UpdateButtons();
            Invalidate();
        }

        private static string CleanName(string s)
        {
            if (s == null) return "";
            s = s.Replace("|", " ").Replace(";", " ").Trim();
            if (s.Length > 16) s = s.Substring(0, 16);
            return s;
        }

        private static List<string[]> ParsePresets(string raw)
        {
            var list = new List<string[]>();
            if (string.IsNullOrEmpty(raw)) return list;
            string[] rows = raw.Split(';');
            foreach (string row in rows)
            {
                if (row.Length == 0) continue;
                string[] parts = row.Split('|');
                if (parts.Length != 9) continue;
                bool ok = true;
                for (int i = 1; i < 9; i++)
                    if (!IsHex(parts[i])) { ok = false; break; }
                if (ok) list.Add(parts);
            }
            return list;
        }

        private static string JoinPresets(List<string[]> list)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(list[i][0]);
                for (int c = 1; c < 9; c++) sb.Append('|').Append(list[i][c]);
                sb.Append(';');
            }
            return sb.ToString();
        }

        public static bool IsHex(string s)
        {
            if (s == null || s.Length != 7 || s[0] != '#') return false;
            for (int i = 1; i < 7; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        private static Color FromHex(string h, Color fallback)
        {
            if (!IsHex(h)) return fallback;
            try
            {
                int v = int.Parse(h.Substring(1), System.Globalization.NumberStyles.HexNumber);
                return Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
            }
            catch (Exception) { return fallback; }
        }

        // ---------------- 鼠标 ----------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Point p = e.Location;
            if (closeR.Contains(p)) { CancelAll(); return; }
            for (int i = 0; i < chips.Count; i++)
            {
                if (chips[i].Rect.IsEmpty || !chips[i].Rect.Contains(p)) continue;
                ApplyChipColors(chips[i].Hex);
                st.OvPresetActive = chips[i].Builtin ? "" : chips[i].Name;
                return;
            }
            for (int i = 0; i < 8; i++)
                if (roleRects[i].Contains(p)) { SelectRole(i); return; }
            if (editSwatchR.Contains(p)) { SystemPick(); return; }
            for (int i = 0; i < 12; i++)
            {
                if (!quickRects[i].Contains(p)) continue;
                colors[sel] = FromHex(Quick[i], colors[sel]);
                LoadHsv();
                Commit(true);
                return;
            }
            if (svR.Contains(p)) { drag = 1; Capture = true; PickSv(p); return; }
            if (hueR.Contains(p)) { drag = 2; Capture = true; PickHue(p); return; }
            if (p.Y < Ui.Px(70))
            {
                Native.ReleaseCapture();
                Native.SendMessage(Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag == 1) { PickSv(e.Location); return; }
            if (drag == 2) { PickHue(e.Location); return; }
            int hc = -1, hr = -1, hq = -1;
            for (int i = 0; i < chips.Count; i++)
                if (!chips[i].Rect.IsEmpty && chips[i].Rect.Contains(e.Location)) hc = i;
            for (int i = 0; i < 8; i++) if (roleRects[i].Contains(e.Location)) hr = i;
            for (int i = 0; i < 12; i++) if (quickRects[i].Contains(e.Location)) hq = i;
            bool cl = closeR.Contains(e.Location);
            bool hand = hc >= 0 || hr >= 0 || hq >= 0 || cl || editSwatchR.Contains(e.Location)
                || svR.Contains(e.Location) || hueR.Contains(e.Location);
            Cursor = hand ? Cursors.Hand : Cursors.Default;
            if (hc != hoverChip || hr != hoverRole || hq != hoverQuick || cl != hoverClose)
            {
                hoverChip = hc; hoverRole = hr; hoverQuick = hq; hoverClose = cl;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (drag != 0) { drag = 0; Capture = false; }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverChip != -1 || hoverRole != -1 || hoverQuick != -1 || hoverClose)
            {
                hoverChip = -1; hoverRole = -1; hoverQuick = -1; hoverClose = false;
                Invalidate();
            }
        }

        private void PickSv(Point p)
        {
            sat = Math.Max(0f, Math.Min(1f, (p.X - svR.X) / (float)svR.Width));
            val = 1f - Math.Max(0f, Math.Min(1f, (p.Y - svR.Y) / (float)svR.Height));
            colors[sel] = HsvToRgb(hue, sat, val);
            Commit(true);
        }

        private void PickHue(Point p)
        {
            hue = Math.Max(0f, Math.Min(359.9f, (p.Y - hueR.Y) / (float)hueR.Height * 360f));
            colors[sel] = HsvToRgb(hue, sat, val);
            Commit(true);
        }

        // ---------------- 绘制 ----------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int pref = 2;
            if (Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4) != 0)
            {
                using (GraphicsPath p = Ui.Round(new RectangleF(0, 0, Width, Height), Ui.Fp(8)))
                    Region = new Region(p);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (svBmp != null) { svBmp.Dispose(); svBmp = null; }
                foreach (Font f in monoFonts.Values)
                {
                    try { f.Dispose(); } catch (Exception) { }
                }
                monoFonts.Clear();
            }
            base.Dispose(disposing);
        }

        private static void Lbl(Graphics g, string t, float pt, FontStyle fs, Rectangle r, Color c, ContentAlignment a)
        {
            TextRenderer.DrawText(g, t, Theme.F(pt, fs), r, c,
                Ui.Flags(a, false) | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            int pad = Ui.Px(30);

            using (GraphicsPath p = Ui.Round(new RectangleF(0, 0, Width - 1, Height - 1), Ui.Fp(8)))
            using (Pen pen = new Pen(Theme.Border, 1f))
                g.DrawPath(pen, p);

            Lbl(g, I18n.T("ov.colors.title"), 15f, FontStyle.Bold,
                new Rectangle(pad, Ui.Px(22), Width - pad * 2 - Ui.Px(40), Ui.Px(30)), Theme.Text, ContentAlignment.MiddleLeft);
            Lbl(g, I18n.T("ov.cs.live"), 8.5f, FontStyle.Regular,
                new Rectangle(pad, Ui.Px(50), Width - pad * 2, Ui.Px(20)), Theme.Sub, ContentAlignment.MiddleLeft);
            PaintClose(g);

            // 左侧
            PaintPreview(g);
            Lbl(g, I18n.T("ov.cs.roles"), 9f, FontStyle.Bold, rolesLabelR, Theme.Sub, ContentAlignment.MiddleLeft);
            PaintRoles(g);

            // 右侧当前角色
            PaintEditHeader(g);

            // 取色区
            PaintPicker(g);

            Lbl(g, I18n.T("ov.cs.swatches"), 9f, FontStyle.Bold, swatchesLabelR, Theme.Sub, ContentAlignment.MiddleLeft);
            PaintQuick(g);

            Lbl(g, I18n.T("ov.preset"), 9f, FontStyle.Bold, presetsLabelR, Theme.Sub, ContentAlignment.MiddleLeft);
            PaintChips(g);

            // 底部分隔与提示
            using (var pen = new Pen(Color.FromArgb(70, Theme.Border), 1f))
                g.DrawLine(pen, pad, Ui.Px(560), Width - pad, Ui.Px(560));
            Lbl(g, I18n.T("ov.cs.footer"), 8.5f, FontStyle.Regular,
                new Rectangle(Ui.Px(156), Ui.Px(574), Ui.Px(420), Ui.Px(36)), Theme.Faint, ContentAlignment.MiddleLeft);
        }

        private void PaintClose(Graphics g)
        {
            if (hoverClose)
            {
                using (GraphicsPath p = Ui.Round(closeR, Ui.Fp(6)))
                using (var b = new SolidBrush(Theme.CardAlt)) g.FillPath(b, p);
            }
            int m = Ui.Px(9);
            using (var pen = new Pen(hoverClose ? Theme.Text : Theme.Sub, Ui.Fp(1.6f)))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                g.DrawLine(pen, closeR.X + m, closeR.Y + m, closeR.Right - m, closeR.Bottom - m);
                g.DrawLine(pen, closeR.Right - m, closeR.Y + m, closeR.X + m, closeR.Bottom - m);
            }
        }

        private void PaintEditHeader(Graphics g)
        {
            // 当前编辑角色的色块，点它可直接打开系统取色器
            using (GraphicsPath p = Ui.Round(editSwatchR, Ui.Fp(10)))
            {
                using (var b = new SolidBrush(colors[sel])) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(80, 128, 128, 128), 1f)) g.DrawPath(pen, p);
            }
            Lbl(g, I18n.T("ov.cs.editing"), 8f, FontStyle.Regular,
                new Rectangle(editSwatchR.Right + Ui.Px(10), Ui.Px(84), Ui.Px(220), Ui.Px(16)),
                Theme.Sub, ContentAlignment.MiddleLeft);
            Lbl(g, I18n.T(RoleKeys[sel]), 10.5f, FontStyle.Bold,
                new Rectangle(editSwatchR.Right + Ui.Px(10), Ui.Px(100), Ui.Px(240), Ui.Px(24)),
                Theme.Text, ContentAlignment.MiddleLeft);

            // HEX 输入框底
            using (GraphicsPath p = Ui.Round(hexBoxR, Ui.Fp(6)))
            {
                using (var b = new SolidBrush(Theme.CardAlt)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, p);
            }
        }

        private void PaintChips(Graphics g)
        {
            int active = MatchChip();
            for (int i = 0; i < chips.Count; i++)
            {
                Chip c = chips[i];
                if (c.Rect.IsEmpty) continue;
                bool on = i == active;
                using (GraphicsPath p = Ui.Round(c.Rect, Ui.Fp(7)))
                {
                    using (var b = new SolidBrush(on || i == hoverChip ? Theme.CardAlt : Theme.Card))
                        g.FillPath(b, p);
                    using (var pen = new Pen(on ? Theme.Accent : Theme.Border, on ? Ui.Fp(1.6f) : 1f))
                        g.DrawPath(pen, p);
                }
                int dot = Ui.Px(8);
                int dx = c.Rect.X + Ui.Px(12);
                int dy = c.Rect.Y + (c.Rect.Height - dot) / 2;
                int[] show = { 0, 2, 5 };
                for (int k = 0; k < show.Length; k++)
                {
                    using (var b = new SolidBrush(FromHex(c.Hex[show[k]], Color.Gray)))
                        g.FillEllipse(b, dx + k * (dot + Ui.Px(3)), dy, dot, dot);
                }
                Rectangle tr = new Rectangle(c.Rect.X + Ui.Px(12) + Ui.Px(30) + Ui.Px(8),
                    c.Rect.Y, c.Rect.Width - Ui.Px(12) - Ui.Px(30) - Ui.Px(8) - Ui.Px(10), c.Rect.Height);
                Lbl(g, c.Name, 9f, on ? FontStyle.Bold : FontStyle.Regular, tr, Theme.Text, ContentAlignment.MiddleLeft);
            }
        }

        private void PaintPreview(Graphics g)
        {
            Rectangle r = previewR;
            // 预览区域只留一圈发丝线，不再铺黑底；HUD 半透明浮在对话框表面上。
            using (GraphicsPath p = Ui.Round(r, Ui.Fp(8)))
            using (var pen = new Pen(Color.FromArgb(70, Theme.Border), 1f))
                g.DrawPath(pen, p);

            Rectangle hud = new Rectangle(r.X + Ui.Px(14), r.Y + Ui.Px(14),
                r.Width - Ui.Px(28), r.Height - Ui.Px(28));
            using (GraphicsPath p = Ui.Round(hud, Ui.Fp(6)))
            {
                Color fill = Theme.Dark
                    ? Color.FromArgb(235, 34, 36, 42)
                    : Color.FromArgb(210, 20, 22, 28);
                using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f)) g.DrawPath(pen, p);
            }

            // 左侧刻度规：只用中性发丝线，主刻度取 FPS 色，作为这块预览的签名细节。
            int sx = hud.X + Ui.Px(6);
            int sy = hud.Y + Ui.Px(10);
            int sh = hud.Height - Ui.Px(20);
            using (var pen = new Pen(Color.FromArgb(44, 255, 255, 255), 1f))
            {
                g.DrawLine(pen, sx + Ui.Px(2), sy, sx + Ui.Px(2), sy + sh);
                for (int i = 0; i <= 4; i++)
                {
                    int ty = sy + i * (sh / 4);
                    int len = i == 2 ? Ui.Px(7) : Ui.Px(4);
                    g.DrawLine(pen, sx, ty, sx + len, ty);
                }
            }
            using (var pen = new Pen(Color.FromArgb(170, colors[0]), 1f))
                g.DrawLine(pen, sx, sy + sh / 2, sx + Ui.Px(9), sy + sh / 2);

            int cx = hud.X + Ui.Px(16);
            int top = hud.Y + Ui.Px(7);
            int mid = hud.Y + Ui.Px(54);

            // 第一行：FPS / 1% Low / 帧时间
            Lbl(g, "fps", 7.5f, FontStyle.Regular,
                new Rectangle(cx, top, Ui.Px(40), Ui.Px(11)), colors[3], ContentAlignment.MiddleLeft);
            Font bigF = Mono(17f);
            Font smallF = Mono(10.5f);
            int valY = top + Ui.Px(10);
            Txt(g, "144", bigF, cx, valY, colors[0]);

            int lowX = cx + Ui.Px(58);
            Lbl(g, "1% low", 7.5f, FontStyle.Regular,
                new Rectangle(lowX, top, Ui.Px(52), Ui.Px(11)), colors[3], ContentAlignment.MiddleLeft);
            // 小号读数和大号 FPS 共用基线，避免 96 / 6.9 ms 浮在数字上方。
            int smallY = valY + bigF.Height - smallF.Height;
            Txt(g, "96", smallF, lowX, smallY, colors[1]);

            using (var pen = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
                g.DrawLine(pen, lowX + Ui.Px(40), top + Ui.Px(3), lowX + Ui.Px(40), mid - Ui.Px(6));

            int frX = lowX + Ui.Px(52);
            Lbl(g, "frame", 7.5f, FontStyle.Regular,
                new Rectangle(frX, top, Ui.Px(60), Ui.Px(11)), colors[3], ContentAlignment.MiddleLeft);
            Txt(g, "6.9 ms", smallF, frX, smallY, colors[2]);

            // 时间用氛围色，但字号压到最小，只做辅助信息
            TextRenderer.DrawText(g, "00:42:17", Mono(8f),
                new Rectangle(hud.Right - Ui.Px(78), top + Ui.Px(1), Ui.Px(64), Ui.Px(12)), colors[4],
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            using (var pen = new Pen(Color.FromArgb(28, 255, 255, 255), 1f))
                g.DrawLine(pen, hud.X + Ui.Px(12), mid, hud.Right - Ui.Px(12), mid);

            // 第二行：CPU / GPU / 过热
            int by = mid + Ui.Px(7);
            Pair(g, "cpu", "37%", cx, by, colors[5]);
            Pair(g, "gpu", "74°C", cx + Ui.Px(104), by, colors[6]);
            Pair(g, "hot", "91°C", cx + Ui.Px(196), by, colors[7]);
        }

        private static void Txt(Graphics g, string text, Font f, int x, int y, Color c)
        {
            TextRenderer.DrawText(g, text, f, new Point(x, y), c,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }

        private void Pair(Graphics g, string label, string value, int x, int y, Color c)
        {
            Lbl(g, label, 7.5f, FontStyle.Regular,
                new Rectangle(x, y, Ui.Px(26), Ui.Px(11)), colors[3], ContentAlignment.MiddleLeft);
            Txt(g, value, Mono(10.5f), x + Ui.Px(26), y - Ui.Px(1), c);
        }

        private readonly Dictionary<string, Font> monoFonts = new Dictionary<string, Font>();

        /// <summary>读数统一走等宽字体，避免帧率跳动时数字左右抖。</summary>
        private Font Mono(float pt)
        {
            string key = pt.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "|" +
                Ui.S.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            Font f;
            if (monoFonts.TryGetValue(key, out f)) return f;
            float px = pt * Ui.S * (96f / 72f);
            try { f = new Font("Consolas", px, FontStyle.Regular, GraphicsUnit.Pixel); }
            catch
            {
                try { f = new Font(FontFamily.GenericMonospace, px, FontStyle.Regular, GraphicsUnit.Pixel); }
                catch { return Theme.F(pt, FontStyle.Regular); }
            }
            monoFonts[key] = f;
            return f;
        }

        private void PaintRoles(Graphics g)
        {
            for (int i = 0; i < 8; i++)
            {
                Rectangle r = roleRects[i];
                bool on = i == sel;
                using (GraphicsPath p = Ui.Round(r, Ui.Fp(8)))
                {
                    using (var b = new SolidBrush(on || i == hoverRole ? Theme.CardAlt : Theme.Card)) g.FillPath(b, p);
                    using (var pen = new Pen(on ? Theme.Accent : Theme.Border, on ? Ui.Fp(1.6f) : 1f)) g.DrawPath(pen, p);
                }
                int d = Ui.Px(18);
                Rectangle sw = new Rectangle(r.X + Ui.Px(12), r.Y + (r.Height - d) / 2, d, d);
                using (var b = new SolidBrush(colors[i])) g.FillEllipse(b, sw);
                using (var pen = new Pen(Color.FromArgb(70, 128, 128, 128), 1f)) g.DrawEllipse(pen, sw);

                Rectangle nr = new Rectangle(sw.Right + Ui.Px(10), r.Y, r.Width - d - Ui.Px(110), r.Height);
                Lbl(g, I18n.T(RoleKeys[i]), 9.3f, on ? FontStyle.Bold : FontStyle.Regular, nr, Theme.Text, ContentAlignment.MiddleLeft);

                Rectangle hr = new Rectangle(r.Right - Ui.Px(86), r.Y, Ui.Px(74), r.Height);
                Lbl(g, OverlayPalette.Hex(colors[i]).ToUpperInvariant(), 8f, FontStyle.Regular, hr, Theme.Sub, ContentAlignment.MiddleRight);
            }
        }

        private void PaintQuick(Graphics g)
        {
            string cur = OverlayPalette.Hex(colors[sel]);
            for (int i = 0; i < 12; i++)
            {
                Rectangle r = quickRects[i];
                bool on = string.Equals(Quick[i], cur, StringComparison.OrdinalIgnoreCase);
                using (GraphicsPath p = Ui.Round(r, Ui.Fp(7)))
                {
                    using (var b = new SolidBrush(FromHex(Quick[i], Color.Gray))) g.FillPath(b, p);
                    using (var pen = new Pen(on ? Theme.Accent : (i == hoverQuick ? Theme.Text : Theme.Border), on ? Ui.Fp(2.2f) : 1f))
                        g.DrawPath(pen, p);
                }
            }
        }

        private void EnsureSv()
        {
            if (svBmp != null && Math.Abs(svBmpHue - hue) < 0.01f) return;
            if (svBmp == null) svBmp = new Bitmap(96, 64, PixelFormat.Format24bppRgb);
            for (int y = 0; y < svBmp.Height; y++)
                for (int x = 0; x < svBmp.Width; x++)
                    svBmp.SetPixel(x, y, HsvToRgb(hue, x / (float)(svBmp.Width - 1), 1f - y / (float)(svBmp.Height - 1)));
            svBmpHue = hue;
        }

        private void PaintPicker(Graphics g)
        {
            EnsureSv();
            GraphicsState gs = g.Save();
            using (GraphicsPath p = Ui.Round(svR, Ui.Fp(8)))
            {
                g.SetClip(p, CombineMode.Intersect);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(svBmp, svR);
                g.Restore(gs);
                using (var pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, p);
            }
            // SV 光标
            int cx = svR.X + (int)(sat * svR.Width);
            int cy = svR.Y + (int)((1f - val) * svR.Height);
            int cr = Ui.Px(7);
            using (var pen = new Pen(Color.Black, Ui.Fp(3f))) g.DrawEllipse(pen, cx - cr, cy - cr, cr * 2, cr * 2);
            using (var pen = new Pen(Color.White, Ui.Fp(1.6f))) g.DrawEllipse(pen, cx - cr, cy - cr, cr * 2, cr * 2);

            // 色相条
            using (GraphicsPath p = Ui.Round(hueR, Ui.Fp(8)))
            {
                using (var br = new LinearGradientBrush(hueR, Color.Red, Color.Red, 90f))
                {
                    var cb = new ColorBlend(7);
                    cb.Colors = new[] { Color.FromArgb(255, 0, 0), Color.FromArgb(255, 255, 0), Color.FromArgb(0, 255, 0),
                        Color.FromArgb(0, 255, 255), Color.FromArgb(0, 0, 255), Color.FromArgb(255, 0, 255), Color.FromArgb(255, 0, 0) };
                    cb.Positions = new[] { 0f, 1f / 6f, 2f / 6f, 3f / 6f, 4f / 6f, 5f / 6f, 1f };
                    br.InterpolationColors = cb;
                    g.FillPath(br, p);
                }
                using (var pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, p);
            }
            int hy = hueR.Y + (int)(hue / 360f * hueR.Height);
            Rectangle knob = new Rectangle(hueR.X - Ui.Px(3), hy - Ui.Px(4), hueR.Width + Ui.Px(6), Ui.Px(8));
            using (GraphicsPath p = Ui.Round(knob, Ui.Fp(4)))
            {
                using (var b = new SolidBrush(Color.White)) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(160, 0, 0, 0), 1f)) g.DrawPath(pen, p);
            }
        }
    }
}
