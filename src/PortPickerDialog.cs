using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace LeftUsbGuard
{
    /// <summary>
    /// Interactive USB Host/Hub Port Browser + Live Plug/Unplug Auto-Detect Binding Wizard.
    /// Allows locking LeftUsbGuard to ANY physical USB port on ANY Windows PC.
    /// </summary>
    public class PortPickerDialog : Form
    {
        private readonly TargetPortConfig _initialTarget;
        private readonly DarkListView _portList;
        private readonly Label _lblDetectBanner;
        private readonly TextBox _txtAlias;
        private readonly CheckBox _chkShowEmpty;
        private readonly CheckBox _chkShowVirtual;
        private readonly Button _btnDetect;
        private readonly Button _btnRefresh;
        private readonly Button _btnOk;

        private readonly WinFormsTimer _detectTimer;
        private bool _detecting = false;
        private bool _aliasDirty = false;
        private bool _suppressAliasChange = false;
        private int _scanInProgress = 0;
        private Dictionary<string, string> _baselineSignatures = new Dictionary<string, string>();
        private List<UsbPortSummary> _allPorts = new List<UsbPortSummary>();
        private UsbPortSummary _selectedPort = null;

        private delegate void TopologyScanCompleted(List<UsbHubSummary> hubs, Exception error);

        public TargetPortConfig SelectedTarget { get; private set; }

        public PortPickerDialog(TargetPortConfig currentTarget)
        {
            _initialTarget = currentTarget;

            Text = "选择 / 锁定监控物理 USB 端口";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Size = new Size(920, 600);
            MinimumSize = new Size(760, 480);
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
                Padding = new Padding(14),
                BackColor = Theme.BgApp
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Top instructions / live detect banner
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // Port table
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Alias editor
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // Action buttons

            // 1. Live Detect Banner Card
            var topCard = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Theme.BgCard,
                Padding = new Padding(12, 10, 12, 10),
                Margin = new Padding(0, 0, 0, 10)
            };
            topCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            topCard.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblDetectBanner = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ForeColor = Theme.FgSecondary,
                Text = "不知道目标物理口对应哪个编号？点击右侧「插拔自动定位」，然后把任意 U 盘/鼠标接收器插入或拔出你想监控的接口，软件会自动高亮锁定该物理口！",
                Margin = new Padding(0, 3, 12, 0)
            };

            _btnDetect = Theme.CreateButton("开始插拔自动定位", Theme.BtnTeal, 150, 34);
            _btnDetect.Margin = new Padding(0);
            _btnDetect.Click += (s, e) => ToggleDetectMode();

            topCard.Controls.Add(_lblDetectBanner, 0, 0);
            topCard.Controls.Add(_btnDetect, 1, 0);
            root.Controls.Add(topCard, 0, 0);

            // 2. Port List Container
            var listPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Theme.BgCard,
                Padding = new Padding(10),
                Margin = new Padding(0, 0, 0, 10)
            };
            listPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            listPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            listPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var toolRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 6)
            };
            var lblListHeader = new Label
            {
                AutoSize = true,
                Text = "本机所有 USB 集线器与物理端口：",
                Font = Theme.FontBodyBold,
                ForeColor = Theme.FgPrimary,
                Padding = new Padding(0, 5, 16, 0)
            };
            _chkShowEmpty = new CheckBox
            {
                AutoSize = true,
                Text = "显示空闲端口",
                ForeColor = Theme.FgSecondary,
                Checked = true,
                Padding = new Padding(0, 3, 12, 0)
            };
            _chkShowEmpty.CheckedChanged += (s, e) => RebuildListView();

            _chkShowVirtual = new CheckBox
            {
                AutoSize = true,
                Text = "显示虚拟 USB Hub",
                ForeColor = Theme.FgMuted,
                Checked = false,
                Padding = new Padding(0, 3, 12, 0)
            };
            _chkShowVirtual.CheckedChanged += (s, e) => RebuildListView();

            _btnRefresh = Theme.CreateButton("刷新列表", Theme.BtnSecondary, 88, 28);
            _btnRefresh.Margin = new Padding(0);
            _btnRefresh.Click += (s, e) => RefreshTopologyFromButton();

            toolRow.Controls.Add(lblListHeader);
            toolRow.Controls.Add(_chkShowEmpty);
            toolRow.Controls.Add(_chkShowVirtual);
            toolRow.Controls.Add(_btnRefresh);
            listPanel.Controls.Add(toolRow, 0, 0);

            _portList = new DarkListView { Dock = DockStyle.Fill, ShowItemToolTips = true };
            _portList.Columns.Add("所属 USB Hub", 190);
            _portList.Columns.Add("端口 ⇄ 配对", 92);
            _portList.Columns.Add("接口规格 / 速率", 140);
            _portList.Columns.Add("当前接入设备", 180);
            _portList.Columns.Add("VID:PID", 82);
            _portList.Columns.Add("PCI 物理路径", 190);
            _portList.SelectedIndexChanged += OnSelectionChanged;
            _portList.DoubleClick += (s, e) => ConfirmSelection();
            _portList.Resize += (s, e) => FitLastColumn();
            listPanel.Controls.Add(_portList, 0, 1);

            root.Controls.Add(listPanel, 0, 1);

            // 3. Custom Alias Bar
            var aliasRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Theme.BgCard,
                Padding = new Padding(12, 8, 12, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            aliasRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            aliasRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var lblAlias = new Label
            {
                AutoSize = true,
                Text = "自定义端口名称（如「左侧 USB 2.0」「右侧 USB 3.2」）：",
                ForeColor = Theme.FgSecondary,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 10, 0)
            };
            _txtAlias = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgInput,
                ForeColor = Theme.FgPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.FontBody,
                Text = currentTarget != null && currentTarget.IsConfigured ? currentTarget.EffectiveAlias : string.Empty
            };
            _txtAlias.TextChanged += (s, e) =>
            {
                if (!_suppressAliasChange) _aliasDirty = true;
            };
            aliasRow.Controls.Add(lblAlias, 0, 0);
            aliasRow.Controls.Add(_txtAlias, 1, 0);
            root.Controls.Add(aliasRow, 0, 2);

            // 4. Footer Buttons
            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                Margin = new Padding(0)
            };

            var btnCancel = Theme.CreateButton("取消", Theme.BtnSecondary, 92, 34);
            btnCancel.Margin = new Padding(0);
            btnCancel.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            _btnOk = Theme.CreateButton("锁定监控此端口", Theme.BtnPrimary, 140, 34);
            _btnOk.Enabled = false;
            _btnOk.Margin = new Padding(0, 0, 8, 0);
            _btnOk.Click += (s, e) => ConfirmSelection();

            footer.Controls.Add(btnCancel);
            footer.Controls.Add(_btnOk);
            root.Controls.Add(footer, 0, 3);

            Controls.Add(root);

            _detectTimer = new WinFormsTimer { Interval = 380 };
            _detectTimer.Tick += OnDetectTick;

            Theme.ApplyHighDpiScale(this);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitLastColumn();
            BeginTopologyScan((hubs, error) =>
            {
                if (error != null) ShowScanError(error);
                else ApplyTopology(hubs, true);
            });
        }

        private bool BeginTopologyScan(TopologyScanCompleted onCompleted)
        {
            if (Interlocked.CompareExchange(ref _scanInProgress, 1, 0) != 0)
                return false;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<UsbHubSummary> hubs = null;
                Exception error = null;
                try
                {
                    hubs = NativeUsb.EnumerateAllUsbPorts();
                }
                catch (Exception ex)
                {
                    error = ex;
                    hubs = new List<UsbHubSummary>();
                }

                try
                {
                    if (IsDisposed || !IsHandleCreated)
                    {
                        Interlocked.Exchange(ref _scanInProgress, 0);
                        return;
                    }

                    BeginInvoke((Action)(() =>
                    {
                        Interlocked.Exchange(ref _scanInProgress, 0);
                        if (IsDisposed) return;
                        if (onCompleted != null) onCompleted(hubs, error);
                    }));
                }
                catch
                {
                    Interlocked.Exchange(ref _scanInProgress, 0);
                }
            });
            return true;
        }

        private void RefreshTopologyFromButton()
        {
            if (_btnRefresh == null || !_btnRefresh.Enabled) return;
            _btnRefresh.Enabled = false;
            _btnRefresh.Text = "刷新中...";
            bool started = BeginTopologyScan((hubs, error) =>
            {
                _btnRefresh.Enabled = true;
                _btnRefresh.Text = "刷新列表";
                if (_detecting) StopDetectMode(false, null);
                if (error != null)
                {
                    ShowScanError(error);
                    return;
                }
                ApplyTopology(hubs, true);
            });
            if (!started)
            {
                _btnRefresh.Enabled = true;
                _btnRefresh.Text = "刷新列表";
            }
        }

        private void ApplyTopology(List<UsbHubSummary> hubs, bool preserveSelection)
        {
            string prevKey = _selectedPort != null ? _selectedPort.Key : null;
            _allPorts.Clear();
            if (hubs != null)
            {
                foreach (UsbHubSummary hub in hubs)
                {
                    foreach (UsbPortSummary p in hub.Ports)
                        _allPorts.Add(p);
                }
            }

            RebuildListView();

            if (!preserveSelection)
            {
                FitLastColumn();
                return;
            }
            foreach (ListViewItem item in _portList.Items)
            {
                var ps = item.Tag as UsbPortSummary;
                if (ps == null) continue;
                bool match = !string.IsNullOrEmpty(prevKey)
                    ? ps.Key == prevKey
                    : IsInitialTarget(ps);
                if (match)
                {
                    item.Selected = true;
                    item.EnsureVisible();
                    break;
                }
            }
            FitLastColumn();
        }

        private bool IsInitialTarget(UsbPortSummary ps)
        {
            return ps != null && _initialTarget != null && _initialTarget.IsConfigured &&
                   ps.PortNumber == _initialTarget.PortNumber &&
                   (string.Equals(ps.HubLocationPathPci, _initialTarget.HubLocationPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ps.HubInstanceId, _initialTarget.HubInstanceId, StringComparison.OrdinalIgnoreCase));
        }

        private void ShowScanError(Exception ex)
        {
            _lblDetectBanner.ForeColor = Theme.AccentAmber;
            _lblDetectBanner.Text = "读取 USB 拓扑失败：" + (ex != null ? ex.Message : "未知错误");
        }

        private static List<UsbPortSummary> FlattenPorts(List<UsbHubSummary> hubs)
        {
            var ports = new List<UsbPortSummary>();
            if (hubs == null) return ports;
            foreach (UsbHubSummary hub in hubs)
                ports.AddRange(hub.Ports);
            return ports;
        }

        private void RebuildListView()
        {
            _portList.BeginUpdate();
            try
            {
                _portList.Items.Clear();
                foreach (UsbPortSummary p in _allPorts)
                {
                    if (p.IsVirtualHub && !_chkShowVirtual.Checked) continue;
                    if (!_chkShowEmpty.Checked && !p.IsConnected) continue;

                    string hubLabel = p.IsRootHub ? "[主板] " + p.HubDisplayName : "[外置] " + p.HubDisplayName;
                    string portCol = p.CompanionPortNumber > 0
                        ? string.Format("#{0} ⇄ #{1}", p.PortNumber, p.CompanionPortNumber)
                        : "Port #" + p.PortNumber;
                    string specCol = p.IsConnected
                        ? p.ConnectorText + " · " + p.SpeedShortText
                        : p.ConnectorText;
                    string devCol = p.IsConnected ? string.Format("{0} ({1})", p.DeviceName, p.RoleTag) : "空闲";
                    string pciCol = string.IsNullOrWhiteSpace(p.PortLocationPathPci) ? p.HubInstanceId : p.PortLocationPathPci;

                    var item = new ListViewItem(new[] { hubLabel, portCol, specCol, devCol, p.VidPid, pciCol });
                    item.Tag = p;
                    string tip = "Hub：" + p.HubDisplayName;
                    if (!string.IsNullOrWhiteSpace(p.HubControllerName))
                        tip += Environment.NewLine + "控制器：" + p.HubControllerName;
                    tip += Environment.NewLine + "端口：" +
                           (p.CompanionPortNumber > 0 ? p.CompanionText : "Port #" + p.PortNumber);
                    tip += Environment.NewLine + "接入：" +
                           (p.IsConnected ? p.DeviceName + "（" + p.RoleTag + "）" : "空闲");
                    tip += Environment.NewLine + "PCI：" + pciCol;
                    item.ToolTipText = tip;
                    if (p.IsConnected)
                        item.ForeColor = p.DeviceIsHub ? Theme.AccentBlue : Theme.AccentGreen;
                    else
                        item.ForeColor = Theme.FgMuted;

                    _portList.Items.Add(item);
                }
            }
            finally
            {
                _portList.EndUpdate();
            }
        }

        private void ToggleDetectMode()
        {
            if (_detecting)
            {
                StopDetectMode(false, null);
                return;
            }

            if (!_btnDetect.Enabled) return;
            _btnDetect.Enabled = false;
            _btnDetect.Text = "正在读取拓扑...";

            bool started = BeginTopologyScan((hubs, error) =>
            {
                if (IsDisposed) return;
                _btnDetect.Enabled = true;
                _btnDetect.Text = "开始插拔自动定位";
                if (error != null)
                {
                    ShowScanError(error);
                    return;
                }

                // Build the baseline from one fresh topology snapshot, entirely off the UI thread.
                ApplyTopology(hubs, true);
                _baselineSignatures.Clear();
                foreach (UsbPortSummary p in _allPorts)
                    _baselineSignatures[p.Key] = BuildPortSignature(p);

                _detecting = true;
                _btnDetect.Text = "停止插拔定位...";
                _btnDetect.BackColor = Theme.BtnDanger;
                _lblDetectBanner.ForeColor = Theme.AccentAmber;
                _lblDetectBanner.Text = "正在监听所有 USB 端口变动... 请现在将任意 USB 设备（U盘、读卡器、鼠标接收器等）插入或拔出你想监控的物理端口！";
                _detectTimer.Start();
            });

            if (!started)
            {
                _btnDetect.Enabled = true;
                _btnDetect.Text = "开始插拔自动定位";
            }
        }

        private void StopDetectMode(bool detected, UsbPortSummary matchedPort)
        {
            _detecting = false;
            _detectTimer.Stop();
            _btnDetect.Enabled = true;
            _btnDetect.Text = "开始插拔自动定位";
            _btnDetect.BackColor = Theme.BtnTeal;

            if (detected && matchedPort != null)
            {
                _lblDetectBanner.ForeColor = Theme.AccentGreen;
                string pairText = matchedPort.CompanionPortNumber > 0
                    ? ("，配对 Port #" + matchedPort.CompanionPortNumber)
                    : string.Empty;
                _lblDetectBanner.Text = string.Format("✅ 已自动定位到变动端口：{0} Port #{1}{2}（{3}），请确认下方名称后点击「锁定监控此端口」！",
                    matchedPort.HubDisplayName, matchedPort.PortNumber, pairText,
                    matchedPort.IsConnected ? ("当前设备: " + matchedPort.DeviceName) : "刚刚拔出设备");
            }
            else
            {
                _lblDetectBanner.ForeColor = Theme.FgSecondary;
                _lblDetectBanner.Text = "不知道目标物理口对应哪个编号？点击右侧「插拔自动定位」，然后把任意 U 盘/鼠标接收器插入或拔出你想监控的接口，软件会自动高亮锁定该物理口！";
            }
        }

        private void OnDetectTick(object sender, EventArgs e)
        {
            if (!_detecting) return;

            // Enumeration takes tens of milliseconds and used to block the UI every 380 ms. Scan on a
            // worker thread and only marshal the completion callback back to the dialog.
            bool started = BeginTopologyScan((hubs, error) =>
            {
                if (!_detecting || IsDisposed) return;
                if (error != null)
                {
                    StopDetectMode(false, null);
                    ShowScanError(error);
                    return;
                }

                UsbPortSummary changedPort = null;
                foreach (UsbPortSummary p in FlattenPorts(hubs))
                {
                    string sig = BuildPortSignature(p);
                    string oldSig;
                    if (_baselineSignatures.TryGetValue(p.Key, out oldSig))
                    {
                        if (sig != oldSig)
                        {
                            // Prefer non-hub leaf ports if multiple ports changed simultaneously
                            if (changedPort == null || (changedPort.DeviceIsHub && !p.DeviceIsHub))
                                changedPort = p;
                        }
                    }
                    else if (p.IsConnected)
                    {
                        changedPort = p;
                    }
                }

                if (changedPort != null)
                {
                    _chkShowEmpty.Checked = true;
                    ApplyTopology(hubs, false);
                    SelectPortByKey(changedPort.Key);
                    StopDetectMode(true, changedPort);
                }
            });
            if (!started) return; // a previous scan is still running; the timer will retry
        }

        private void SelectPortByKey(string key)
        {
            foreach (ListViewItem item in _portList.Items)
            {
                var ps = item.Tag as UsbPortSummary;
                if (ps != null && ps.Key == key)
                {
                    item.Selected = true;
                    item.Focused = true;
                    item.EnsureVisible();
                    break;
                }
            }
        }

        private static string BuildPortSignature(UsbPortSummary p)
        {
            return string.Format("{0}|{1}|{2}", p.ConnectionStatus, p.VidPid, p.DeviceAddress);
        }

        private void OnSelectionChanged(object sender, EventArgs e)
        {
            if (_portList.SelectedItems.Count > 0)
            {
                _selectedPort = _portList.SelectedItems[0].Tag as UsbPortSummary;
                _btnOk.Enabled = _selectedPort != null;

                if (_selectedPort != null && !_aliasDirty)
                    ApplyAliasForSelection(_selectedPort);
            }
            else
            {
                _selectedPort = null;
                _btnOk.Enabled = false;
            }
        }

        private void ApplyAliasForSelection(UsbPortSummary ps)
        {
            string alias = null;
            if (IsInitialTarget(ps) && _initialTarget != null &&
                !string.IsNullOrWhiteSpace(_initialTarget.DisplayAlias))
            {
                alias = _initialTarget.DisplayAlias.Trim();
            }
            if (string.IsNullOrWhiteSpace(alias))
            {
                string speedTag = (ps.PortSupportsUsb3 ? "USB 3.x" : "USB 2.0") +
                                  (ps.IsTypeC ? " Type-C" : string.Empty);
                alias = string.Format("{0} Port #{1} ({2})",
                    ps.IsRootHub ? "物理 USB 口" : "集线器口", ps.PortNumber, speedTag);
            }

            _suppressAliasChange = true;
            _txtAlias.Text = alias;
            _suppressAliasChange = false;
        }

        private void ConfirmSelection()
        {
            if (_selectedPort == null) return;
            SelectedTarget = _selectedPort.ToTargetConfig(_txtAlias.Text);
            DialogResult = DialogResult.OK;
            Close();
        }

        private void FitLastColumn()
        {
            if (_portList.Columns.Count < 6) return;
            int fixedW = 0;
            for (int i = 0; i < 5; i++) fixedW += _portList.Columns[i].Width;
            int remain = _portList.ClientSize.Width - fixedW - 20 - SystemInformation.VerticalScrollBarWidth;
            if (remain > 90) _portList.Columns[5].Width = remain;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _detectTimer.Stop();
            _detectTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
