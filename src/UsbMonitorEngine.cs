using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace LeftUsbGuard
{
    public class AlertEventArgs : EventArgs
    {
        public EventSeverity Severity;
        public string Title;
        public string Body;
    }

    public class UsbMonitorEngine : IDisposable
    {
        private class PendingEvent
        {
            public EventSeverity Severity;
            public string Category;
            public string DeviceName;
            public string Message;
            public int Count;
            public bool CanAlert;
            public string AlertKey;
        }

        private readonly object _sync = new object();
        private readonly object _probeLock = new object();

        private AppConfig _config;
        private readonly List<MonitorEvent> _events = new List<MonitorEvent>();
        private readonly HashSet<int> _internalDisks = new HashSet<int>();
        private readonly HashSet<int> _activeTargetDisks = new HashSet<int>();
        private readonly Dictionary<int, DateTime> _recentTargetDisks = new Dictionary<int, DateTime>();
        private readonly List<DateTime> _recentDisconnectTimes = new List<DateTime>();
        private readonly Dictionary<string, DateTime> _alertCooldowns = new Dictionary<string, DateTime>();

        private PortSnapshot _current = new PortSnapshot();
        private DateTime? _connectedSince = null;
        private string _lastDisconnectedVidPid = string.Empty;
        private string _lastDisconnectedName = string.Empty;
        private DateTime _lastDisconnectedAt = DateTime.MinValue;
        private bool _lastDisconnectedWasHid = false;
        private DateTime _lastTargetStorageSeenAt = DateTime.MinValue;
        private bool _reportedDowngradeForCurrent = false;
        private string _lastProblemSignature = string.Empty;
        private int _lastConnectionErrorStatus = 0;
        private DateTime? _enumeratingSince = null;
        private bool _reportedEnumHang = false;
        private bool _reportedResetting = false;
        private bool _resetEpisodeReported = false;

        // Power / Sleep-Resume grace period (prevents false alarms on Modern Standby wake)
        private bool _isSuspended = false;
        private DateTime _resumeGraceUntil = DateTime.MinValue;

        private HealthLevel _currentHealth = HealthLevel.Healthy;

        // Burst aggregation for high-frequency disk events (51 / 11 / 153 / 157 / 7 / 15)
        private int _pendingDisk51Count = 0;
        private int _pendingDisk11Count = 0;
        private int _pendingDisk153Count = 0;
        private int _pendingDisk157Count = 0;
        private int _pendingDiskOtherCount = 0;
        private string _pendingDiskTarget = string.Empty;
        private string _pendingDiskDeviceName = string.Empty;
        private DateTime _lastDiskFlushAt = DateTime.MinValue;

        private int _sessionDropCount = 0;
        private int _sessionDiskErrorCount = 0;

        private EventLogWatcher _systemWatcher;
        private Timer _pollTimer;
        private Timer _burstFlushTimer;
        private Timer _delayedDiskMapTimer;
        private bool _powerSubscribed = false;
        private bool _disposed = false;

        private static readonly Regex HarddiskRegex = new Regex(@"\\Device\\Harddisk(\d+)\\", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HarddiskLooseRegex = new Regex(@"Harddisk(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DiskTextRegex = new Regex(@"\bDisk\s+(\d+)\b|(?:磁盘|磁碟)\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex VidRegex = new Regex(@"VID[_:\s]?([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PidRegex = new Regex(@"PID[_:\s]?([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public event EventHandler StateChanged;
        public event EventHandler<MonitorEvent> EventRecorded;
        public event EventHandler<AlertEventArgs> AlertRaised;

        public AppConfig Config
        {
            get
            {
                lock (_sync) { return _config.Clone(); }
            }
        }

        public TargetPortConfig TargetPort
        {
            get
            {
                lock (_sync)
                {
                    return _config.TargetPort != null ? _config.TargetPort.Clone() : null;
                }
            }
        }

        public UsbMonitorEngine(AppConfig config)
        {
            _config = config ?? new AppConfig();
            _config.Normalize();
        }

        public void Start()
        {
            // Auto-detect default target port on first run if none configured
            bool saveNeeded = false;
            lock (_sync)
            {
                if (_config.TargetPort == null || !_config.TargetPort.IsConfigured)
                {
                    TargetPortConfig detected = NativeUsb.TryAutoDetectDefaultTarget();
                    if (detected != null)
                    {
                        _config.TargetPort = detected;
                        saveNeeded = true;
                    }
                }
            }
            if (saveNeeded) AppStorage.SaveConfig(Config);

            // Load 30-day event history
            List<MonitorEvent> loaded = AppStorage.LoadRecentEvents(30);
            lock (_sync)
            {
                _events.Clear();
                _events.AddRange(loaded);
                _currentHealth = HealthLevel.Healthy;
            }

            // Cache internal non-USB disks (NVMe / SATA) using fast Win32 SetupDi + IOCTL
            RefreshInternalDiskCache();

            // Subscribe to Windows Sleep / Wake events to avoid Modern Standby false alarms
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _powerSubscribed = true;
            }
            catch { }

            // Initial hardware probe
            ProbePort(true, "启动自检");

            // Start real-time Windows System Event Log watcher (no Admin needed)
            StartEventLogWatcher();

            // Lightweight hardware heartbeat
            int pollMs = Config.PollIntervalMs;
            _pollTimer = new Timer(_ => ProbePort(false, "定时心跳", true), null, pollMs, pollMs);

            // 2-second burst aggregator for disk error floods
            _burstFlushTimer = new Timer(_ => FlushDiskErrorBurst(), null, 2000, 2000);
        }

        private void RefreshInternalDiskCache()
        {
            try
            {
                HashSet<int> internals = NativeUsb.GetInternalDiskIndices();
                lock (_sync)
                {
                    _internalDisks.Clear();
                    foreach (int d in internals) _internalDisks.Add(d);
                }
            }
            catch { }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.Mode == PowerModes.Suspend)
            {
                lock (_sync) { _isSuspended = true; }
            }
            else if (e.Mode == PowerModes.Resume)
            {
                lock (_sync)
                {
                    _isSuspended = false;
                    _resumeGraceUntil = DateTime.Now.AddSeconds(10);
                }
                RecordEvent(EventSeverity.Info, "电源状态", GetPortAlias(),
                    "检测到系统从睡眠/待机唤醒，已启用 10 秒总线恢复宽限期以过滤正常重枚举。", 1, false);
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Thread.Sleep(1500);
                    if (!_disposed) ProbePort(true, "唤醒自检");
                });
            }
        }

        public void SetTargetPort(TargetPortConfig newTarget)
        {
            if (newTarget == null || !newTarget.IsConfigured) return;

            TargetPortConfig cloned = newTarget.Clone();
            lock (_sync)
            {
                _config.TargetPort = cloned;
                _activeTargetDisks.Clear();
                _recentTargetDisks.Clear();
                _recentDisconnectTimes.Clear();
                _connectedSince = null;
                _lastDisconnectedVidPid = string.Empty;
                _lastDisconnectedName = string.Empty;
                _lastDisconnectedAt = DateTime.MinValue;
                _lastDisconnectedWasHid = false;
                _lastTargetStorageSeenAt = DateTime.MinValue;
                _reportedDowngradeForCurrent = false;
                _lastProblemSignature = string.Empty;
                _lastConnectionErrorStatus = 0;
                _enumeratingSince = null;
                _reportedEnumHang = false;
                _reportedResetting = false;
                _resetEpisodeReported = false;
                _pendingDisk51Count = 0;
                _pendingDisk11Count = 0;
                _pendingDisk153Count = 0;
                _pendingDisk157Count = 0;
                _pendingDiskOtherCount = 0;
                _pendingDiskTarget = string.Empty;
                _pendingDiskDeviceName = string.Empty;
                _lastDiskFlushAt = DateTime.MinValue;
                _alertCooldowns.Clear();
                _sessionDropCount = 0;
                _sessionDiskErrorCount = 0;
                _current = new PortSnapshot();
                _currentHealth = HealthLevel.Healthy;
            }

            AppStorage.SaveConfig(Config);
            RecordEvent(EventSeverity.Info, "切换端口", cloned.EffectiveAlias,
                string.Format("监控目标已切换至 [{0}]（{1}）", cloned.EffectiveAlias, cloned.ShortLocationText),
                1, false);

            ThreadPool.QueueUserWorkItem(_ => ProbePort(true, "切换端口"));
        }

        public void ApplyConfig(AppConfig updated)
        {
            if (updated == null) return;
            updated.Normalize();
            int pollMs;
            lock (_sync)
            {
                updated.TargetPort = _config.TargetPort != null ? _config.TargetPort.Clone() : updated.TargetPort;
                _config = updated.Clone();
                pollMs = _config.PollIntervalMs;
            }
            AppStorage.SaveConfig(Config);
            try
            {
                if (_pollTimer != null) _pollTimer.Change(pollMs, pollMs);
            }
            catch { }
            RaiseStateChanged();
        }

        public void TriggerDeviceChangeProbe()
        {
            if (_disposed) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                ProbePort(true, "PnP变动");
                lock (_sync)
                {
                    if (_disposed) return;
                    if (_delayedDiskMapTimer != null) _delayedDiskMapTimer.Dispose();
                    _delayedDiskMapTimer = new Timer(__ => ProbePort(true, "延迟复检"), null, 950, Timeout.Infinite);
                }
            });
        }

        public void ManualCheckNow()
        {
            if (_disposed) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                RefreshInternalDiskCache();
                ProbePort(true, "手动自检");
                PortSnapshot snap = GetSnapshot();
                string alias = GetPortAlias();
                string lanePart = snap.OnCompanionPort ? ("，活动通道 " + snap.ActiveLaneText) : string.Empty;
                string pairPart = snap.CompanionPortNumber > 0 ? ("，物理配对 " + snap.CompanionText) : string.Empty;
                string detail;
                if (!snap.IsConfigured)
                {
                    detail = "手动自检：尚未绑定物理 USB 端口，请点击「选择/切换端口」完成绑定。";
                }
                else if (snap.IsConnected)
                {
                    string diskPart = snap.DiskNumbers.Count > 0
                        ? ("，磁盘 Harddisk" + string.Join(",", snap.DiskNumbers.ToArray()))
                        : string.Empty;
                    detail = string.Format("手动自检完成：[{0}] 当前接入 [{1}] ({2})，类型 {3}，速率 {4}，状态 {5}{6}{7}{8}",
                        alias, snap.DeviceName, snap.VidPid, snap.RoleTag, snap.SpeedText, snap.ConnectionStatusText,
                        diskPart, lanePart, pairPart);
                }
                else if (snap.IsConnectionError)
                {
                    detail = string.Format("手动自检完成：[{0}] 报告硬件连接异常：{1}", alias, snap.ConnectionStatusText);
                }
                else
                {
                    detail = string.Format("手动自检完成：[{0}] 当前空闲，Hub 探针状态：{1}{2}",
                        alias, snap.HubAccessible ? ("硬件可读 (" + snap.PortCapabilityText + ")") : snap.HubError, pairPart);
                }
                RecordEvent(EventSeverity.Info, "自检", snap.DeviceName, detail, 1, false);
            });
        }

        public void ClearCurrentAlert()
        {
            lock (_sync)
            {
                _currentHealth = HealthLevel.Healthy;
                _lastConnectionErrorStatus = 0;
                _reportedEnumHang = false;
                _reportedResetting = false;
            }
            RaiseStateChanged();
        }

        public void ResetSessionCounters()
        {
            lock (_sync)
            {
                _sessionDropCount = 0;
                _sessionDiskErrorCount = 0;
                _currentHealth = HealthLevel.Healthy;
                _lastConnectionErrorStatus = 0;
                _resetEpisodeReported = false;
            }
            RaiseStateChanged();
        }

        public void ClearHistory()
        {
            lock (_sync)
            {
                _events.Clear();
            }
            AppStorage.ClearAllEvents();
            RaiseStateChanged();
        }

        public PortSnapshot GetSnapshot()
        {
            lock (_sync) { return _current; }
        }

        public HealthLevel GetHealthLevel()
        {
            lock (_sync) { return _currentHealth; }
        }

        public TimeSpan? GetStableDuration()
        {
            lock (_sync)
            {
                if (_connectedSince.HasValue && _current.IsConnected)
                    return DateTime.Now - _connectedSince.Value;
                return null;
            }
        }

        public void GetStats(out int sessionDrops, out int sessionDiskErrors, out int sevenDayAnomalies, out int sevenDayDiskErrors)
        {
            DateTime cutoff = DateTime.Now.AddDays(-7);
            lock (_sync)
            {
                sessionDrops = _sessionDropCount;
                sessionDiskErrors = _sessionDiskErrorCount;
                sevenDayAnomalies = 0;
                sevenDayDiskErrors = 0;
                foreach (MonitorEvent e in _events)
                {
                    if (e.ParsedTime >= cutoff && e.Severity >= (int)EventSeverity.Warning)
                    {
                        sevenDayAnomalies++;
                        if (e.Category == "存储I/O错误")
                            sevenDayDiskErrors += Math.Max(1, e.Count);
                    }
                }
            }
        }

        public List<MonitorEvent> GetEventsCopy(EventSeverity minSeverity)
        {
            lock (_sync)
            {
                if (minSeverity <= EventSeverity.Info)
                    return new List<MonitorEvent>(_events);
                return _events.Where(e => e.Severity >= (int)minSeverity).ToList();
            }
        }

        public string ExportDiagnosticReport()
        {
            TargetPortConfig target = TargetPort;
            PortSnapshot snap = GetSnapshot();
            HealthLevel health = GetHealthLevel();
            int drops, diskErrs, sevenDayAnom, sevenDayDisk;
            GetStats(out drops, out diskErrs, out sevenDayAnom, out sevenDayDisk);
            List<MonitorEvent> events = GetEventsCopy(EventSeverity.Info);
            return AppStorage.BuildDiagnosticReport(target, snap, health, drops, diskErrs, sevenDayAnom, sevenDayDisk, events);
        }

        private string GetPortAlias()
        {
            lock (_sync)
            {
                return _config.TargetPort != null ? _config.TargetPort.EffectiveAlias : "目标 USB 口";
            }
        }

        private void StartEventLogWatcher()
        {
            try
            {
                string xpath =
                    "*[System[" +
                    "(Provider[@Name='disk'] and (EventID=51 or EventID=11 or EventID=7 or EventID=15 or EventID=153 or EventID=157)) " +
                    "or (Provider[@Name='USBSTOR'] and Level<=3) " +
                    "or (Provider[@Name='Microsoft-Windows-USB-USBHUB3'] and Level<=3) " +
                    "or (Provider[@Name='Microsoft-Windows-USB-USBXHCI'] and Level<=3) " +
                    "or (Provider[@Name='Microsoft-Windows-USB-UCX'] and Level<=3)" +
                    "]]";

                var query = new EventLogQuery("System", PathType.LogName, xpath);
                _systemWatcher = new EventLogWatcher(query);
                _systemWatcher.EventRecordWritten += OnSystemEventWritten;
                _systemWatcher.Enabled = true;
            }
            catch (Exception ex)
            {
                RecordEvent(EventSeverity.Warning, "监控引擎", "系统日志",
                    "无法订阅 Windows 系统日志：" + ex.Message, 1, false);
            }
        }

        private void OnSystemEventWritten(object sender, EventRecordWrittenEventArgs e)
        {
            if (_disposed || e.EventRecord == null) return;
            try
            {
                using (EventRecord rec = e.EventRecord)
                {
                    string provider = rec.ProviderName ?? string.Empty;
                    int id = rec.Id;
                    if (provider.Equals("disk", StringComparison.OrdinalIgnoreCase))
                    {
                        // Event 51/11 messages usually contain the device path, but 153/157/158 messages
                        // may only say "Disk N". The path is always available in the first event property,
                        // so try that first and avoid formatting the full description when it succeeds.
                        var propertyStrings = new List<string>();
                        try
                        {
                            if (rec.Properties != null)
                            {
                                int examined = 0;
                                foreach (EventProperty property in rec.Properties)
                                {
                                    if (++examined > 16) break;
                                    if (property != null && property.Value is string)
                                        propertyStrings.Add((string)property.Value);
                                }
                            }
                        }
                        catch { }

                        int diskIndex = ExtractDiskIndex(propertyStrings, null);
                        if (diskIndex < 0)
                        {
                            string diskMessage = string.Empty;
                            try { diskMessage = rec.FormatDescription() ?? string.Empty; } catch { }
                            diskIndex = ExtractDiskIndex(null, diskMessage);
                        }
                        HandleDiskSystemEvent(id, diskIndex);
                    }
                    else
                    {
                        string msg = string.Empty;
                        try { msg = rec.FormatDescription() ?? string.Empty; } catch { }
                        HandleUsbSystemEvent(provider, id, msg);
                    }
                }
            }
            catch { }
        }

        internal static int ExtractDiskIndex(IEnumerable<string> propertyValues, string message)
        {
            if (propertyValues != null)
            {
                int examined = 0;
                foreach (string value in propertyValues)
                {
                    if (++examined > 16) break;
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    int index = TryParseDiskIndexFromPath(value);
                    if (index >= 0) return index;
                }
            }

            if (!string.IsNullOrWhiteSpace(message))
            {
                int index = TryParseDiskIndexFromPath(message);
                if (index >= 0) return index;

                Match m = DiskTextRegex.Match(message);
                if (m.Success)
                {
                    string value = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    int parsed;
                    if (int.TryParse(value, out parsed)) return parsed;
                }
            }

            return -1;
        }

        private static int TryParseDiskIndexFromPath(string text)
        {
            if (string.IsNullOrEmpty(text)) return -1;
            Match m = HarddiskRegex.Match(text);
            if (!m.Success) m = HarddiskLooseRegex.Match(text);
            if (m.Success)
            {
                int parsed;
                if (int.TryParse(m.Groups[1].Value, out parsed)) return parsed;
            }
            return -1;
        }

        private void HandleDiskSystemEvent(int eventId, int diskIndex)
        {
            if (diskIndex < 0) return;

            bool belongsToTarget = false;
            string devName = "目标口存储设备";
            DateTime now = DateTime.Now;

            lock (_sync)
            {
                if (_config.TargetPort == null || !_config.TargetPort.IsConfigured) return;

                var expired = _recentTargetDisks.Where(kv => (now - kv.Value).TotalSeconds > 40).Select(kv => kv.Key).ToList();
                foreach (int k in expired) _recentTargetDisks.Remove(k);

                if (diskIndex >= 0)
                {
                    if (_activeTargetDisks.Contains(diskIndex) || _recentTargetDisks.ContainsKey(diskIndex))
                    {
                        belongsToTarget = true;
                    }
                    else if (!_internalDisks.Contains(diskIndex))
                    {
                        bool targetHasStorageContext = (_current.IsConnected && _current.IsStorage) ||
                                                       (now - _lastTargetStorageSeenAt).TotalSeconds <= 15;
                        if (targetHasStorageContext && _activeTargetDisks.Count == 0)
                            belongsToTarget = true;
                    }
                }

                if (!belongsToTarget) return;

                if (!string.IsNullOrWhiteSpace(_current.DeviceName) && _current.IsConnected)
                    devName = _current.DeviceName;
                else if (!string.IsNullOrWhiteSpace(_lastDisconnectedName))
                    devName = _lastDisconnectedName;

                if (eventId == 51) _pendingDisk51Count++;
                else if (eventId == 11) _pendingDisk11Count++;
                else if (eventId == 153) _pendingDisk153Count++;
                else if (eventId == 157) _pendingDisk157Count++;
                else _pendingDiskOtherCount++;

                _pendingDiskTarget = diskIndex >= 0 ? ("Harddisk" + diskIndex) : "USB磁盘";
                _pendingDiskDeviceName = devName;
                _sessionDiskErrorCount++;
            }

            // Flush immediately for severe controller errors (11) or surprise removal (157)
            if (eventId == 11 || eventId == 157)
                FlushDiskErrorBurst(true);
        }

        private void FlushDiskErrorBurst(bool force = false)
        {
            if (_disposed) return;

            int c51 = 0, c11 = 0, c153 = 0, c157 = 0, cOther = 0;
            int sessionTotal = 0, critThreshold = 5;
            string target = string.Empty, devName = string.Empty, alias = string.Empty;
            DateTime now = DateTime.Now;

            lock (_sync)
            {
                if (_disposed) return;

                c51 = _pendingDisk51Count;
                c11 = _pendingDisk11Count;
                c153 = _pendingDisk153Count;
                c157 = _pendingDisk157Count;
                cOther = _pendingDiskOtherCount;
                target = _pendingDiskTarget;
                devName = _pendingDiskDeviceName;
                sessionTotal = _sessionDiskErrorCount;
                critThreshold = _config.DiskErrorCriticalThreshold;
                alias = _config.TargetPort != null ? _config.TargetPort.EffectiveAlias : "目标口";

                int pendingTotal = c51 + c11 + c153 + c157 + cOther;
                if (pendingTotal == 0) return;

                // A sustained I/O-error flood can otherwise emit a near-identical event every 2 seconds.
                // Severe events (11/157) and the first batch still flush immediately; the rest coalesce to 10s.
                bool forceNow = force || c11 > 0 || c157 > 0;
                bool flood = pendingTotal >= critThreshold;
                if (!forceNow && flood && (now - _lastDiskFlushAt).TotalSeconds < 10.0)
                    return;

                _pendingDisk51Count = 0;
                _pendingDisk11Count = 0;
                _pendingDisk153Count = 0;
                _pendingDisk157Count = 0;
                _pendingDiskOtherCount = 0;
                _lastDiskFlushAt = now;
            }

            int total = c51 + c11 + c153 + c157 + cOther;
            if (total == 0) return;

            var parts = new List<string>();
            if (c51 > 0) parts.Add(string.Format("disk 51 (I/O读写错) ×{0}", c51));
            if (c11 > 0) parts.Add(string.Format("disk 11 (控制器错误) ×{0}", c11));
            if (c153 > 0) parts.Add(string.Format("disk 153 (I/O重试超时) ×{0}", c153));
            if (c157 > 0) parts.Add(string.Format("disk 157 (意外拔出/掉盘) ×{0}", c157));
            if (cOther > 0) parts.Add(string.Format("其他磁盘错误 ×{0}", cOther));

            EventSeverity sev = (c11 > 0 || c157 > 0 || total >= critThreshold || sessionTotal >= critThreshold)
                ? EventSeverity.Critical
                : EventSeverity.Warning;

            string msg = string.Format("[{0}] [{1}] ({2}) 触发存储错误：{3}（本次累计 {4} 条）",
                alias, devName, target, string.Join("，", parts.ToArray()), sessionTotal);

            RecordEvent(sev, "存储I/O错误", devName, msg, total, true, "disk_io_error");
        }

        private void HandleUsbSystemEvent(string provider, int eventId, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            string vidHex = string.Empty;
            string pidHex = string.Empty;
            string recentVidPid = string.Empty;
            string devName;
            bool targetActive;
            HashSet<string> ignored;

            lock (_sync)
            {
                if (_config.TargetPort == null || !_config.TargetPort.IsConfigured) return;
                if (_isSuspended || DateTime.Now < _resumeGraceUntil) return;

                devName = _config.TargetPort.EffectiveAlias;
                targetActive = _current.IsConnected || (DateTime.Now - _lastDisconnectedAt).TotalSeconds <= 15;
                if (_current.VendorId != 0)
                {
                    vidHex = string.Format("{0:X4}", _current.VendorId);
                    pidHex = string.Format("{0:X4}", _current.ProductId);
                    devName = _current.DeviceName;
                }
                recentVidPid = _lastDisconnectedVidPid;
                ignored = _config.ParseIgnoredVidPids();
            }

            // If message explicitly identifies a VID/PID, filter out unrelated devices automatically!
            Match mv = VidRegex.Match(message);
            Match mp = PidRegex.Match(message);
            if (mv.Success)
            {
                string msgVid = mv.Groups[1].Value.ToUpperInvariant();
                string msgPid = mp.Success ? mp.Groups[1].Value.ToUpperInvariant() : string.Empty;
                string msgVidPid = string.IsNullOrEmpty(msgPid) ? msgVid : (msgVid + ":" + msgPid);

                if (ignored.Contains(msgVid) || ignored.Contains(msgVidPid))
                    return;

                bool matchesCurrent = !string.IsNullOrEmpty(vidHex) &&
                                      msgVid.Equals(vidHex, StringComparison.OrdinalIgnoreCase) &&
                                      (string.IsNullOrEmpty(msgPid) || msgPid.Equals(pidHex, StringComparison.OrdinalIgnoreCase));
                bool matchesRecent = !string.IsNullOrEmpty(recentVidPid) &&
                                     recentVidPid.StartsWith(msgVid + ":", StringComparison.OrdinalIgnoreCase);

                // Message belongs to a completely different USB device (e.g. built-in Bluetooth/webcam) -> ignore
                if (!matchesCurrent && !matchesRecent)
                    return;
            }
            else
            {
                // Generic hub/controller message without VID: only surface if target port is active and message indicates a serious fault (English or Chinese)
                bool isFault = ContainsAnyIgnoreCase(message,
                    "reset", "overcurrent", "failed", "timeout", "error", "disconnect",
                    "重置", "复位", "过流", "失败", "超时", "错误", "意外");
                if (!targetActive || !isFault)
                    return;
            }

            string shortMsg = message.Replace("\r", " ").Replace("\n", " ").Trim();
            if (shortMsg.Length > 200) shortMsg = shortMsg.Substring(0, 200) + "...";

            RecordEvent(EventSeverity.Warning, "USB系统日志", devName,
                string.Format("{0} (ID {1}): {2}", provider, eventId, shortMsg), 1, true, "usb_sys_event");
        }

        private static bool ContainsAnyIgnoreCase(string text, params string[] needles)
        {
            foreach (string needle in needles)
            {
                if (text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private void ProbePort(bool queryDiskMap, string triggerSource, bool skipIfBusy = false)
        {
            if (_disposed) return;

            // Strict serialization prevents out-of-order snapshot interleaving across concurrent PnP/Timer threads
            // Heartbeat ticks use a non-blocking lock so a slow probe can never pile up queued timer threads.
            bool lockTaken;
            if (skipIfBusy) lockTaken = Monitor.TryEnter(_probeLock);
            else
            {
                Monitor.Enter(_probeLock);
                lockTaken = true;
            }
            if (!lockTaken) return;

            try
            {
                if (_disposed) return;

                TargetPortConfig target;
                bool needDiskMap = queryDiskMap;
                lock (_sync)
                {
                    target = _config.TargetPort != null ? _config.TargetPort.Clone() : null;
                    if (!needDiskMap && _current.IsConnected && _current.IsStorage && _current.DiskNumbers.Count == 0)
                        needDiskMap = true;
                }

                PortSnapshot next = NativeUsb.CapturePortSnapshot(target, needDiskMap);
                var pendingEvents = new List<PendingEvent>();
                bool changed = false;

                lock (_sync)
                {
                    if (_disposed) return;
                    PortSnapshot prev = _current;
                    DateTime now = DateTime.Now;
                    string alias = next.TargetAlias;
                    bool inPowerGrace = _isSuspended || now < _resumeGraceUntil;

                    // Stabilize VID:PID if hardware descriptor transiently reads 0x0000 while still connected
                    if (next.IsConnected && next.VendorId == 0 && next.ProductId == 0 &&
                        prev.IsConnected && prev.VendorId != 0)
                    {
                        next.VendorId = prev.VendorId;
                        next.ProductId = prev.ProductId;
                        if (string.IsNullOrWhiteSpace(next.DeviceName) || next.DeviceName.StartsWith("USB 设备"))
                            next.DeviceName = prev.DeviceName;
                    }

                    // Preserve existing disk mapping when periodic tick skips disk mapping
                    if (!needDiskMap && next.IsConnected && prev.IsConnected &&
                        next.VidPid == prev.VidPid && next.DeviceAddress == prev.DeviceAddress)
                    {
                        next.DiskNumbers = new List<int>(prev.DiskNumbers);
                        next.DriveLetters = new List<string>(prev.DriveLetters);
                    }

                    // Update active/recent disk tracking for Event Log correlation
                    if (next.IsConnected && next.IsStorage)
                    {
                        _lastTargetStorageSeenAt = now;
                        if (next.DiskNumbers.Count > 0)
                        {
                            _activeTargetDisks.Clear();
                            foreach (int d in next.DiskNumbers)
                            {
                                _activeTargetDisks.Add(d);
                                _recentTargetDisks[d] = now;
                            }
                        }
                    }
                    else if (!next.IsConnected && prev.IsConnected && prev.IsStorage)
                    {
                        _lastTargetStorageSeenAt = now;
                        foreach (int d in _activeTargetDisks)
                            _recentTargetDisks[d] = now;
                        _activeTargetDisks.Clear();
                    }

                    // A) Transient DeviceEnumerating (status 9): do NOT emit false Critical error or fake disconnect!
                    if (next.IsTransient)
                    {
                        if (!_enumeratingSince.HasValue) _enumeratingSince = now;
                        if (!_reportedEnumHang && (now - _enumeratingSince.Value).TotalSeconds >= 4.0)
                        {
                            _reportedEnumHang = true;
                            changed = true;
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Critical,
                                Category = "端口枚举超时",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 端口停留在「正在枚举中」超过 4 秒，疑似 D+/D- 握手卡死或触点接触不良！", alias),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "enum_hang"
                            });
                        }
                        if (prev.ConnectionStatus != next.ConnectionStatus) changed = true;
                        // Keep previous snapshot identity if it was connected, only update status for UI visibility when disconnected
                        if (!prev.IsConnected) _current = next;
                        goto DoneStateMachine;
                    }
                    else
                    {
                        _enumeratingSince = null;
                        _reportedEnumHang = false;
                    }

                    // B) Transient DeviceReset (status 10): report as port reset warning (once per reset cycle)
                    if (next.IsResetting)
                    {
                        if (!_reportedResetting && !inPowerGrace)
                        {
                            _reportedResetting = true;
                            _resetEpisodeReported = true;
                            _sessionDropCount++;
                            changed = true;
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Warning,
                                Category = "端口总线复位",
                                DeviceName = prev.IsConnected ? prev.DeviceName : next.DeviceName,
                                Message = string.Format("[{0}] 检测到端口正在触发硬件总线复位 (DeviceReset)，疑似通信校验失败重试。", alias),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "port_reset"
                            });
                        }
                        goto DoneStateMachine;
                    }
                    else
                    {
                        _reportedResetting = false;
                    }

                    // C) Hard connection error (status 2..8: FailedEnumeration / Overcurrent / NotEnoughPower / GeneralFailure)
                    if (next.IsConnectionError)
                    {
                        if (prev.IsConnected)
                        {
                            // A connected device that drops straight into a hardware error status is also a
                            // disconnect for correlation purposes; the following reconnect can then be flapping.
                            RememberDisconnect(prev, now, inPowerGrace);
                            _reportedDowngradeForCurrent = false;
                            _lastProblemSignature = string.Empty;
                        }
                        _resetEpisodeReported = false;

                        if (next.ConnectionStatus != _lastConnectionErrorStatus)
                        {
                            _lastConnectionErrorStatus = next.ConnectionStatus;
                            changed = true;
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Critical,
                                Category = "端口硬件异常",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 硬件报告异常：{1}（疑似触点氧化、供电异常或信号握手失败）", alias, next.ConnectionStatusText),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "port_hw_error"
                            });
                        }
                        _current = next;
                        goto DoneStateMachine;
                    }
                    else
                    {
                        _lastConnectionErrorStatus = 0;
                    }

                    // D) Device Arrival (Disconnected -> Connected)
                    if (!prev.IsConnected && next.IsConnected)
                    {
                        changed = true;
                        _connectedSince = now;
                        _resetEpisodeReported = false;
                        _reportedDowngradeForCurrent = false;
                        _lastProblemSignature = string.Empty;

                        double? gapSeconds = null;
                        bool sameDeviceReconnect = false;
                        if (!string.IsNullOrEmpty(_lastDisconnectedVidPid) &&
                            _lastDisconnectedVidPid != "-" &&
                            _lastDisconnectedVidPid == next.VidPid &&
                            _lastDisconnectedAt != DateTime.MinValue)
                        {
                            gapSeconds = (now - _lastDisconnectedAt).TotalSeconds;
                            sameDeviceReconnect = gapSeconds.Value <= _config.MicroDisconnectWindowSeconds;
                        }

                        bool prevWasHid = _lastDisconnectedWasHid;
                        _recentDisconnectTimes.RemoveAll(t => (now - t).TotalSeconds > _config.FlapWindowSeconds);
                        int recentDrops = _recentDisconnectTimes.Count;

                        _current = next;

                        if (inPowerGrace)
                        {
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Info,
                                Category = "唤醒恢复",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 休眠唤醒后设备重新就绪：[{1}] ({2})，速率 {3}",
                                    alias, next.DeviceName, next.VidPid, next.SpeedText),
                                Count = 1,
                                CanAlert = false
                            });
                        }
                        else if (sameDeviceReconnect && gapSeconds.HasValue)
                        {
                            // Severity follows the configured critical gap for every device class. A mouse/HID
                            // re-plug after a few seconds is usually a deliberate unplug, not a critical micro-drop.
                            bool isCriticalDrop = gapSeconds.Value <= _config.CriticalDropGapSeconds;
                            _sessionDropCount++;

                            string prefix = (next.IsHidOrMouse || prevWasHid)
                                ? "⚠ 鼠标/HID 外设疑似异常瞬断重连！"
                                : "疑似异常瞬断重连！";
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = isCriticalDrop ? EventSeverity.Critical : EventSeverity.Warning,
                                Category = "瞬断重连",
                                DeviceName = next.DeviceName,
                                Message = string.Format("{0}[{1}] ({2}) 在 [{3}] 断开 {4:F1} 秒后重新接入，速率 {5}",
                                    prefix, next.DeviceName, next.VidPid, alias, gapSeconds.Value, next.SpeedText),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "micro_disconnect"
                            });

                            if (recentDrops >= _config.FlapCountThreshold)
                            {
                                pendingEvents.Add(new PendingEvent
                                {
                                    Severity = EventSeverity.Critical,
                                    Category = "频繁闪断",
                                    DeviceName = next.DeviceName,
                                    Message = string.Format("[{0}] 在 {1} 秒内已连续闪断 {2} 次，高度疑似触点氧化或 D+/D- 接触不良！",
                                        alias, _config.FlapWindowSeconds, recentDrops),
                                    Count = 1,
                                    CanAlert = true,
                                    AlertKey = "flapping"
                                });
                            }
                        }
                        else
                        {
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Info,
                                Category = "设备接入",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 接入 [{1}] ({2})，类型：{3}，速率：{4}，Addr={5}",
                                    alias, next.DeviceName, next.VidPid, next.RoleTag, next.SpeedText, next.DeviceAddress),
                                Count = 1,
                                CanAlert = false
                            });
                        }

                        // Check speed downgrade & PnP problem right on arrival too
                        CheckConnectedAnomalies(next, alias, inPowerGrace, pendingEvents);
                    }
                    // E) Device Removal (Connected -> Disconnected)
                    else if (prev.IsConnected && !next.IsConnected)
                    {
                        changed = true;
                        RememberDisconnect(prev, now, inPowerGrace);
                        _resetEpisodeReported = false;

                        _current = next;
                        pendingEvents.Add(new PendingEvent
                        {
                            Severity = EventSeverity.Info,
                            Category = "设备断开",
                            DeviceName = prev.DeviceName,
                            Message = string.Format("设备 [{0}] ({1}) 已从 [{2}] 断开", prev.DeviceName, prev.VidPid, alias),
                            Count = 1,
                            CanAlert = false
                        });
                    }
                    // F) Device stayed connected -> Check silent bus reset, speed downgrade, PnP ProblemCode, metadata updates
                    else if (prev.IsConnected && next.IsConnected)
                    {
                        // The DeviceEnumerating branch keeps the previous connected snapshot on purpose. If a
                        // different device finishes enumerating inside that window (fast swap), close the old
                        // identity and announce the new one instead of letting it silently replace prev.
                        if (prev.VidPid != next.VidPid)
                        {
                            changed = true;
                            _connectedSince = now;
                            _resetEpisodeReported = false;
                            _reportedDowngradeForCurrent = false;
                            _lastProblemSignature = string.Empty;
                            _current = next;
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Info,
                                Category = "设备断开",
                                DeviceName = prev.DeviceName,
                                Message = string.Format("设备 [{0}] ({1}) 已从 [{2}] 断开（快速更换设备）", prev.DeviceName, prev.VidPid, alias),
                                Count = 1,
                                CanAlert = false
                            });
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Info,
                                Category = "设备接入",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 接入 [{1}] ({2})，类型：{3}，速率：{4}，Addr={5}",
                                    alias, next.DeviceName, next.VidPid, next.RoleTag, next.SpeedText, next.DeviceAddress),
                                Count = 1,
                                CanAlert = false
                            });
                            CheckConnectedAnomalies(next, alias, inPowerGrace, pendingEvents);
                            goto DoneStateMachine;
                        }

                        if (prev.VidPid != next.VidPid ||
                            prev.DeviceAddress != next.DeviceAddress ||
                            prev.Speed != next.Speed ||
                            prev.DeviceName != next.DeviceName ||
                            prev.RoleTag != next.RoleTag ||
                            prev.IsStorage != next.IsStorage ||
                            prev.IsHidOrMouse != next.IsHidOrMouse ||
                            prev.DiskNumbers.Count != next.DiskNumbers.Count ||
                            prev.DriveLetters.Count != next.DriveLetters.Count ||
                            prev.ProblemCode != next.ProblemCode ||
                            prev.ChildProblems.Count != next.ChildProblems.Count ||
                            prev.ActivePortNumber != next.ActivePortNumber ||
                            prev.OnCompanionPort != next.OnCompanionPort ||
                            prev.ActiveLaneSupportsUsb3 != next.ActiveLaneSupportsUsb3 ||
                            prev.PortSupportsUsb3 != next.PortSupportsUsb3 ||
                            prev.PortSupportsUsb2 != next.PortSupportsUsb2 ||
                            prev.IsTypeC != next.IsTypeC ||
                            prev.CompanionPortNumber != next.CompanionPortNumber ||
                            prev.CompanionHubName != next.CompanionHubName)
                        {
                            changed = true;
                        }

                        bool resetAlreadyCounted = _resetEpisodeReported;
                        _resetEpisodeReported = false;
                        bool laneSwitch = !inPowerGrace &&
                                          (prev.ActivePortNumber != next.ActivePortNumber ||
                                           prev.OnCompanionPort != next.OnCompanionPort) &&
                                          prev.ActivePortNumber > 0 && next.ActivePortNumber > 0;

                        bool silentReset = !inPowerGrace &&
                                           !resetAlreadyCounted &&
                                           !laneSwitch &&
                                           prev.DeviceAddress != 0 && next.DeviceAddress != 0 &&
                                           prev.DeviceAddress != next.DeviceAddress;

                        _current = next;

                        if (laneSwitch)
                        {
                            // A reset can make a device renegotiate onto its companion lane. That is still the
                            // same interruption already reported by the DeviceReset branch, so do not double-count it.
                            if (!resetAlreadyCounted) _sessionDropCount++;
                            string previousLane = prev.ActiveLaneSupportsUsb3 ? "USB 3.x" : "USB 2.0";
                            string currentLane = next.ActiveLaneSupportsUsb3 ? "USB 3.x" : "USB 2.0";
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Warning,
                                Category = "通道切换",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 设备在物理接口的配对通道间切换：Port #{1} ({2}) → Port #{3} ({4})，当前速率 {5}，常见于 USB 2.0/3.x 重新协商。",
                                    alias, prev.ActivePortNumber, previousLane, next.ActivePortNumber, currentLane, next.SpeedText),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "lane_switch"
                            });
                        }

                        if (silentReset)
                        {
                            _sessionDropCount++;
                            pendingEvents.Add(new PendingEvent
                            {
                                Severity = EventSeverity.Warning,
                                Category = "静默总线复位",
                                DeviceName = next.DeviceName,
                                Message = string.Format("[{0}] 检测到 [{1}] 发生 USB 静默总线复位（地址 Addr {2} → {3}），可能存在信号出错重试",
                                    alias, next.DeviceName, prev.DeviceAddress, next.DeviceAddress),
                                Count = 1,
                                CanAlert = true,
                                AlertKey = "silent_reset"
                            });
                        }

                        CheckConnectedAnomalies(next, alias, inPowerGrace, pendingEvents);
                    }
                    else
                    {
                        // Stayed disconnected
                        if (prev.HubAccessible != next.HubAccessible ||
                            prev.IsConfigured != next.IsConfigured ||
                            prev.TargetAlias != next.TargetAlias)
                        {
                            changed = true;
                        }
                        _resetEpisodeReported = false;
                        _current = next;
                    }

                DoneStateMachine:
                    ;
                }

                // Emit all events OUTSIDE _sync lock (zero deadlock / re-entrancy risk!)
                foreach (PendingEvent pe in pendingEvents)
                {
                    RecordEvent(pe.Severity, pe.Category, pe.DeviceName, pe.Message, pe.Count, pe.CanAlert, pe.AlertKey);
                }

                if (changed || triggerSource == "启动自检" || triggerSource == "手动自检" || triggerSource == "切换端口")
                {
                    RaiseStateChanged();
                }
            }
            finally
            {
                Monitor.Exit(_probeLock);
            }
        }

        private void RememberDisconnect(PortSnapshot prev, DateTime now, bool inPowerGrace)
        {
            _lastDisconnectedVidPid = prev.VidPid;
            _lastDisconnectedName = prev.DeviceName;
            _lastDisconnectedAt = now;
            _lastDisconnectedWasHid = prev.IsHidOrMouse;
            _connectedSince = null;

            if (!inPowerGrace)
            {
                _recentDisconnectTimes.Add(now);
                _recentDisconnectTimes.RemoveAll(t => (now - t).TotalSeconds > _config.FlapWindowSeconds);
            }
        }

        private void CheckConnectedAnomalies(PortSnapshot next, string alias, bool inPowerGrace, List<PendingEvent> pendingEvents)
        {
            if (inPowerGrace) return;

            // Speed downgrade check:
            // 1) USB 2.0+ storage device downgraded to USB 1.1/1.0 (12 / 1.5 Mbps)
            // 2) On a USB 3.x-capable port, USB 3.x-capable device downgraded to USB 2.0/1.1
            if (!_reportedDowngradeForCurrent)
            {
                bool usb2StorageDowngrade = next.IsStorage && next.BcdUsb >= 0x0200 && next.Speed < 2;
                bool usb3Downgrade = next.PortSupportsUsb3 &&
                                     (next.SuperSpeedCapable || next.BcdUsb >= 0x0300) &&
                                     next.Speed < 3;
                if (usb2StorageDowngrade || usb3Downgrade)
                {
                    _reportedDowngradeForCurrent = true;
                    string reason = usb3Downgrade
                        ? "支持 USB 3.x 超高速的设备在 USB 3.x 端口上降速运行，疑似超高速差分针脚氧化或接触不良"
                        : "高速存储设备降速至低/全速运行，疑似 D+/D- 信号质量劣化";
                    pendingEvents.Add(new PendingEvent
                    {
                        Severity = EventSeverity.Warning,
                        Category = "速度异常降级",
                        DeviceName = next.DeviceName,
                        Message = string.Format("[{0}] 设备 [{1}] ({2}) 降速运行在 {3}（{4}）",
                            alias, next.DeviceName, next.UsbSpecText, next.SpeedText, reason),
                        Count = 1,
                        CanAlert = true,
                        AlertKey = "speed_downgrade"
                    });
                }
            }

            // PnP ProblemCode check (benign codes like Code 47 safe-eject already filtered in NativeUsb!)
            string probSig = BuildProblemSignature(next);
            if (!string.IsNullOrEmpty(probSig) && probSig != _lastProblemSignature)
            {
                _lastProblemSignature = probSig;
                pendingEvents.Add(new PendingEvent
                {
                    Severity = EventSeverity.Critical,
                    Category = "设备异常码",
                    DeviceName = next.DeviceName,
                    Message = string.Format("[{0}] 设备报告 Windows 异常码：{1}", alias, probSig),
                    Count = 1,
                    CanAlert = true,
                    AlertKey = "pnp_problem"
                });
            }
            else if (string.IsNullOrEmpty(probSig))
            {
                _lastProblemSignature = string.Empty;
            }
        }

        private static string BuildProblemSignature(PortSnapshot snap)
        {
            var parts = new List<string>();
            if (snap.ProblemCode != 0)
            {
                parts.Add(string.Format("{0} (Code {1}: {2})",
                    string.IsNullOrEmpty(snap.DeviceName) ? "USB 设备" : snap.DeviceName,
                    snap.ProblemCode,
                    snap.ProblemDescription));
            }
            foreach (string cp in snap.ChildProblems)
            {
                if (!parts.Contains(cp)) parts.Add(cp);
            }
            return string.Join("; ", parts.ToArray());
        }

        private void RecordEvent(EventSeverity severity, string category, string deviceName, string message, int count, bool canAlert, string alertKey = null)
        {
            string alias = GetPortAlias();
            var ev = new MonitorEvent
            {
                Timestamp = MonitorEvent.FormatTimestamp(DateTime.Now),
                Severity = (int)severity,
                Category = category,
                DeviceName = string.IsNullOrEmpty(deviceName) ? "-" : deviceName,
                Message = message,
                Count = count,
                PortAlias = alias
            };

            bool shouldNotify = false;
            lock (_sync)
            {
                _events.Add(ev);
                if (_events.Count > 2000)
                    _events.RemoveRange(0, _events.Count - 1500);

                if (severity == EventSeverity.Critical)
                    _currentHealth = HealthLevel.Critical;
                else if (severity == EventSeverity.Warning && _currentHealth == HealthLevel.Healthy)
                    _currentHealth = HealthLevel.Warning;

                if (canAlert && _config.NotificationsEnabled && severity >= EventSeverity.Warning)
                {
                    string key = alertKey ?? category;
                    DateTime lastAlert;
                    if (!_alertCooldowns.TryGetValue(key, out lastAlert) ||
                        (DateTime.Now - lastAlert).TotalSeconds >= _config.NotificationCooldownSeconds)
                    {
                        _alertCooldowns[key] = DateTime.Now;
                        shouldNotify = true;
                    }
                }
            }

            AppStorage.AppendEvent(ev);

            EventHandler<MonitorEvent> handler = EventRecorded;
            if (handler != null) handler(this, ev);

            RaiseStateChanged();

            if (shouldNotify)
            {
                EventHandler<AlertEventArgs> alertHandler = AlertRaised;
                if (alertHandler != null)
                {
                    string title = severity == EventSeverity.Critical
                        ? string.Format("{0} 异常警报 - {1}", alias, category)
                        : string.Format("{0} 健康提示 - {1}", alias, category);
                    alertHandler(this, new AlertEventArgs
                    {
                        Severity = severity,
                        Title = title,
                        Body = message
                    });
                }
            }
        }

        private void RaiseStateChanged()
        {
            EventHandler h = StateChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_powerSubscribed)
            {
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                _powerSubscribed = false;
            }
            try { if (_pollTimer != null) _pollTimer.Dispose(); } catch { }
            try { if (_burstFlushTimer != null) _burstFlushTimer.Dispose(); } catch { }
            try { if (_delayedDiskMapTimer != null) _delayedDiskMapTimer.Dispose(); } catch { }
            try
            {
                if (_systemWatcher != null)
                {
                    _systemWatcher.Enabled = false;
                    _systemWatcher.Dispose();
                }
            }
            catch { }
        }
    }
}
