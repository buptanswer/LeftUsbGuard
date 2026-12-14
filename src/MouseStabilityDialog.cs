using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LeftUsbGuard
{
    /// <summary>
    /// Foreground-only Raw Input mouse polling stability analyzer with live interval oscilloscope.
    /// Does NOT install global hooks (100% anti-cheat safe) and uses microsecond-precision timestamps
    /// (supports 125Hz ~ 8000Hz esports mice).
    /// </summary>
    public class MouseStabilityDialog : Form
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIDEV_REMOVE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        private readonly Label _lblRate;
        private readonly Label _lblStats;
        private readonly Label _lblStalls;
        private readonly Label _lblStatus;
        private readonly IntervalGraphPanel _graphPanel;
        private readonly Timer _uiTimer;

        private readonly double _ticksToMs = 1000.0 / Stopwatch.Frequency;
        private long _lastMoveTicks = -1;
        private readonly Queue<double> _recentTimestampsMs = new Queue<double>();
        private readonly List<double> _gapHistoryMs = new List<double>();
        private readonly Queue<double> _graphSamplesMs = new Queue<double>();
        private IntPtr _lockedDevice = IntPtr.Zero;

        private double _maxGapMs = 0;
        private double _sumGapMs = 0;
        private int _gapCount = 0;
        private int _stallOver25Ms = 0;
        private int _stallOver60Ms = 0;
        private int _totalPackets = 0;
        private int _peakHz = 0;

        public MouseStabilityDialog()
        {
            Text = "电竞鼠标回报率与微卡顿实时自测（前台安全模式）";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Size = new Size(640, 480);
            MinimumSize = new Size(580, 430);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgApp;
            ForeColor = Theme.FgPrimary;
            Font = Theme.FontBody;
            Theme.ApplyDarkTitleBarOnHandle(this);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16),
                BackColor = Theme.BgApp
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Hint & anti-cheat note
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Live metrics card
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Oscilloscope canvas
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Status & buttons

            // 1. Header hint
            var lblHint = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ForeColor = Theme.FgMuted,
                Text = "请在下方示波区持续匀速画圈移动鼠标 5~10 秒（仅前台 Raw Input 采样、自动锁定首个移动设备、不注册全局钩子、支持最高 8000Hz，对腾讯 ACE / EAC / Vanguard 等反作弊 100% 友好；点「清零重测」可重新选择设备）：",
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(lblHint, 0, 0);

            // 2. Metrics Card
            var metricsCard = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Theme.BgCard,
                Padding = new Padding(14, 10, 14, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            metricsCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _lblRate = new Label
            {
                AutoSize = true,
                Text = "实时回报率：-- Hz   |   峰值：-- Hz   （已采样 0 包）",
                Font = Theme.FontMetric,
                ForeColor = Theme.AccentGreen,
                Margin = new Padding(0, 0, 0, 4)
            };
            _lblStats = new Label
            {
                AutoSize = true,
                Text = "帧间隔：平均 -- ms  |  P99 -- ms  |  最大 -- ms（1000Hz 稳定画圈一般 ≤ 4 ms）",
                ForeColor = Theme.FgSecondary,
                Margin = new Padding(0, 0, 0, 3)
            };
            _lblStalls = new Label
            {
                AutoSize = true,
                Text = "微卡顿 (>25ms)：0 次    |    明显掉帧/疑瞬断 (>60ms)：0 次",
                ForeColor = Theme.FgMuted,
                Margin = new Padding(0)
            };

            metricsCard.Controls.Add(_lblRate, 0, 0);
            metricsCard.Controls.Add(_lblStats, 0, 1);
            metricsCard.Controls.Add(_lblStalls, 0, 2);
            root.Controls.Add(metricsCard, 0, 1);

            // 3. Oscilloscope Canvas
            _graphPanel = new IntervalGraphPanel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(_graphPanel, 0, 2);

            // 4. Footer: Status + Buttons
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblStatus = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Text = "等待鼠标在窗口内移动采样（停手超过 0.35 秒不会误判为卡顿）...",
                ForeColor = Theme.FgMuted,
                Margin = new Padding(0, 6, 12, 0)
            };

            var btnPanel = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0)
            };
            var btnReset = Theme.CreateButton("清零重测", Theme.BtnSecondary, 96, 32);
            btnReset.Click += (s, e) => ResetStats();

            var btnClose = Theme.CreateButton("关闭", Theme.BtnPrimary, 84, 32);
            btnClose.Margin = new Padding(0);
            btnClose.Click += (s, e) => Close();

            btnPanel.Controls.Add(btnReset);
            btnPanel.Controls.Add(btnClose);

            footer.Controls.Add(_lblStatus, 0, 0);
            footer.Controls.Add(btnPanel, 1, 0);
            root.Controls.Add(footer, 0, 3);

            Controls.Add(root);

            _uiTimer = new Timer { Interval = 100 };
            _uiTimer.Tick += (s, e) => UpdateUi();
            _uiTimer.Start();

            Theme.ApplyHighDpiScale(this);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var rid = new RAWINPUTDEVICE[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = 0x01, // Generic Desktop
                    usUsage = 0x02,     // Mouse
                    dwFlags = 0,        // Foreground-only! Zero global background hook.
                    hwndTarget = Handle
                }
            };
            RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try
            {
                var rid = new RAWINPUTDEVICE[]
                {
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = 0x01,
                        usUsage = 0x02,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    }
                };
                RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
            }
            catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
                ProcessRawMouse(m.LParam);
            base.WndProc(ref m);
        }

        private void ProcessRawMouse(IntPtr hRawInput)
        {
            if (Form.ActiveForm != this) return;

            uint size = 0;
            uint hdrSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, hdrSize);
            if (size < hdrSize + 20 || size > 512) return;

            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(hRawInput, RID_INPUT, buf, ref size, hdrSize) == size)
                {
                    var hdr = (RAWINPUTHEADER)Marshal.PtrToStructure(buf, typeof(RAWINPUTHEADER));
                    if (hdr.dwType != RIM_TYPEMOUSE) return;

                    // Filter motion-only packets (ignore clicks/scroll-wheel with zero delta)
                    int lLastX = Marshal.ReadInt32(buf, (int)hdrSize + 12);
                    int lLastY = Marshal.ReadInt32(buf, (int)hdrSize + 16);
                    if (lLastX == 0 && lLastY == 0) return;

                    // Keep touchpad and other mice from mixing into the same sample stream.
                    if (hdr.hDevice != IntPtr.Zero)
                    {
                        if (_lockedDevice == IntPtr.Zero) _lockedDevice = hdr.hDevice;
                        else if (_lockedDevice != hdr.hDevice) return;
                    }

                    long nowTicks = Stopwatch.GetTimestamp();
                    double nowMs = nowTicks * _ticksToMs;

                    if (_lastMoveTicks >= 0)
                    {
                        double gapMs = (nowTicks - _lastMoveTicks) * _ticksToMs;
                        // Ignore intentional hand pauses > 350ms
                        if (gapMs > 0 && gapMs <= 350.0)
                        {
                            if (gapMs > _maxGapMs) _maxGapMs = gapMs;
                            _sumGapMs += gapMs;
                            _gapCount++;
                            if (gapMs > 60.0) _stallOver60Ms++;
                            else if (gapMs > 25.0) _stallOver25Ms++;

                            _gapHistoryMs.Add(gapMs);
                            if (_gapHistoryMs.Count > 4000)
                                _gapHistoryMs.RemoveRange(0, _gapHistoryMs.Count - 2000);

                            _graphSamplesMs.Enqueue(gapMs);
                            while (_graphSamplesMs.Count > 240)
                                _graphSamplesMs.Dequeue();
                        }
                    }

                    _lastMoveTicks = nowTicks;
                    _totalPackets++;
                    _recentTimestampsMs.Enqueue(nowMs);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private void UpdateUi()
        {
            double nowMs = Stopwatch.GetTimestamp() * _ticksToMs;
            while (_recentTimestampsMs.Count > 0 && (nowMs - _recentTimestampsMs.Peek()) > 1000.0)
                _recentTimestampsMs.Dequeue();

            int hz = _recentTimestampsMs.Count;
            if (hz > _peakHz) _peakHz = hz;

            double avgGap = _gapCount > 0 ? (_sumGapMs / _gapCount) : 0;
            double p99Gap = ComputePercentile(_gapHistoryMs, 0.99);

            _lblRate.Text = string.Format("实时回报率：{0} Hz   |   峰值：{1} Hz   （已采样 {2} 包）", hz, _peakHz, _totalPackets);
            _lblStats.Text = _gapCount > 0
                ? string.Format("帧间隔：平均 {0:F2} ms  |  P99 {1:F2} ms  |  最大 {2:F2} ms", avgGap, p99Gap, _maxGapMs)
                : "帧间隔：平均 -- ms  |  P99 -- ms  |  最大 -- ms（1000Hz 稳定画圈一般 ≤ 4 ms）";

            _lblStalls.Text = string.Format("微卡顿 (>25ms)：{0} 次    |    明显掉帧/疑瞬断 (>60ms)：{1} 次", _stallOver25Ms, _stallOver60Ms);
            _lblStalls.ForeColor = _stallOver60Ms > 0 ? Theme.AccentRed : (_stallOver25Ms > 0 ? Theme.AccentAmber : Theme.FgMuted);

            if (_totalPackets < 60)
            {
                _lblStatus.Text = "请持续匀速画圈移动鼠标进行采样（停手超过 0.35 秒不会误计为卡顿）...";
                _lblStatus.ForeColor = Theme.FgMuted;
            }
            else if (_stallOver60Ms > 0)
            {
                _lblStatus.Text = "⚠ 检测到明显断流卡顿 (>60ms)！若未停手，请检查主窗口日志或换插其他 USB 口对比测试。";
                _lblStatus.ForeColor = Theme.AccentRed;
            }
            else if (_stallOver25Ms > 2)
            {
                _lblStatus.Text = "🟡 检测到少量微卡顿 (>25ms)，可能是 2.4G 无线干扰或端口偶发丢包，建议切换端口对比。";
                _lblStatus.ForeColor = Theme.AccentAmber;
            }
            else
            {
                _lblStatus.Text = "✅ 鼠标上报曲线平滑稳定，未检测到异常断流或明显丢帧！";
                _lblStatus.ForeColor = Theme.AccentGreen;
            }

            _graphPanel.SetSamples(_graphSamplesMs.ToArray());
        }

        private static double ComputePercentile(List<double> values, double percentile)
        {
            if (values == null || values.Count == 0) return 0;
            double[] copy = values.ToArray();
            Array.Sort(copy);
            int idx = (int)Math.Ceiling(percentile * copy.Length) - 1;
            if (idx < 0) idx = 0;
            if (idx >= copy.Length) idx = copy.Length - 1;
            return copy[idx];
        }

        private void ResetStats()
        {
            _lastMoveTicks = -1;
            _recentTimestampsMs.Clear();
            _gapHistoryMs.Clear();
            _graphSamplesMs.Clear();
            _maxGapMs = 0;
            _sumGapMs = 0;
            _gapCount = 0;
            _stallOver25Ms = 0;
            _stallOver60Ms = 0;
            _totalPackets = 0;
            _peakHz = 0;
            _lockedDevice = IntPtr.Zero;
            UpdateUi();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _uiTimer.Stop();
            _uiTimer.Dispose();
            base.OnFormClosed(e);
        }

        private class IntervalGraphPanel : Panel
        {
            private double[] _samples = new double[0];

            public IntervalGraphPanel()
            {
                DoubleBuffered = true;
                BackColor = Theme.BgSurface;
            }

            public void SetSamples(double[] samples)
            {
                _samples = samples ?? new double[0];
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                Rectangle rect = ClientRectangle;
                using (var border = new Pen(Theme.BorderSubtle))
                    g.DrawRectangle(border, 0, 0, rect.Width - 1, rect.Height - 1);

                int padLeft = 46;
                int padRight = 12;
                int padTop = 18;
                int padBottom = 22;
                float scale = Math.Max(1f, g.DpiX / 96f);
                padLeft = (int)Math.Round(padLeft * scale);
                padRight = (int)Math.Round(padRight * scale);
                padTop = (int)Math.Round(padTop * scale);
                padBottom = (int)Math.Round(padBottom * scale);
                int w = rect.Width - padLeft - padRight;
                int h = rect.Height - padTop - padBottom;
                if (w <= 20 || h <= 20) return;

                // Dynamic vertical scale (min 20ms, expands up to 80ms+ when spikes occur)
                double maxScale = 20.0;
                for (int i = 0; i < _samples.Length; i++)
                {
                    if (_samples[i] > maxScale) maxScale = Math.Min(120.0, Math.Ceiling(_samples[i] / 10.0) * 10.0);
                }

                // Grid lines
                double[] refLines = maxScale <= 30 ? new[] { 4.0, 10.0, 20.0 } : new[] { 10.0, 25.0, 60.0 };
                using (var gridPen = new Pen(Color.FromArgb(40, 50, 68)) { DashStyle = DashStyle.Dot })
                using (var warnPen = new Pen(Color.FromArgb(95, 251, 191, 36)) { DashStyle = DashStyle.Dash })
                using (var critPen = new Pen(Color.FromArgb(110, 248, 113, 113)) { DashStyle = DashStyle.Dash })
                using (var textBrush = new SolidBrush(Theme.FgMuted))
                {
                    foreach (double val in refLines)
                    {
                        if (val > maxScale) continue;
                        float y = padTop + h - (float)((val / maxScale) * h);
                        Pen p = val >= 60 ? critPen : (val >= 25 ? warnPen : gridPen);
                        g.DrawLine(p, padLeft, y, padLeft + w, y);
                        g.DrawString(val.ToString("0") + "ms", Theme.FontSmall, textBrush, 4 * scale, y - 7 * scale);
                    }
                    g.DrawString("0ms", Theme.FontSmall, textBrush, 10 * scale, padTop + h - 8 * scale);
                    g.DrawString("实时帧间隔示波图（在此区域内画圈移动鼠标）", Theme.FontSmall, textBrush, padLeft + 4 * scale, 3 * scale);
                }

                if (_samples.Length == 0)
                {
                    TextRenderer.DrawText(g, "在此画圈移动鼠标开始采样...", Theme.FontSubtitle,
                        new Rectangle(padLeft, padTop, w, h), Color.FromArgb(75, 90, 115),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    return;
                }

                // Draw vertical spike bars
                int maxBars = 240;
                float barStep = (float)w / maxBars;
                float barWidth = Math.Max(1.5f, barStep * 0.78f);
                int startOffset = maxBars - _samples.Length;

                using (var greenBrush = new SolidBrush(Theme.AccentGreen))
                using (var blueBrush = new SolidBrush(Theme.AccentTeal))
                using (var amberBrush = new SolidBrush(Theme.AccentAmber))
                using (var redBrush = new SolidBrush(Theme.AccentRed))
                {
                    for (int i = 0; i < _samples.Length; i++)
                    {
                        double v = _samples[i];
                        double clamped = Math.Min(v, maxScale);
                        float barH = Math.Max(2f, (float)((clamped / maxScale) * h));
                        float x = padLeft + (startOffset + i) * barStep;
                        float y = padTop + h - barH;

                        Brush b = v > 60.0 ? redBrush
                                : v > 25.0 ? amberBrush
                                : v > 8.0 ? blueBrush
                                : greenBrush;
                        g.FillRectangle(b, x, y, barWidth, barH);
                    }
                }
            }
        }
    }
}
