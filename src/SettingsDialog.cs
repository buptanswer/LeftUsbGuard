using System;
using System.Drawing;
using System.Windows.Forms;

namespace LeftUsbGuard
{
    public class SettingsDialog : Form
    {
        private readonly NumericUpDown _numMicroWindow;
        private readonly NumericUpDown _numCritGap;
        private readonly NumericUpDown _numFlapWindow;
        private readonly NumericUpDown _numFlapThreshold;
        private readonly NumericUpDown _numDiskCrit;
        private readonly NumericUpDown _numPollMs;
        private readonly NumericUpDown _numCooldown;
        private readonly CheckBox _chkNotify;
        private readonly TextBox _txtIgnoredVids;

        private readonly AppConfig _working;

        public AppConfig ResultConfig { get; private set; }

        public SettingsDialog(AppConfig current)
        {
            _working = (current ?? new AppConfig()).Clone();
            _working.Normalize();

            Text = "监测参数设置 — LeftUsbGuard";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Size = new Size(560, 490);
            MinimumSize = new Size(520, 450);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgApp;
            ForeColor = Theme.FgPrimary;
            Font = Theme.FontBody;
            Theme.ApplyDarkTitleBarOnHandle(this);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(16),
                BackColor = Theme.BgApp
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 9,
                BackColor = Theme.BgCard,
                Padding = new Padding(14, 12, 14, 12),
                Margin = new Padding(0, 0, 0, 12)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));

            _numMicroWindow = AddNumericRow(grid, 0, "瞬断重连判定窗口（秒）", 2, 120, _working.MicroDisconnectWindowSeconds);
            _numCritGap = AddNumericRow(grid, 1, "严重瞬断阈值（断开 ≤ N 秒即标红）", 1, 60, _working.CriticalDropGapSeconds);
            _numFlapWindow = AddNumericRow(grid, 2, "频繁闪断统计窗口（秒）", 10, 600, _working.FlapWindowSeconds);
            _numFlapThreshold = AddNumericRow(grid, 3, "频繁闪断触发次数（次）", 2, 20, _working.FlapCountThreshold);
            _numDiskCrit = AddNumericRow(grid, 4, "存储 I/O 错误标红阈值（条）", 1, 500, _working.DiskErrorCriticalThreshold);
            _numPollMs = AddNumericRow(grid, 5, "硬件探针心跳间隔（毫秒）", 500, 10000, _working.PollIntervalMs, 250);
            _numCooldown = AddNumericRow(grid, 6, "同类型桌面弹窗冷却时间（秒）", 3, 600, _working.NotificationCooldownSeconds);

            var lblIgnore = new Label
            {
                Text = "忽略系统日志 VID / VID:PID（逗号分隔）",
                AutoSize = true,
                ForeColor = Theme.FgSecondary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 8, 8, 6)
            };
            _txtIgnoredVids = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgInput,
                ForeColor = Theme.FgPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.FontMono,
                Text = _working.IgnoredVidPids ?? string.Empty,
                Margin = new Padding(0, 6, 0, 6)
            };
            grid.Controls.Add(lblIgnore, 0, 7);
            grid.Controls.Add(_txtIgnoredVids, 1, 7);

            _chkNotify = new CheckBox
            {
                Text = "启用异常桌面气泡弹窗提醒",
                AutoSize = true,
                ForeColor = Theme.FgPrimary,
                Checked = _working.NotificationsEnabled,
                Margin = new Padding(0, 8, 0, 0)
            };
            grid.Controls.Add(_chkNotify, 0, 8);
            grid.SetColumnSpan(_chkNotify, 2);

            root.Controls.Add(grid, 0, 0);

            // Footer
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            var btnDefaults = Theme.CreateButton("恢复默认参数", Theme.BtnSecondary, 118, 34);
            btnDefaults.Margin = new Padding(0);
            btnDefaults.Click += (s, e) => ResetToDefaults();

            var rightBtns = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0)
            };
            var btnCancel = Theme.CreateButton("取消", Theme.BtnSecondary, 88, 34);
            btnCancel.Margin = new Padding(0);
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            var btnSave = Theme.CreateButton("保存生效", Theme.BtnPrimary, 108, 34);
            btnSave.Margin = new Padding(0, 0, 8, 0);
            btnSave.Click += (s, e) => SaveAndClose();

            rightBtns.Controls.Add(btnCancel);
            rightBtns.Controls.Add(btnSave);

            footer.Controls.Add(btnDefaults, 0, 0);
            footer.Controls.Add(rightBtns, 1, 0);
            root.Controls.Add(footer, 0, 1);

            Controls.Add(root);

            Theme.ApplyHighDpiScale(this);
        }

        private NumericUpDown AddNumericRow(TableLayoutPanel grid, int row, string label, int min, int max, int val, int inc = 1)
        {
            var lbl = new Label
            {
                Text = label,
                AutoSize = true,
                ForeColor = Theme.FgSecondary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 6)
            };
            var num = new NumericUpDown
            {
                Dock = DockStyle.Fill,
                Minimum = min,
                Maximum = max,
                Increment = inc,
                Value = Math.Max(min, Math.Min(max, val)),
                BackColor = Theme.BgInput,
                ForeColor = Theme.FgPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Margin = new Padding(0, 4, 0, 4)
            };
            grid.Controls.Add(lbl, 0, row);
            grid.Controls.Add(num, 1, row);
            return num;
        }

        private void ResetToDefaults()
        {
            var d = new AppConfig();
            d.Normalize();
            _numMicroWindow.Value = d.MicroDisconnectWindowSeconds;
            _numCritGap.Value = d.CriticalDropGapSeconds;
            _numFlapWindow.Value = d.FlapWindowSeconds;
            _numFlapThreshold.Value = d.FlapCountThreshold;
            _numDiskCrit.Value = d.DiskErrorCriticalThreshold;
            _numPollMs.Value = d.PollIntervalMs;
            _numCooldown.Value = d.NotificationCooldownSeconds;
            _chkNotify.Checked = d.NotificationsEnabled;
            _txtIgnoredVids.Text = d.IgnoredVidPids;
        }

        private void SaveAndClose()
        {
            _working.MicroDisconnectWindowSeconds = (int)_numMicroWindow.Value;
            _working.CriticalDropGapSeconds = Math.Min((int)_numCritGap.Value, _working.MicroDisconnectWindowSeconds);
            _working.FlapWindowSeconds = (int)_numFlapWindow.Value;
            _working.FlapCountThreshold = (int)_numFlapThreshold.Value;
            _working.DiskErrorCriticalThreshold = (int)_numDiskCrit.Value;
            _working.PollIntervalMs = (int)_numPollMs.Value;
            _working.NotificationCooldownSeconds = (int)_numCooldown.Value;
            _working.NotificationsEnabled = _chkNotify.Checked;
            _working.IgnoredVidPids = (_txtIgnoredVids.Text ?? string.Empty).Trim();
            _working.Normalize();

            ResultConfig = _working;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
