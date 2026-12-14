using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LeftUsbGuard
{
    public static class Theme
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        // Cohesive dark slate palette
        public static readonly Color BgApp = Color.FromArgb(15, 18, 25);
        public static readonly Color BgCard = Color.FromArgb(24, 29, 40);
        public static readonly Color BgSurface = Color.FromArgb(19, 23, 33);
        public static readonly Color BgSurfaceAlt = Color.FromArgb(23, 28, 39);
        public static readonly Color BgHeader = Color.FromArgb(30, 36, 50);
        public static readonly Color BgInput = Color.FromArgb(30, 36, 48);
        public static readonly Color BorderSubtle = Color.FromArgb(46, 56, 74);

        public static readonly Color BgBannerHealthy = Color.FromArgb(17, 42, 34);
        public static readonly Color BgBannerWarning = Color.FromArgb(52, 40, 17);
        public static readonly Color BgBannerCritical = Color.FromArgb(58, 22, 27);
        public static readonly Color BgBannerNeutral = Color.FromArgb(26, 33, 48);

        public static readonly Color FgPrimary = Color.FromArgb(238, 242, 248);
        public static readonly Color FgSecondary = Color.FromArgb(203, 213, 225);
        public static readonly Color FgMuted = Color.FromArgb(148, 163, 184);

        public static readonly Color AccentGreen = Color.FromArgb(74, 222, 128);
        public static readonly Color AccentAmber = Color.FromArgb(251, 191, 36);
        public static readonly Color AccentRed = Color.FromArgb(248, 113, 113);
        public static readonly Color AccentBlue = Color.FromArgb(96, 165, 250);
        public static readonly Color AccentTeal = Color.FromArgb(45, 212, 191);

        public static readonly Color BtnPrimary = Color.FromArgb(37, 99, 235);
        public static readonly Color BtnTeal = Color.FromArgb(15, 118, 110);
        public static readonly Color BtnSecondary = Color.FromArgb(46, 58, 76);
        public static readonly Color BtnDanger = Color.FromArgb(153, 27, 27);

        // Shared reusable fonts (prevents GDI handle leaks across controls)
        public static readonly Font FontBody = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Regular);
        public static readonly Font FontBodyBold = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold);
        public static readonly Font FontSmall = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
        public static readonly Font FontSubtitle = new Font("Microsoft YaHei UI", 10.25f, FontStyle.Bold);
        public static readonly Font FontTitle = new Font("Microsoft YaHei UI", 12.25f, FontStyle.Bold);
        public static readonly Font FontMetric = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
        public static readonly Font FontMono = new Font("Consolas", 9.0f, FontStyle.Regular);

        public static void ApplyDarkTitleBarOnHandle(Form form)
        {
            if (form == null) return;
            form.HandleCreated += (s, e) => NativeUsb.EnableDarkTitleBar(form.Handle);
            if (form.IsHandleCreated) NativeUsb.EnableDarkTitleBar(form.Handle);
        }

        public static void ApplyHighDpiScale(Form form)
        {
            if (form == null) return;

            // .NET Framework WinForms updates AutoScaleDimensions at handle creation but, for these
            // code-built top-level forms, does not scale the window/control bounds at startup. Scale once
            // explicitly after all controls exist. Point-based fonts already render at the monitor DPI,
            // so Scale (unlike increasing font sizes) keeps text crisp without double-scaling it.
            float scale = 1f;
            bool haveScale = false;
            try
            {
                uint dpi = GetDpiForSystem();
                if (dpi >= 96 && dpi <= 960)
                {
                    scale = dpi / 96f;
                    haveScale = true;
                }
            }
            catch { }

            if (!haveScale)
            {
                try
                {
                    using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                        scale = g.DpiX / 96f;
                }
                catch { }
            }

            if (scale > 1.001f)
            {
                form.Scale(new SizeF(scale, scale));
                ScaleListViewColumns(form, scale);
            }
        }

        private static void ScaleListViewColumns(Control root, float scale)
        {
            var list = root as ListView;
            if (list != null && list.Columns.Count > 0)
            {
                foreach (ColumnHeader column in list.Columns)
                {
                    column.Width = (int)Math.Round(column.Width * scale);
                }
            }

            foreach (Control child in root.Controls)
                ScaleListViewColumns(child, scale);
        }

        public static Button CreateButton(string text, Color backColor, int minWidth = 96, int height = 32)
        {
            var btn = new Button
            {
                Text = text,
                // Fixed design size avoids AutoSize re-expanding buttons after the form is scaled for DPI.
                // All call sites pass generous widths for the Chinese captions, and the size is scaled with
                // the rest of the form by ApplyHighDpiScale.
                AutoSize = false,
                Size = new Size(minWidth, height),
                MinimumSize = new Size(minWidth, height),
                Padding = new Padding(10, 4, 10, 4),
                Margin = new Padding(0, 0, 8, 4),
                FlatStyle = FlatStyle.Flat,
                BackColor = backColor,
                ForeColor = Color.White,
                Font = FontBody,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = ControlPaint.Light(backColor, 0.15f);
            btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(backColor, 0.12f);
            btn.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(backColor, 0.12f);
            return btn;
        }

        public static Icon CreateStatusIcon(Color accentColor)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                using (var bgBrush = new SolidBrush(Color.FromArgb(20, 26, 38)))
                using (var borderPen = new Pen(accentColor, 2.4f))
                {
                    g.FillEllipse(bgBrush, 2, 2, 28, 28);
                    g.DrawEllipse(borderPen, 2, 2, 28, 28);
                }

                // Inner glowing status core
                using (var glowBrush = new SolidBrush(Color.FromArgb(65, accentColor)))
                using (var dotBrush = new SolidBrush(accentColor))
                {
                    g.FillEllipse(glowBrush, 6, 6, 20, 20);
                    g.FillEllipse(dotBrush, 10, 10, 12, 12);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }

    /// <summary>
    /// Flicker-free, dark-themed owner-drawn ListView with crisp column headers and clean row selection.
    /// </summary>
    public class DarkListView : ListView
    {
        public DarkListView()
        {
            DoubleBuffered = true;
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            GridLines = false;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.BgSurface;
            ForeColor = Theme.FgPrimary;
            Font = Theme.FontBody;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;

            DrawColumnHeader += OnDrawColumnHeader;
            DrawItem += OnDrawItem;
            DrawSubItem += OnDrawSubItem;
        }

        private void OnDrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var bg = new SolidBrush(Theme.BgHeader))
            using (var border = new Pen(Theme.BorderSubtle))
            {
                e.Graphics.FillRectangle(bg, e.Bounds);
                e.Graphics.DrawLine(border, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                e.Graphics.DrawLine(border, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
            }

            Rectangle textRect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                e.Header.Text,
                Theme.FontSmall,
                textRect,
                Theme.FgMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private void OnDrawItem(object sender, DrawListViewItemEventArgs e)
        {
            // Handled per sub-item for clean full-row highlight
        }

        private void OnDrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            bool selected = e.Item.Selected;
            Color bgColor = selected
                ? Color.FromArgb(40, 58, 86)
                : (e.ItemIndex % 2 == 0 ? Theme.BgSurface : Theme.BgSurfaceAlt);

            using (var bg = new SolidBrush(bgColor))
            {
                e.Graphics.FillRectangle(bg, e.Bounds);
            }

            Color fgColor = e.SubItem.ForeColor;
            if (fgColor.IsEmpty || fgColor == Color.Empty)
                fgColor = e.Item.ForeColor;
            if (selected && fgColor == Theme.FgSecondary)
                fgColor = Theme.FgPrimary;

            Rectangle textRect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 12), e.Bounds.Height);
            Font f = (e.ColumnIndex == 1) ? Theme.FontBodyBold : Theme.FontBody;
            TextRenderer.DrawText(
                e.Graphics,
                e.SubItem.Text,
                f,
                textRect,
                fgColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
