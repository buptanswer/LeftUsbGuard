using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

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
        private readonly Button _btnOk;

        private readonly Timer _detectTimer;
        private bool _detecting = false;
        private Dictionary<string, string> _baselineSignatures = new Dictionary<string, string>();
        private List<UsbPortSummary> _allPorts = new List<UsbPortSummary>();
        private UsbPortSummary _selectedPort = null;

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

            var btnRefresh = Theme.CreateButton("刷新列表", Theme.BtnSecondary, 88, 28);
            btnRefresh.Margin = new Padding(0);
            btnRefresh.Click += (s, e) => ReloadTopology(true);

            toolRow.Controls.Add(lblListHeader);
            toolRow.Controls.Add(_chkShowEmpty);
            toolRow.Controls.Add(_chkShowVirtual);
            toolRow.Controls.Add(btnRefresh);
            listPanel.Controls.Add(toolRow, 0, 0);

            _portList = new DarkListView { Dock = DockStyle.Fill };
            _portList.Columns.Add("所属 USB Hub / 控制器", 220);
            _portList.Columns.Add("端口", 68);
            _portList.Columns.Add("规格 / 速率", 125);
            _portList.Columns.Add("当前接入设备", 215);
            _portList.Columns.Add("VID:PID", 90);
            _portList.Columns.Add("PCI 物理路径", 220);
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

            _detectTimer = new Timer { Interval = 380 };
            _detectTimer.Tick += OnDetectTick;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ReloadTopology(true);
            FitLastColumn();
        }

        private void ReloadTopology(bool preserveSelection)
        {
            string prevKey = _selectedPort != null ? _selectedPort.Key : null;
            _allPorts.Clear();

            List<UsbHubSummary> hubs = NativeUsb.EnumerateAllUsbPorts();
            foreach (UsbHubSummary hub in hubs)
            {
                foreach (UsbPortSummary p in hub.Ports)
                {
                    _allPorts.Add(p);
                }
            }

            RebuildListView();

            // Select matching previous port or initial target port
            if (preserveSelection)
            {
                foreach (ListViewItem item in _portList.Items)
                {
                    var ps = item.Tag as UsbPortSummary;
                    if (ps == null) continue;
                    bool match = false;
                    if (!string.IsNullOrEmpty(prevKey) && ps.Key == prevKey)
                        match = true;
                    else if (string.IsNullOrEmpty(prevKey) && _initialTarget != null && _initialTarget.IsConfigured &&
                             ps.PortNumber == _initialTarget.PortNumber &&
                             (string.Equals(ps.HubLocationPathPci, _initialTarget.HubLocationPath, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(ps.HubInstanceId, _initialTarget.HubInstanceId, StringComparison.OrdinalIgnoreCase)))
                        match = true;

                    if (match)
                    {
                        item.Selected = true;
                        item.EnsureVisible();
                        break;
                    }
                }
            }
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
                    string portCol = "Port #" + p.PortNumber;
                    string devCol = p.IsConnected ? string.Format("{0} ({1})", p.DeviceName, p.RoleTag) : "空闲";
                    string pciCol = string.IsNullOrWhiteSpace(p.PortLocationPathPci) ? p.HubInstanceId : p.PortLocationPathPci;

                    var item = new ListViewItem(new[] { hubLabel, portCol, p.SpeedShortText, devCol, p.VidPid, pciCol });
                    item.Tag = p;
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

            // Snapshot baseline state of all ports
            ReloadTopology(false);
            _baselineSignatures.Clear();
            foreach (UsbPortSummary p in _allPorts)
            {
                _baselineSignatures[p.Key] = BuildPortSignature(p);
            }

            _detecting = true;
            _btnDetect.Text = "停止插拔定位...";
            _btnDetect.BackColor = Theme.BtnDanger;
            _lblDetectBanner.ForeColor = Theme.AccentAmber;
            _lblDetectBanner.Text = "正在监听所有 USB 端口变动... 请现在将任意 USB 设备（U盘、读卡器、鼠标接收器等）插入或拔出你想监控的物理端口！";
            _detectTimer.Start();
        }

        private void StopDetectMode(bool detected, UsbPortSummary matchedPort)
        {
            _detecting = false;
            _detectTimer.Stop();
            _btnDetect.Text = "开始插拔自动定位";
            _btnDetect.BackColor = Theme.BtnTeal;

            if (detected && matchedPort != null)
            {
                _lblDetectBanner.ForeColor = Theme.AccentGreen;
                _lblDetectBanner.Text = string.Format("✅ 已自动定位到变动端口：{0} Port #{1}（{2}），请确认下方名称后点击「锁定监控此端口」！",
                    matchedPort.HubDisplayName, matchedPort.PortNumber,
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

            List<UsbHubSummary> hubs = NativeUsb.EnumerateAllUsbPorts();
            UsbPortSummary changedPort = null;

            foreach (UsbHubSummary hub in hubs)
            {
                foreach (UsbPortSummary p in hub.Ports)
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
            }

            if (changedPort != null)
            {
                _chkShowEmpty.Checked = true;
                ReloadTopology(false);
                SelectPortByKey(changedPort.Key);
                StopDetectMode(true, changedPort);
            }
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

                if (_selectedPort != null && string.IsNullOrWhiteSpace(_txtAlias.Text))
                {
                    string speedTag = _selectedPort.PortSupportsUsb3 ? "USB 3.x" : "USB 2.0";
                    _txtAlias.Text = string.Format("{0} Port #{1} ({2})",
                        _selectedPort.IsRootHub ? "物理 USB 口" : "集线器口",
                        _selectedPort.PortNumber, speedTag);
                }
            }
            else
            {
                _selectedPort = null;
                _btnOk.Enabled = false;
            }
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
            int remain = _portList.ClientSize.Width - fixedW - 20;
            if (remain > 150) _portList.Columns[5].Width = remain;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _detectTimer.Stop();
            _detectTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
