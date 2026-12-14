using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LeftUsbGuard
{
    public class MainForm : Form
    {
        private const string AutoStartRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutoStartValueName = "LeftUsbGuard";

        private readonly UsbMonitorEngine _engine;
        private bool _allowVisible;
        private bool _allowExit = false;
        private bool _firstShownDone = false;
        private bool _suppressAutoStartEvent = false;
        private bool _closeBalloonShown = false;
        private bool _refreshScheduled = false;
        private bool _trayAttachScheduled = false;
        private int _activationPending = 0;

        private IntPtr _usbNotifyHandle = IntPtr.Zero;
        private IntPtr _hidNotifyHandle = IntPtr.Zero;

        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayStatusItem;
        private ToolStripMenuItem _trayPortItem;
        private ToolStripMenuItem _trayAutoStartItem;
        private ToolStripMenuItem _trayNotifyItem;

        private Icon _iconHealthy;
        private Icon _iconWarning;
        private Icon _iconCritical;

        // Banner UI
        private Panel _bannerPanel;
        private Panel _bannerAccent;
        private Label _lblHealthBadge;
        private Label _lblHealthAdvice;
        private Label _lblDeviceTitle;
        private Label _lblDeviceSpecs;

        // Metric Card values
        private Label _valDrops;
        private Label _valDiskErrors;
        private Label _val7DayAnomalies;
        private Label _valStableTime;

        // Timeline controls
        private DarkListView _eventList;
        private ComboBox _cmbSeverity;
        private TextBox _txtSearch;

        // Bottom checkboxes
        private CheckBox _chkAutoStart;
        private CheckBox _chkNotifications;

        private Timer _uiClockTimer;
        private Timer _deviceChangeDebounce;

        public MainForm(UsbMonitorEngine engine, bool startMinimized)
        {
            _engine = engine;
            _allowVisible = !startMinimized;

            _iconHealthy = Theme.CreateStatusIcon(Theme.AccentGreen);
            _iconWarning = Theme.CreateStatusIcon(Theme.AccentAmber);
            _iconCritical = Theme.CreateStatusIcon(Theme.AccentRed);

            InitializeUi();
            InitializeTray();
            Theme.ApplyDarkTitleBarOnHandle(this);

            _engine.StateChanged += OnEngineStateChanged;
            _engine.EventRecorded += OnEngineEventRecorded;
            _engine.AlertRaised += OnEngineAlertRaised;

            _deviceChangeDebounce = new Timer { Interval = 180 };
            _deviceChangeDebounce.Tick += (s, e) =>
            {
                _deviceChangeDebounce.Stop();
                _engine.TriggerDeviceChangeProbe();
            };

            _uiClockTimer = new Timer { Interval = 1000 };
            _uiClockTimer.Tick += (s, e) => UpdateStableDurationOnly();
            _uiClockTimer.Start();

            Theme.ApplyHighDpiScale(this);
        }

        protected override void SetVisibleCore(bool value)
        {
            // Keep the form handle alive for WM_DEVICECHANGE and tray notifications while never flashing a
            // window on --minimized startup. The first ShowAndActivate() flips _allowVisible permanently.
            if (!_allowVisible)
            {
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void InitializeUi()
        {
            Text = AppInfo.Name + " — 物理 USB 端口健康哨兵 v" + AppInfo.Version;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            MinimumSize = new Size(840, 600);
            Size = new Size(980, 690);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgApp;
            ForeColor = Theme.FgPrimary;
            Font = Theme.FontBody;
            Icon = _iconHealthy;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(14),
                BackColor = Theme.BgApp
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Banner
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 4 Metric cards
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Timeline
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Bottom bar

            // 1. Top Health & Live Port Banner
            _bannerPanel = new Panel
            {
                // Fixed design height (scaled with the rest of the form for DPI). Letting both the outer
                // panel and its docked fill children auto-size made WinForms 4.x reserve hundreds of blank
                // pixels below the text at 200% scaling; only the text/right stacks need to auto-size.
                Dock = DockStyle.Fill,
                AutoSize = false,
                Height = 132,
                BackColor = Theme.BgBannerHealthy,
                Margin = new Padding(0, 0, 0, 10)
            };
            var bannerWrapper = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = new Padding(0)
            };
            bannerWrapper.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 5f));
            bannerWrapper.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bannerWrapper.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _bannerAccent = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.AccentGreen,
                Margin = new Padding(0)
            };

            var bannerTextStack = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = Color.Transparent,
                Padding = new Padding(14, 12, 10, 12)
            };
            bannerTextStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _lblHealthBadge = new Label
            {
                AutoSize = true,
                Text = "● 物理 USB 端口状态：健康监测中",
                Font = Theme.FontTitle,
                ForeColor = Theme.AccentGreen,
                Margin = new Padding(0, 0, 0, 4)
            };
            _lblHealthAdvice = new Label
            {
                AutoSize = true,
                Text = "正在初始化硬件探针与 Windows 系统事件订阅...",
                ForeColor = Theme.FgMuted,
                Margin = new Padding(0, 0, 0, 8)
            };
            _lblDeviceTitle = new Label
            {
                AutoSize = true,
                Text = "当前接入：正在读取物理 USB 端口...",
                Font = Theme.FontSubtitle,
                ForeColor = Theme.FgPrimary,
                Margin = new Padding(0, 0, 0, 3)
            };
            _lblDeviceSpecs = new Label
            {
                AutoSize = true,
                Text = "VID:PID -  |  速率 -  |  状态 -",
                ForeColor = Theme.FgSecondary,
                Margin = new Padding(0)
            };

            bannerTextStack.Controls.Add(_lblHealthBadge, 0, 0);
            bannerTextStack.Controls.Add(_lblHealthAdvice, 0, 1);
            bannerTextStack.Controls.Add(_lblDeviceTitle, 0, 2);
            bannerTextStack.Controls.Add(_lblDeviceSpecs, 0, 3);

            var bannerRight = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(0, 14, 14, 10),
                BackColor = Color.Transparent
            };
            var btnSwitchPortTop = Theme.CreateButton("选择 / 切换端口", Theme.BtnPrimary, 134, 34);
            btnSwitchPortTop.Margin = new Padding(0, 0, 0, 6);
            btnSwitchPortTop.Click += (s, e) => OpenPortPicker();

            var btnQuickExport = Theme.CreateButton("导出诊断报告", Theme.BtnSecondary, 134, 30);
            btnQuickExport.Margin = new Padding(0);
            btnQuickExport.Click += (s, e) => ExportReportToFile();

            bannerRight.Controls.Add(btnSwitchPortTop);
            bannerRight.Controls.Add(btnQuickExport);

            bannerWrapper.Controls.Add(_bannerAccent, 0, 0);
            bannerWrapper.Controls.Add(bannerTextStack, 1, 0);
            bannerWrapper.Controls.Add(bannerRight, 2, 0);
            _bannerPanel.Controls.Add(bannerWrapper);
            root.Controls.Add(_bannerPanel, 0, 0);

            // 2. Metric Cards Row
            var cardsGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 10)
            };
            for (int i = 0; i < 4; i++)
                cardsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            cardsGrid.Controls.Add(CreateMetricCard("本次瞬断 / 总线复位", "0 次", Theme.AccentBlue, out _valDrops, new Padding(0, 0, 6, 0)), 0, 0);
            cardsGrid.Controls.Add(CreateMetricCard("本次 I/O 报错 (disk 51/11/153)", "0 条", Theme.AccentGreen, out _valDiskErrors, new Padding(4, 0, 6, 0)), 1, 0);
            cardsGrid.Controls.Add(CreateMetricCard("近 7 天异常记录", "0 次", Theme.AccentAmber, out _val7DayAnomalies, new Padding(4, 0, 6, 0)), 2, 0);
            cardsGrid.Controls.Add(CreateMetricCard("当前稳定连接时长", "空闲待机", Theme.FgPrimary, out _valStableTime, new Padding(4, 0, 0, 0)), 3, 0);
            root.Controls.Add(cardsGrid, 0, 1);

            // 3. Timeline Panel
            var timelineContainer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Theme.BgCard,
                Padding = new Padding(10),
                Margin = new Padding(0, 0, 0, 10)
            };
            timelineContainer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            timelineContainer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            timelineContainer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var headerBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 8)
            };
            headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var lblLogTitle = new Label
            {
                AutoSize = true,
                Text = "实时监测时间线（自动持久化，保留近 30 天记录 · 双击查看完整详情）",
                Font = Theme.FontBodyBold,
                ForeColor = Theme.FgPrimary,
                Anchor = AnchorStyles.Left,
                Padding = new Padding(0, 4, 8, 0)
            };

            var filterTools = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0)
            };

            _cmbSeverity = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 126,
                BackColor = Theme.BgInput,
                ForeColor = Theme.FgPrimary,
                FlatStyle = FlatStyle.Flat,
                Font = Theme.FontSmall,
                Margin = new Padding(0, 1, 8, 0)
            };
            _cmbSeverity.Items.AddRange(new object[] { "显示全部事件", "仅警告与严重", "仅严重异常" });
            _cmbSeverity.SelectedIndex = _engine.Config.ShowAllEvents ? 0 : 1;
            _cmbSeverity.SelectedIndexChanged += (s, e) =>
            {
                AppConfig cfg = _engine.Config.Clone();
                cfg.ShowAllEvents = (_cmbSeverity.SelectedIndex == 0);
                _engine.ApplyConfig(cfg);
                RebuildEventList();
            };

            var lblSearch = new Label
            {
                AutoSize = true,
                Text = "筛选：",
                ForeColor = Theme.FgMuted,
                Font = Theme.FontSmall,
                Padding = new Padding(0, 5, 2, 0)
            };
            _txtSearch = new TextBox
            {
                Width = 150,
                BackColor = Theme.BgInput,
                ForeColor = Theme.FgPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.FontSmall,
                Margin = new Padding(0, 2, 0, 0)
            };
            _txtSearch.TextChanged += (s, e) => RebuildEventList();

            filterTools.Controls.Add(_cmbSeverity);
            filterTools.Controls.Add(lblSearch);
            filterTools.Controls.Add(_txtSearch);

            headerBar.Controls.Add(lblLogTitle, 0, 0);
            headerBar.Controls.Add(filterTools, 1, 0);
            timelineContainer.Controls.Add(headerBar, 0, 0);

            _eventList = new DarkListView { Dock = DockStyle.Fill };
            _eventList.Columns.Add("时间", 148);
            _eventList.Columns.Add("级别", 58);
            _eventList.Columns.Add("类型", 112);
            _eventList.Columns.Add("详情", 580);
            _eventList.Resize += (s, e) => AutoFitDetailColumn();
            _eventList.DoubleClick += (s, e) => ShowSelectedEventDetails();

            var listMenu = new ContextMenuStrip();
            listMenu.Items.Add("查看完整详情", null, (s, e) => ShowSelectedEventDetails());
            listMenu.Items.Add("复制选中行", null, (s, e) => CopySelectedEvent());
            listMenu.Items.Add(new ToolStripSeparator());
            listMenu.Items.Add("重置本次统计计数", null, (s, e) => _engine.ResetSessionCounters());
            listMenu.Items.Add("清空历史日志...", null, (s, e) => ConfirmClearHistory());
            _eventList.ContextMenuStrip = listMenu;

            timelineContainer.Controls.Add(_eventList, 0, 1);
            root.Controls.Add(timelineContainer, 0, 2);

            // 4. Bottom Action Bar
            var bottomBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                Margin = new Padding(0)
            };

            var btnCheck = Theme.CreateButton("立即自检", Theme.BtnPrimary, 92, 32);
            btnCheck.Click += (s, e) => _engine.ManualCheckNow();

            var btnClear = Theme.CreateButton("清除警报", Theme.BtnSecondary, 92, 32);
            btnClear.Click += (s, e) => _engine.ClearCurrentAlert();

            var btnMouseTest = Theme.CreateButton("鼠标稳定度自测", Theme.BtnTeal, 126, 32);
            btnMouseTest.Click += (s, e) =>
            {
                using (var dlg = new MouseStabilityDialog())
                    dlg.ShowDialog(this);
            };

            var btnSettings = Theme.CreateButton("参数设置", Theme.BtnSecondary, 90, 32);
            btnSettings.Click += (s, e) => OpenSettingsDialog();

            var btnOpenLogs = Theme.CreateButton("日志目录", Theme.BtnSecondary, 88, 32);
            btnOpenLogs.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", AppStorage.DataDir); } catch { }
            };

            _chkNotifications = new CheckBox
            {
                AutoSize = true,
                Text = "异常弹窗提醒",
                ForeColor = Theme.FgPrimary,
                Checked = _engine.Config.NotificationsEnabled,
                Margin = new Padding(10, 7, 10, 0)
            };
            _chkNotifications.CheckedChanged += (s, e) =>
            {
                AppConfig cfg = _engine.Config.Clone();
                cfg.NotificationsEnabled = _chkNotifications.Checked;
                _engine.ApplyConfig(cfg);
                if (_trayNotifyItem != null) _trayNotifyItem.Checked = _chkNotifications.Checked;
            };

            _chkAutoStart = new CheckBox
            {
                AutoSize = true,
                Text = "开机静默自启",
                ForeColor = Theme.FgPrimary,
                Checked = IsAutoStartEnabledForCurrentExe(),
                Margin = new Padding(4, 7, 0, 0)
            };
            _chkAutoStart.CheckedChanged += (s, e) =>
            {
                if (_suppressAutoStartEvent) return;
                SetAutoStart(_chkAutoStart.Checked);
                if (_trayAutoStartItem != null) _trayAutoStartItem.Checked = _chkAutoStart.Checked;
            };

            bottomBar.Controls.AddRange(new Control[]
            {
                btnCheck, btnClear, btnMouseTest, btnSettings, btnOpenLogs, _chkNotifications, _chkAutoStart
            });
            root.Controls.Add(bottomBar, 0, 3);

            Controls.Add(root);
        }

        private Panel CreateMetricCard(string title, string initialVal, Color valueColor, out Label valueLabel, Padding margin)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                BackColor = Theme.BgCard,
                Padding = new Padding(12, 10, 12, 10),
                Margin = margin
            };
            var inner = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Color.Transparent
            };
            inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var lblTitle = new Label
            {
                AutoSize = true,
                Text = title,
                Font = Theme.FontSmall,
                ForeColor = Theme.FgMuted,
                Margin = new Padding(0, 0, 0, 4)
            };
            valueLabel = new Label
            {
                AutoSize = true,
                Text = initialVal,
                Font = Theme.FontMetric,
                ForeColor = valueColor,
                Margin = new Padding(0)
            };
            inner.Controls.Add(lblTitle, 0, 0);
            inner.Controls.Add(valueLabel, 0, 1);
            card.Controls.Add(inner);
            return card;
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();

            _trayStatusItem = new ToolStripMenuItem("物理 USB 端口：健康监测中") { Enabled = false };
            _trayPortItem = new ToolStripMenuItem("目标端口：检测中...") { Enabled = false };

            var openItem = new ToolStripMenuItem("打开监控仪表盘", null, (s, e) => ShowAndActivate());
            openItem.Font = Theme.FontBodyBold;

            var switchPortItem = new ToolStripMenuItem("选择 / 切换监控端口...", null, (s, e) =>
            {
                ShowAndActivate();
                OpenPortPicker();
            });
            var checkItem = new ToolStripMenuItem("立即硬件自检", null, (s, e) => _engine.ManualCheckNow());
            var mouseItem = new ToolStripMenuItem("电竞鼠标稳定度自测...", null, (s, e) =>
            {
                ShowAndActivate();
                using (var dlg = new MouseStabilityDialog())
                    dlg.ShowDialog(this);
            });
            var exportItem = new ToolStripMenuItem("导出健康诊断报告...", null, (s, e) =>
            {
                ShowAndActivate();
                ExportReportToFile();
            });
            var clearItem = new ToolStripMenuItem("清除当前警报（恢复绿灯）", null, (s, e) => _engine.ClearCurrentAlert());

            _trayNotifyItem = new ToolStripMenuItem("异常桌面弹窗提醒")
            {
                CheckOnClick = true,
                Checked = _engine.Config.NotificationsEnabled
            };
            _trayNotifyItem.CheckedChanged += (s, e) =>
            {
                if (_chkNotifications != null && _chkNotifications.Checked != _trayNotifyItem.Checked)
                    _chkNotifications.Checked = _trayNotifyItem.Checked;
            };

            _trayAutoStartItem = new ToolStripMenuItem("开机静默自启")
            {
                CheckOnClick = true,
                Checked = IsAutoStartEnabledForCurrentExe()
            };
            _trayAutoStartItem.CheckedChanged += (s, e) =>
            {
                if (_chkAutoStart != null && _chkAutoStart.Checked != _trayAutoStartItem.Checked)
                    _chkAutoStart.Checked = _trayAutoStartItem.Checked;
            };

            var settingsItem = new ToolStripMenuItem("监测参数设置...", null, (s, e) =>
            {
                ShowAndActivate();
                OpenSettingsDialog();
            });
            var openLogsItem = new ToolStripMenuItem("打开日志目录", null, (s, e) =>
            {
                try { Process.Start("explorer.exe", AppStorage.DataDir); } catch { }
            });

            var exitItem = new ToolStripMenuItem("退出程序", null, (s, e) =>
            {
                _allowExit = true;
                Close();
            });

            _trayMenu.Items.Add(_trayStatusItem);
            _trayMenu.Items.Add(_trayPortItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(openItem);
            _trayMenu.Items.Add(switchPortItem);
            _trayMenu.Items.Add(checkItem);
            _trayMenu.Items.Add(mouseItem);
            _trayMenu.Items.Add(exportItem);
            _trayMenu.Items.Add(clearItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(_trayNotifyItem);
            _trayMenu.Items.Add(_trayAutoStartItem);
            _trayMenu.Items.Add(settingsItem);
            _trayMenu.Items.Add(openLogsItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                Icon = _iconHealthy,
                Text = "LeftUsbGuard：正常运行",
                ContextMenuStrip = _trayMenu
            };
            _trayIcon.DoubleClick += (s, e) => ShowAndActivate();
            _trayIcon.BalloonTipClicked += (s, e) => ShowAndActivate();
        }

        private void ScheduleTrayAttach()
        {
            // Attach only after the form handle exists and the WinForms message pump is running. This
            // avoids depending on NotifyIcon behaviour before Application.Run (notably for --minimized)
            // and makes the registration deterministic for both the normal and hidden startup paths.
            if (_trayAttachScheduled || IsDisposed || _trayIcon == null) return;
            if (!IsHandleCreated) return;
            _trayAttachScheduled = true;
            try
            {
                BeginInvoke(new Action(AttachTrayIcon));
            }
            catch
            {
                _trayAttachScheduled = false;
            }
        }

        private void AttachTrayIcon()
        {
            _trayAttachScheduled = false;
            if (IsDisposed || _trayIcon == null) return;
            try
            {
                if (!_trayIcon.Visible)
                    _trayIcon.Visible = true;
            }
            catch { }
        }

        private void OpenPortPicker()
        {
            using (var dlg = new PortPickerDialog(_engine.TargetPort))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.SelectedTarget != null)
                {
                    _engine.SetTargetPort(dlg.SelectedTarget);
                }
            }
        }

        private void OpenSettingsDialog()
        {
            using (var dlg = new SettingsDialog(_engine.Config))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ResultConfig != null)
                {
                    _engine.ApplyConfig(dlg.ResultConfig);
                    _chkNotifications.Checked = dlg.ResultConfig.NotificationsEnabled;
                }
            }
        }

        private void ExportReportToFile()
        {
            string report = _engine.ExportDiagnosticReport();
            using (var sfd = new SaveFileDialog())
            {
                sfd.Title = "导出 USB 端口健康诊断报告";
                sfd.Filter = "Markdown 报告 (*.md)|*.md|纯文本报告 (*.txt)|*.txt";
                sfd.FileName = string.Format("LeftUsbGuard_Report_{0:yyyyMMdd_HHmmss}.md", DateTime.Now);
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        File.WriteAllText(sfd.FileName, report, Encoding.UTF8);
                        DialogResult openNow = MessageBox.Show(this,
                            "诊断报告已成功导出到：\r\n" + sfd.FileName + "\r\n\r\n是否立即打开查看？",
                            "导出成功", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                        if (openNow == DialogResult.Yes)
                        {
                            try { Process.Start(sfd.FileName); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, "导出失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void ShowSelectedEventDetails()
        {
            if (_eventList.SelectedItems.Count == 0) return;
            ListViewItem it = _eventList.SelectedItems[0];
            string text = string.Format("时间：{0}\r\n级别：{1}\r\n类型：{2}\r\n\r\n详情：\r\n{3}",
                it.SubItems[0].Text, it.SubItems[1].Text, it.SubItems[2].Text, it.SubItems[3].Text);

            using (var dlg = new Form())
            {
                dlg.Text = "监测事件详情";
                dlg.Size = new Size(560, 320);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BackColor = Theme.BgApp;
                dlg.ForeColor = Theme.FgPrimary;
                dlg.Font = Theme.FontBody;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                Theme.ApplyDarkTitleBarOnHandle(dlg);

                var box = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Vertical,
                    BackColor = Theme.BgSurface,
                    ForeColor = Theme.FgPrimary,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = Theme.FontBody,
                    Text = text
                };
                var footer = new FlowLayoutPanel
                {
                    Dock = DockStyle.Bottom,
                    AutoSize = true,
                    FlowDirection = FlowDirection.RightToLeft,
                    Padding = new Padding(0, 10, 0, 0)
                };
                var btnClose = Theme.CreateButton("关闭", Theme.BtnSecondary, 84, 30);
                btnClose.Margin = new Padding(0);
                btnClose.Click += (s, e) => dlg.Close();

                var btnCopy = Theme.CreateButton("复制全文", Theme.BtnPrimary, 96, 30);
                btnCopy.Margin = new Padding(0, 0, 8, 0);
                btnCopy.Click += (s, e) =>
                {
                    try { Clipboard.SetText(text); } catch { }
                    btnCopy.Text = "已复制 ✓";
                };

                footer.Controls.Add(btnClose);
                footer.Controls.Add(btnCopy);

                var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14) };
                pad.Controls.Add(box);
                pad.Controls.Add(footer);
                dlg.Controls.Add(pad);
                Theme.ApplyHighDpiScale(dlg);
                dlg.ShowDialog(this);
            }
        }

        private void CopySelectedEvent()
        {
            if (_eventList.SelectedItems.Count == 0) return;
            ListViewItem it = _eventList.SelectedItems[0];
            string line = string.Format("[{0}] [{1}] [{2}] {3}",
                it.SubItems[0].Text, it.SubItems[1].Text, it.SubItems[2].Text, it.SubItems[3].Text);
            try { Clipboard.SetText(line); } catch { }
        }

        private void ConfirmClearHistory()
        {
            DialogResult r = MessageBox.Show(this,
                "确定要清空所有已持久化的历史监测记录吗？（此操作不可撤销）",
                "清空历史记录", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r == DialogResult.Yes)
            {
                _engine.ClearHistory();
                RebuildEventList();
            }
        }

        public void ShowAndActivate()
        {
            if (IsDisposed) return;
            if (!IsHandleCreated || InvokeRequired)
            {
                // A second instance can signal us while the UI thread is still starting up and has not
                // created its handle yet. Remember the request in that window instead of calling Show()
                // on the background wake thread (which would create the window on the wrong thread).
                System.Threading.Interlocked.Exchange(ref _activationPending, 1);
                if (IsHandleCreated)
                {
                    try { BeginInvoke(new Action(ShowAndActivate)); } catch { }
                }
                return;
            }
            System.Threading.Interlocked.Exchange(ref _activationPending, 0);
            _allowVisible = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _usbNotifyHandle = NativeUsb.RegisterUsbNotifications(Handle, NativeUsb.GUID_DEVINTERFACE_USB_DEVICE);
            _hidNotifyHandle = NativeUsb.RegisterUsbNotifications(Handle, NativeUsb.GUID_DEVINTERFACE_HID);

            // The hidden-at-startup form never reaches OnShown, so initialize tray/banner state here.
            if (_bannerPanel != null && _trayIcon != null)
            {
                SyncStaleAutoStartPathIfNeeded();
                RefreshAllUi();
                ScheduleTrayAttach();
            }
            if (System.Threading.Interlocked.Exchange(ref _activationPending, 0) == 1)
            {
                try { BeginInvoke(new Action(ShowAndActivate)); } catch { }
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_usbNotifyHandle != IntPtr.Zero)
            {
                NativeUsb.UnregisterDeviceNotification(_usbNotifyHandle);
                _usbNotifyHandle = IntPtr.Zero;
            }
            if (_hidNotifyHandle != IntPtr.Zero)
            {
                NativeUsb.UnregisterDeviceNotification(_hidNotifyHandle);
                _hidNotifyHandle = IntPtr.Zero;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!_firstShownDone)
            {
                _firstShownDone = true;
                AutoFitDetailColumn();
                RefreshAllUi();
                RebuildEventList();
            }
        }

        private void SyncStaleAutoStartPathIfNeeded()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return;
                    object val = key.GetValue(AutoStartValueName);
                    if (val == null) return;
                    string raw = val.ToString();
                    string expected = "\"" + Application.ExecutablePath + "\" --minimized";
                    if (string.IsNullOrWhiteSpace(raw) ||
                        string.Equals(raw.Trim(), expected, StringComparison.OrdinalIgnoreCase))
                        return;

                    // If the old copy no longer exists, the user clearly still wants autostart after moving the
                    // exe. Repair the stale entry to the current binary; if the old copy is still present, leave
                    // it alone and simply reflect that this copy is not the registered startup binary.
                    string oldExe = ExtractAutoStartExecutable(raw);
                    if (!string.IsNullOrWhiteSpace(oldExe) && !File.Exists(oldExe))
                        SetAutoStart(true);

                    bool enabled = IsAutoStartEnabledForCurrentExe();
                    _suppressAutoStartEvent = true;
                    _chkAutoStart.Checked = enabled;
                    if (_trayAutoStartItem != null) _trayAutoStartItem.Checked = enabled;
                    _suppressAutoStartEvent = false;
                }
            }
            catch
            {
                _suppressAutoStartEvent = false;
            }
        }

        private static string ExtractAutoStartExecutable(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string value = raw.Trim();
            if (value.StartsWith("\"", StringComparison.Ordinal))
            {
                int endQuote = value.IndexOf('"', 1);
                if (endQuote > 1) return value.Substring(1, endQuote - 1);
            }

            int argumentStart = value.IndexOf(" --", StringComparison.OrdinalIgnoreCase);
            if (argumentStart > 0) return value.Substring(0, argumentStart).Trim();
            return value;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!_engine.Config.TrayHintShown)
                {
                    _closeBalloonShown = true;
                    try { BeginInvoke(new Action(ShowTrayLocationHintIfNeeded)); } catch { }
                }
                else if (!_closeBalloonShown && _engine.Config.NotificationsEnabled)
                {
                    _closeBalloonShown = true;
                    ShowTrayBalloon(2500, "LeftUsbGuard 仍在后台守护",
                        "窗口已隐藏，监测继续进行。点击托盘里的彩色圆点可恢复窗口；再次运行 LeftUsbGuard.exe 也能唤回窗口。",
                        ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        private void ShowTrayLocationHintIfNeeded()
        {
            try
            {
                AppConfig current = _engine.Config;
                if (current.TrayHintShown) return;

                AppConfig cfg = current.Clone();
                cfg.TrayHintShown = true;
                _engine.ApplyConfig(cfg);

                using (var dlg = new TrayHintDialog())
                    dlg.ShowDialog();
            }
            catch (Exception ex) { AppStorage.LogCrash("TrayHint", ex); }
        }

        private void ShowTrayBalloon(int timeoutMs, string title, string body, ToolTipIcon icon)
        {
            if (IsDisposed || _trayIcon == null) return;
            try
            {
                // WinForms/.NET Framework caps balloon title/text lengths; a long custom port alias or
                // system-log message must never raise ArgumentException on the UI thread.
                _trayIcon.ShowBalloonTip(timeoutMs, Truncate(title ?? string.Empty, 60),
                    Truncate(body ?? string.Empty, 250), icon);
            }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeUsb.WM_DEVICECHANGE)
            {
                int w = m.WParam.ToInt32();
                if (w == NativeUsb.DBT_DEVICEARRIVAL ||
                    w == NativeUsb.DBT_DEVICEREMOVECOMPLETE)
                {
                    _engine.TriggerDeviceChangeProbe();
                    if (_deviceChangeDebounce != null)
                    {
                        _deviceChangeDebounce.Stop();
                        _deviceChangeDebounce.Start();
                    }
                }
                else if (w == NativeUsb.DBT_DEVNODES_CHANGED)
                {
                    if (_deviceChangeDebounce != null)
                    {
                        _deviceChangeDebounce.Stop();
                        _deviceChangeDebounce.Start();
                    }
                }
            }
            base.WndProc(ref m);
        }

        private void OnEngineStateChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(ScheduleUiRefresh)); } catch { }
        }

        private void OnEngineEventRecorded(object sender, MonitorEvent ev)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (MatchesCurrentFilter(ev))
                        InsertEventRowAtTop(ev);
                    ScheduleUiRefresh();
                }));
            }
            catch { }
        }

        private void ScheduleUiRefresh()
        {
            if (IsDisposed || !IsHandleCreated || _refreshScheduled) return;
            _refreshScheduled = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    _refreshScheduled = false;
                    if (!IsDisposed) RefreshAllUi();
                }));
            }
            catch
            {
                _refreshScheduled = false;
            }
        }

        private void OnEngineAlertRaised(object sender, AlertEventArgs args)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    ToolTipIcon tipIcon = args.Severity == EventSeverity.Critical ? ToolTipIcon.Error : ToolTipIcon.Warning;
                    ShowTrayBalloon(6000, args.Title, args.Body, tipIcon);
                }));
            }
            catch { }
        }

        private void RefreshAllUi()
        {
            PortSnapshot snap = _engine.GetSnapshot();
            HealthLevel health = _engine.GetHealthLevel();
            TargetPortConfig target = _engine.TargetPort;
            string alias = target != null && target.IsConfigured ? target.EffectiveAlias : "未绑定物理 USB 端口";

            int drops, diskErrs, sevenDayAnom, sevenDayDisk;
            _engine.GetStats(out drops, out diskErrs, out sevenDayAnom, out sevenDayDisk);

            if (!snap.IsConfigured)
            {
                _bannerPanel.BackColor = Theme.BgBannerNeutral;
                _bannerAccent.BackColor = Theme.AccentBlue;
                _lblHealthBadge.Text = "● 尚未绑定监控目标端口";
                _lblHealthBadge.ForeColor = Theme.AccentBlue;
                _lblHealthAdvice.Text = "请点击右侧「选择 / 切换端口」并使用「插拔自动定位」锁定你想监测的物理 USB 接口。";
                Icon = _iconHealthy;
                _trayIcon.Icon = _iconHealthy;
                _trayStatusItem.Text = "状态：等待绑定物理端口";
                _trayPortItem.Text = "目标端口：未配置";
            }
            else
            {
                _trayPortItem.Text = snap.CompanionPortNumber > 0
                    ? string.Format("目标：{0} ({1})", alias, snap.CompanionText)
                    : string.Format("目标：{0} (Port #{1})", alias, snap.PortNumber);
                switch (health)
                {
                    case HealthLevel.Critical:
                        _bannerPanel.BackColor = Theme.BgBannerCritical;
                        _bannerAccent.BackColor = Theme.AccentRed;
                        _lblHealthBadge.Text = string.Format("● {0} 状态：检测到异常（建议排查/清理触点）", alias);
                        _lblHealthBadge.ForeColor = Theme.AccentRed;
                        _lblHealthAdvice.Text = "检测到瞬断重连、枚举失败或大量 I/O 报错！请查看时间线或导出诊断报告，可切换其他端口做 A/B 对比。";
                        Icon = _iconCritical;
                        _trayIcon.Icon = _iconCritical;
                        _trayStatusItem.Text = alias + "：🔴 检测到异常";
                        break;
                    case HealthLevel.Warning:
                        _bannerPanel.BackColor = Theme.BgBannerWarning;
                        _bannerAccent.BackColor = Theme.AccentAmber;
                        _lblHealthBadge.Text = string.Format("● {0} 状态：轻度预警（建议留意）", alias);
                        _lblHealthBadge.ForeColor = Theme.AccentAmber;
                        _lblHealthAdvice.Text = "出现偶发短时重连、总线复位、速度降级或少量 I/O 错误，可能是轻度触点氧化导致信号裕量收紧。";
                        Icon = _iconWarning;
                        _trayIcon.Icon = _iconWarning;
                        _trayStatusItem.Text = alias + "：🟡 轻度预警";
                        break;
                    default:
                        _bannerPanel.BackColor = Theme.BgBannerHealthy;
                        _bannerAccent.BackColor = Theme.AccentGreen;
                        _lblHealthBadge.Text = string.Format("● {0} 状态：健康稳定", alias);
                        _lblHealthBadge.ForeColor = Theme.AccentGreen;
                        _lblHealthAdvice.Text = string.Format("物理锁定：{0}  |  规格：{1}  |  零全局钩子后台守护中",
                            snap.PortLocationPath, snap.PortCapabilityText);
                        Icon = _iconHealthy;
                        _trayIcon.Icon = _iconHealthy;
                        _trayStatusItem.Text = alias + "：🟢 健康稳定";
                        break;
                }
            }

            if (!snap.IsConfigured)
            {
                _lblDeviceTitle.Text = "当前接入：等待绑定目标物理端口";
                _lblDeviceSpecs.Text = "支持任意 Windows 电脑的主板 Root Hub 与外置 USB 集线器物理端口";
            }
            else if (snap.IsConnected)
            {
                _lblDeviceTitle.Text = string.Format("当前接入：[{0}]  {1}", snap.RoleTag, snap.DeviceName);
                string diskInfo = snap.DiskNumbers.Count > 0
                    ? ("  |  磁盘：Harddisk" + string.Join(",", snap.DiskNumbers.ToArray()) +
                       (snap.DriveLetters.Count > 0 ? (" (" + string.Join(" ", snap.DriveLetters.ToArray()) + ")") : ""))
                    : string.Empty;
                string laneInfo = snap.OnCompanionPort ? ("  |  活跃通道：" + snap.ActiveLaneText) : string.Empty;
                _lblDeviceSpecs.Text = string.Format("VID:PID {0}  |  速率：{1}  |  总线地址 Addr={2}  |  状态：{3}{4}{5}",
                    snap.VidPid, snap.SpeedText, snap.DeviceAddress, snap.ConnectionStatusText, diskInfo, laneInfo);
            }
            else if (snap.IsTransient || snap.IsResetting)
            {
                _lblDeviceTitle.Text = "当前状态：" + snap.RoleTag;
                _lblDeviceSpecs.Text = string.Format("状态：{0}  |  等待设备完成总线握手...{1}",
                    snap.ConnectionStatusText, snap.OnCompanionPort ? ("  |  活跃通道：" + snap.ActiveLaneText) : string.Empty);
            }
            else if (snap.IsConnectionError)
            {
                _lblDeviceTitle.Text = "当前状态：⚠ 端口硬件连接异常";
                _lblDeviceSpecs.Text = string.Format("状态：{0}  |  {1}{2}",
                    snap.ConnectionStatusText, snap.HubError,
                    snap.OnCompanionPort ? ("  |  活跃通道：" + snap.ActiveLaneText) : string.Empty);
            }
            else
            {
                _lblDeviceTitle.Text = "当前接入：未插入设备（空闲待机监测中）";
                string portDetail = snap.HubAccessible
                    ? ("硬件在线 (Port #" + snap.PortNumber + " · " + snap.PortCapabilityText + ")")
                    : ("离线: " + snap.HubError);
                string pairInfo = snap.CompanionPortNumber > 0 ? ("  |  " + snap.CompanionText) : string.Empty;
                _lblDeviceSpecs.Text = string.Format("Hub 探针：{0}{1}  |  插入任意鼠标/U盘/读卡器将自动追踪健康度",
                    portDetail, pairInfo);
            }

            // Tray tooltip (WinForms NotifyIcon limit: 63 chars)
            string shortStatus = !snap.IsConfigured ? "未绑定"
                               : health == HealthLevel.Critical ? "异常"
                               : health == HealthLevel.Warning ? "预警" : "健康";
            string tip = string.Format("{0}[{1}] {2} 报错:{3}",
                Truncate(alias, 12),
                shortStatus,
                snap.IsConnected ? Truncate(snap.DeviceName, 16) : "空闲",
                diskErrs + drops);
            if (tip.Length > 62) tip = tip.Substring(0, 62);
            _trayIcon.Text = tip;

            // Metric cards
            _valDrops.Text = drops + " 次";
            _valDrops.ForeColor = drops > 0 ? Theme.AccentRed : Theme.AccentBlue;

            _valDiskErrors.Text = diskErrs + " 条";
            _valDiskErrors.ForeColor = diskErrs >= _engine.Config.DiskErrorCriticalThreshold
                ? Theme.AccentRed : (diskErrs > 0 ? Theme.AccentAmber : Theme.AccentGreen);

            _val7DayAnomalies.Text = sevenDayAnom + " 次";
            _val7DayAnomalies.ForeColor = sevenDayAnom >= 5 ? Theme.AccentRed : (sevenDayAnom > 0 ? Theme.AccentAmber : Theme.AccentGreen);

            UpdateStableDurationOnly();
        }

        private void UpdateStableDurationOnly()
        {
            TimeSpan? dur = _engine.GetStableDuration();
            if (dur.HasValue)
            {
                if (dur.Value.TotalHours >= 1)
                    _valStableTime.Text = string.Format("{0:D2}:{1:D2}:{2:D2}", (int)dur.Value.TotalHours, dur.Value.Minutes, dur.Value.Seconds);
                else
                    _valStableTime.Text = string.Format("{0:D2}分{1:D2}秒", dur.Value.Minutes, dur.Value.Seconds);
                _valStableTime.ForeColor = Theme.AccentGreen;
            }
            else
            {
                _valStableTime.Text = "空闲待机";
                _valStableTime.ForeColor = Theme.FgMuted;
            }
        }

        private void AutoFitDetailColumn()
        {
            if (_eventList == null || _eventList.Columns.Count < 4) return;
            int fixedWidth = _eventList.Columns[0].Width + _eventList.Columns[1].Width + _eventList.Columns[2].Width;
            // Reserve the full (DPI-scaled) vertical scrollbar plus breathing room. The old 24px allowance
            // was smaller than the scrollbar at 150-200% scaling, which produced a horizontal scrollbar.
            int reserve = SystemInformation.VerticalScrollBarWidth + 16;
            int remain = _eventList.ClientSize.Width - fixedWidth - reserve;
            if (remain > 200) _eventList.Columns[3].Width = remain;
        }

        private EventSeverity GetSelectedMinSeverity()
        {
            if (_cmbSeverity == null) return EventSeverity.Info;
            if (_cmbSeverity.SelectedIndex == 2) return EventSeverity.Critical;
            if (_cmbSeverity.SelectedIndex == 1) return EventSeverity.Warning;
            return EventSeverity.Info;
        }

        private bool MatchesCurrentFilter(MonitorEvent ev)
        {
            if (ev == null) return false;
            if (ev.Severity < (int)GetSelectedMinSeverity()) return false;
            string q = _txtSearch != null ? _txtSearch.Text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(q)) return true;

            return (ev.Message != null && ev.Message.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (ev.Category != null && ev.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                   (ev.DeviceName != null && ev.DeviceName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void RebuildEventList()
        {
            _eventList.BeginUpdate();
            try
            {
                _eventList.Items.Clear();
                List<MonitorEvent> list = _engine.GetEventsCopy(GetSelectedMinSeverity());
                int shown = 0;
                for (int i = list.Count - 1; i >= 0 && shown < 350; i--)
                {
                    if (!MatchesCurrentFilter(list[i])) continue;
                    _eventList.Items.Add(BuildListViewItem(list[i]));
                    shown++;
                }
            }
            finally
            {
                _eventList.EndUpdate();
            }
            AutoFitDetailColumn();
        }

        private void InsertEventRowAtTop(MonitorEvent ev)
        {
            _eventList.BeginUpdate();
            try
            {
                _eventList.Items.Insert(0, BuildListViewItem(ev));
                while (_eventList.Items.Count > 350)
                    _eventList.Items.RemoveAt(_eventList.Items.Count - 1);
            }
            finally
            {
                _eventList.EndUpdate();
            }
            AutoFitDetailColumn();
        }

        private ListViewItem BuildListViewItem(MonitorEvent ev)
        {
            string sevText = ev.SeverityEnum == EventSeverity.Critical ? "严重"
                           : ev.SeverityEnum == EventSeverity.Warning ? "警告" : "信息";
            var item = new ListViewItem(new[] { ev.Timestamp, sevText, ev.Category, ev.Message });
            if (ev.SeverityEnum == EventSeverity.Critical)
                item.ForeColor = Theme.AccentRed;
            else if (ev.SeverityEnum == EventSeverity.Warning)
                item.ForeColor = Theme.AccentAmber;
            else
                item.ForeColor = Theme.FgSecondary;
            return item;
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max - 1) + "…";
        }

        private static bool IsAutoStartEnabledForCurrentExe()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AutoStartValueName);
                    if (val == null) return false;
                    string expected = "\"" + Application.ExecutablePath + "\" --minimized";
                    return string.Equals(val.ToString().Trim(), expected, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        private static void SetAutoStart(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(AutoStartRegPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(AutoStartValueName, "\"" + exePath + "\" --minimized");
                    }
                    else
                    {
                        key.DeleteValue(AutoStartValueName, false);
                    }
                }
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _engine.StateChanged -= OnEngineStateChanged;
                _engine.EventRecorded -= OnEngineEventRecorded;
                _engine.AlertRaised -= OnEngineAlertRaised;

                try { if (_uiClockTimer != null) _uiClockTimer.Dispose(); } catch { }
                try { if (_deviceChangeDebounce != null) _deviceChangeDebounce.Dispose(); } catch { }
                try { if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); } } catch { }
                try { if (_trayMenu != null) _trayMenu.Dispose(); } catch { }
                try { if (_iconHealthy != null) _iconHealthy.Dispose(); } catch { }
                try { if (_iconWarning != null) _iconWarning.Dispose(); } catch { }
                try { if (_iconCritical != null) _iconCritical.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
