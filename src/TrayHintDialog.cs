using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace LeftUsbGuard
{
    /// <summary>
    /// First-time explanation shown after closing the dashboard: monitoring stays active, while
    /// Windows 11 may place the new tray icon in its overflow panel until the user pins it.
    /// </summary>
    public class TrayHintDialog : Form
    {
        public TrayHintDialog()
        {
            Text = "LeftUsbGuard 仍在后台运行";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Size = new Size(610, 325);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgApp;
            ForeColor = Theme.FgPrimary;
            Font = Theme.FontBody;
            Theme.ApplyDarkTitleBarOnHandle(this);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(20, 18, 20, 16),
                BackColor = Theme.BgApp
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var heading = new Label
            {
                AutoSize = true,
                Text = "● 主窗口已隐藏，后台监测继续运行",
                Font = Theme.FontTitle,
                ForeColor = Theme.AccentGreen,
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(heading, 0, 0);

            var body = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard,
                Padding = new Padding(16, 14, 16, 12),
                Margin = new Padding(0, 0, 0, 12)
            };
            var text = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                Text =
                    "USB 端口监测仍在后台继续，历史记录和自启设置都不会丢失。\r\n\r\n" +
                    "在 Windows 11 上，新应用的托盘图标通常收在任务栏右下角的「^」隐藏图标面板里：\r\n" +
                    "    1. 点击「^」，找到 LeftUsbGuard 的彩色圆点图标（绿 / 黄 / 红表示健康状态）；\r\n" +
                    "    2. 用鼠标把它拖到任务栏上即可固定；右键可选择「打开监控仪表盘」或「退出程序」。\r\n\r\n" +
                    "也可以打开 设置 → 个性化 → 任务栏 → 其他系统托盘图标，开启 LeftUsbGuard。\r\n" +
                    "以后再次运行 LeftUsbGuard.exe，会直接唤回已在后台运行的窗口。",
                ForeColor = Theme.FgSecondary,
                Font = Theme.FontBody
            };
            body.Controls.Add(text);
            root.Controls.Add(body, 0, 1);

            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = new Padding(0)
            };
            var btnOk = Theme.CreateButton("知道了", Theme.BtnPrimary, 112, 34);
            btnOk.Margin = new Padding(0);
            btnOk.DialogResult = DialogResult.OK;

            var btnSettings = Theme.CreateButton("打开任务栏设置", Theme.BtnSecondary, 172, 34);
            btnSettings.Margin = new Padding(0, 0, 10, 0);
            btnSettings.Click += (s, e) =>
            {
                try { Process.Start("ms-settings:taskbar"); } catch { }
                DialogResult = DialogResult.OK;
                Close();
            };

            footer.Controls.Add(btnOk);
            footer.Controls.Add(btnSettings);
            root.Controls.Add(footer, 0, 2);
            Controls.Add(root);
            AcceptButton = btnOk;
            CancelButton = btnOk;

            Theme.ApplyHighDpiScale(this);
        }
    }
}
