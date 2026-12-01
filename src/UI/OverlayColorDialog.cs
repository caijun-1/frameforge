using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using FrameForge.Sys;

namespace FrameForge.UI
{
    /// <summary>
    /// 叠加层自定义配色：八个角色各一个色块，改完写回 Settings。
    /// 自绘 HUD、RTSS 文字和设置页预览都读同一套角色色，所以这里改一处即可全生效。
    /// </summary>
    public sealed class OverlayColorDialog : Form
    {
        private sealed class Swatch : Control
        {
            public Color Fill = Color.White;
            private bool hover;

            public Swatch()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint, true);
                Cursor = Cursors.Hand;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                using (GraphicsPath p = Ui.Round(r, Ui.Fp(6)))
                {
                    using (var b = new SolidBrush(Fill)) g.FillPath(b, p);
                    using (var pen = new Pen(hover ? Theme.Accent : Theme.Border, Ui.Fp(1.2f)))
                        g.DrawPath(pen, p);
                }
            }

            protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        }

        private static readonly string[] RoleKeys =
        {
            "ov.color.fps", "ov.color.low", "ov.color.frame", "ov.color.label",
            "ov.color.ambient", "ov.color.value", "ov.color.warn", "ov.color.hot"
        };

        private readonly Settings st;
        private readonly Color[] colors = new Color[8];
        private readonly Swatch[] swatches = new Swatch[8];
        private readonly TextBox[] hexBoxes = new TextBox[8];
        private ComboBox presets;
        private bool loadingPresets;
        private string activeName = "";

        public OverlayColorDialog(Settings settings)
        {
            st = settings;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Theme.Card;
            DoubleBuffered = true;
            KeyPreview = true;

            float s = Ui.S;
            ClientSize = new Size((int)(600 * s), (int)(640 * s));

            int pad = Ui.Px(28);
            // 优先恢复“上次套用的预设”；没有就沿用当前自定义色。
            OverlaySkin skin = OverlayPalette.Custom(settings);
            colors[0] = skin.Fps;
            colors[1] = skin.Low;
            colors[2] = skin.Frame;
            colors[3] = skin.Label;
            colors[4] = skin.Ambient;
            colors[5] = skin.Value;
            colors[6] = skin.Warn;
            colors[7] = skin.Hot;
            activeName = settings.OvPresetActive ?? "";
            if (activeName.Length > 0 && !LoadPresetColors(activeName)) activeName = "";

            BuildPresetRow(pad);

            int rowY = Ui.Px(206);
            int pitch = Ui.Px(40);
            for (int i = 0; i < 8; i++)
            {
                var lbl = new TextLabel();
                lbl.Size = 9.5f;
                lbl.ForeColor = Theme.Text;
                lbl.Text = I18n.T(RoleKeys[i]);
                lbl.Cursor = Cursors.Hand;
                lbl.SetBounds(pad, rowY + pitch * i + Ui.Px(4), Ui.Px(188), Ui.Px(22));
                int index = i;
                lbl.MouseUp += delegate { Pick(index); };
                Controls.Add(lbl);

                var sw = new Swatch();
                sw.Fill = colors[i];
                sw.SetBounds(pad + Ui.Px(196), rowY + pitch * i, Ui.Px(76), Ui.Px(28));
                sw.MouseUp += delegate { Pick(index); };
                Controls.Add(sw);
                swatches[i] = sw;

                var hex = new TextBox();
                hex.BorderStyle = BorderStyle.None;
                hex.BackColor = Theme.CardAlt;
                hex.ForeColor = Theme.Text;
                hex.Font = Theme.F(9f, FontStyle.Regular);
                hex.MaxLength = 7;
                hex.Text = OverlayPalette.Hex(colors[i]);
                hex.SetBounds(pad + Ui.Px(284), rowY + pitch * i + Ui.Px(7), Ui.Px(104), Ui.Px(20));
                hex.TextChanged += delegate
                {
                    if (!IsHex(hex.Text)) return;
                    colors[index] = FromHex(hex.Text, colors[index]);
                    MarkCustom();
                    swatches[index].Fill = colors[index];
                    swatches[index].Invalidate();
                    Invalidate();
                };
                hex.Leave += delegate
                {
                    if (!IsHex(hex.Text)) hex.Text = OverlayPalette.Hex(colors[index]);
                };
                Controls.Add(hex);
                hexBoxes[i] = hex;
            }

            int bh = Ui.Px(36);
            int bottom = ClientSize.Height - pad - bh;

            var btnReset = new FlatButton();
            btnReset.Primary = false;
            btnReset.FontPt = 9.5f;
            btnReset.Text = I18n.T("ov.colors.reset");
            btnReset.Click += delegate { ResetToCinnabar(); };
            btnReset.SetBounds(pad, bottom, Ui.Px(132), bh);
            Controls.Add(btnReset);

            var btnCancel = new FlatButton();
            btnCancel.Primary = false;
            btnCancel.FontPt = 9.5f;
            btnCancel.Text = I18n.T("dialog.cancel");
            btnCancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            btnCancel.SetBounds(ClientSize.Width - pad - Ui.Px(200), bottom, Ui.Px(92), bh);
            Controls.Add(btnCancel);

            var btnOk = new FlatButton();
            btnOk.Primary = true;
            btnOk.FontPt = 9.5f;
            btnOk.Text = I18n.T("dialog.ok");
            btnOk.Click += delegate
            {
                Apply();
                DialogResult = DialogResult.OK;
                Close();
            };
            btnOk.SetBounds(ClientSize.Width - pad - Ui.Px(96), bottom, Ui.Px(96), bh);
            Controls.Add(btnOk);

            MouseDown += OnDrag;
            KeyDown += delegate(object o, KeyEventArgs k)
            {
                if (k.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };

            ReloadPresets(activeName);
        }

        // ---------------- 预设 ----------------

        private void BuildPresetRow(int pad)
        {
            var title = new TextLabel();
            title.Size = 9.5f;
            title.ForeColor = Theme.Text;
            title.Text = I18n.T("ov.preset");
            title.SetBounds(pad, Ui.Px(156), Ui.Px(56), Ui.Px(22));
            Controls.Add(title);

            presets = new ComboBox();
            presets.DropDownStyle = ComboBoxStyle.DropDownList;
            presets.FlatStyle = FlatStyle.Flat;
            presets.BackColor = Theme.CardAlt;
            presets.ForeColor = Theme.Text;
            presets.Font = Theme.F(9.5f, FontStyle.Regular);
            presets.DrawMode = DrawMode.OwnerDrawFixed;
            presets.ItemHeight = Ui.Px(24);
            presets.SetBounds(pad + Ui.Px(60), Ui.Px(152), Ui.Px(196), Ui.Px(28));
            // 系统默认的蓝底白字和卡片完全不搭，自己画选中态。
            presets.DrawItem += delegate(object o, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var b = new SolidBrush(selected ? Theme.Accent : Theme.CardAlt))
                    e.Graphics.FillRectangle(b, e.Bounds);
                Rectangle r = new Rectangle(e.Bounds.X + Ui.Px(8), e.Bounds.Y,
                    e.Bounds.Width - Ui.Px(10), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, presets.Items[e.Index].ToString(),
                    Theme.F(9.5f, FontStyle.Regular), r, selected ? Color.White : Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            presets.SelectedIndexChanged += delegate
            {
                if (loadingPresets) return;
                ApplySelectedPreset();
            };
            Controls.Add(presets);

            var btnSave = new FlatButton();
            btnSave.Primary = false;
            btnSave.FontPt = 8.5f;
            btnSave.Text = I18n.T("ov.preset.save");
            btnSave.Click += delegate { SavePreset(); };
            btnSave.SetBounds(pad + Ui.Px(264), Ui.Px(152), Ui.Px(96), Ui.Px(28));
            Controls.Add(btnSave);

            var btnDel = new FlatButton();
            btnDel.Primary = false;
            btnDel.FontPt = 8.5f;
            btnDel.Text = I18n.T("ov.preset.del");
            btnDel.Click += delegate { DeletePreset(); };
            btnDel.SetBounds(pad + Ui.Px(368), Ui.Px(152), Ui.Px(72), Ui.Px(28));
            Controls.Add(btnDel);
        }

        private void ReloadPresets(string select)
        {
            List<string[]> list = ParsePresets(st.OvPresets);
            loadingPresets = true;
            presets.Items.Clear();
            for (int i = 0; i < list.Count; i++) presets.Items.Add(list[i][0]);
            presets.SelectedIndex = -1;
            if (select.Length > 0)
            {
                for (int i = 0; i < presets.Items.Count; i++)
                {
                    if (string.Equals((string)presets.Items[i], select, StringComparison.Ordinal))
                    {
                        presets.SelectedIndex = i;
                        break;
                    }
                }
            }
            loadingPresets = false;
        }

        private void ApplySelectedPreset()
        {
            List<string[]> list = ParsePresets(st.OvPresets);
            int i = presets.SelectedIndex;
            if (i < 0 || i >= list.Count) return;
            for (int c = 0; c < 8; c++) colors[c] = FromHex(list[i][c + 1], colors[c]);
            activeName = list[i][0];
            // 选中即生效并落盘，避免“保存了预设，重开却不是它”。
            WriteColors();
            st.OvPresetActive = activeName;
            try { st.Save(); } catch (Exception) { }
            RefreshSwatches();
        }

        private bool LoadPresetColors(string name)
        {
            List<string[]> list = ParsePresets(st.OvPresets);
            for (int i = 0; i < list.Count; i++)
            {
                if (!string.Equals(list[i][0], name, StringComparison.OrdinalIgnoreCase)) continue;
                for (int c = 0; c < 8; c++) colors[c] = FromHex(list[i][c + 1], colors[c]);
                activeName = list[i][0];
                return true;
            }
            return false;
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
                if (string.Equals(list[i][0], name, StringComparison.OrdinalIgnoreCase))
                {
                    list[i] = rec;
                    replaced = true;
                    break;
                }
            }
            if (!replaced) list.Add(rec);

            st.OvPresets = JoinPresets(list);
            activeName = name;
            WriteColors();
            st.OvPresetActive = name;
            try { st.Save(); } catch (Exception) { }
            ReloadPresets(name);
            RefreshSwatches();
        }

        private void DeletePreset()
        {
            int i = presets.SelectedIndex;
            if (i < 0) return;
            string name = (string)presets.Items[i];
            List<string[]> list = ParsePresets(st.OvPresets);
            for (int k = list.Count - 1; k >= 0; k--)
                if (string.Equals(list[k][0], name, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(k);
            st.OvPresets = JoinPresets(list);
            if (string.Equals(activeName, name, StringComparison.OrdinalIgnoreCase)) activeName = "";
            st.OvPresetActive = activeName;
            try { st.Save(); } catch (Exception) { }
            ReloadPresets("");
            Invalidate();
        }

        private static string CleanName(string s)
        {
            if (s == null) return "";
            s = s.Replace("|", " ").Replace(";", " ").Trim();
            if (s.Length > 24) s = s.Substring(0, 24);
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

        private static bool IsHex(string s)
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

        private static Color FromHex(string hex, Color fallback)
        {
            if (!IsHex(hex)) return fallback;
            try
            {
                int v = int.Parse(hex.Substring(1), System.Globalization.NumberStyles.HexNumber);
                return Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
            }
            catch (Exception) { return fallback; }
        }

        // ---------------- 颜色编辑 ----------------

        private void Pick(int i)
        {
            using (var cd = new ColorDialog())
            {
                cd.FullOpen = true;
                cd.Color = colors[i];
                if (cd.ShowDialog(this) != DialogResult.OK) return;
                colors[i] = cd.Color;
                MarkCustom();
                RefreshSwatches();
            }
        }

        private void ResetToCinnabar()
        {
            OverlaySkin s = OverlayPalette.For("cinnabar");
            colors[0] = s.Fps; colors[1] = s.Low; colors[2] = s.Frame; colors[3] = s.Label;
            colors[4] = s.Ambient; colors[5] = s.Value; colors[6] = s.Warn; colors[7] = s.Hot;
            MarkCustom();
            RefreshSwatches();
        }

        /// <summary>手动改色后脱离预设，下拉框回到“无预设”状态。</summary>
        private void MarkCustom()
        {
            activeName = "";
            if (presets != null && presets.SelectedIndex >= 0)
            {
                loadingPresets = true;
                presets.SelectedIndex = -1;
                loadingPresets = false;
            }
        }

        private void RefreshSwatches()
        {
            for (int i = 0; i < 8; i++)
            {
                swatches[i].Fill = colors[i];
                swatches[i].Invalidate();
                if (hexBoxes[i] != null && !hexBoxes[i].Focused)
                    hexBoxes[i].Text = OverlayPalette.Hex(colors[i]);
            }
            Invalidate();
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

        private void Apply()
        {
            WriteColors();
            st.OvPresetActive = activeName;
            st.OvCustomReady = true;
        }

        private void OnDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Native.ReleaseCapture();
            Native.SendMessage(Handle, 0x00A1, (IntPtr)2, IntPtr.Zero);
        }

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

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (GraphicsPath p = Ui.Round(new RectangleF(0, 0, Width - 1, Height - 1), Ui.Fp(8)))
            using (Pen pen = new Pen(Theme.Border, 1f))
                g.DrawPath(pen, p);

            int pad = Ui.Px(28);
            TextRenderer.DrawText(g, I18n.T("ov.colors.title"), Theme.F(15f, FontStyle.Bold),
                new Rectangle(pad, Ui.Px(24), Width - pad * 2, Ui.Px(30)), Theme.Text,
                Ui.Flags(ContentAlignment.MiddleLeft, false) | TextFormatFlags.EndEllipsis);

            TextRenderer.DrawText(g, I18n.T("ov.colors.hint"), Theme.F(9f, FontStyle.Regular),
                new Rectangle(pad, Ui.Px(58), Width - pad * 2, Ui.Px(22)), Theme.Sub,
                Ui.Flags(ContentAlignment.MiddleLeft, false) | TextFormatFlags.EndEllipsis);

            PaintPreview(g, pad);
        }

        /// <summary>实时预览:字母取 Label 色，数字分别取 FPS / Value / 温度色。</summary>
        private void PaintPreview(Graphics g, int pad)
        {
            Rectangle box = new Rectangle(pad, Ui.Px(86), Width - pad * 2, Ui.Px(50));
            using (GraphicsPath p = Ui.Round(box, Ui.Fp(8)))
            {
                using (var b = new SolidBrush(Theme.CardAlt)) g.FillPath(b, p);
                using (var pen = new Pen(Theme.Border, 1f)) g.DrawPath(pen, p);
            }

            Font f = Theme.F(11.5f, FontStyle.Bold);
            int y = box.Y + (box.Height - TextRenderer.MeasureText("144", f).Height) / 2;
            float x = box.X + Ui.Px(18);
            x = Seg(g, "144", f, x, y, colors[0]);
            x = Seg(g, " FPS   ", f, x, y, colors[3]);
            x = Seg(g, "37%", f, x, y, colors[5]);
            x = Seg(g, " CPU   ", f, x, y, colors[3]);
            x = Seg(g, "62°C", f, x, y, colors[6]);
        }

        private static float Seg(Graphics g, string text, Font f, float x, int y, Color c)
        {
            TextRenderer.DrawText(g, text, f, new Point((int)x, y), c,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return x + TextRenderer.MeasureText(g, text, f, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding).Width;
        }
    }
}
