using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace LeftUsbGuard
{
    public static class AppInfo
    {
        public const string Name = "LeftUsbGuard";
        public const string Version = "2.2.0";
        public const string DisplayVersion = Name + " v" + Version;
    }

    public enum HealthLevel
    {
        Healthy = 0,
        Warning = 1,
        Critical = 2
    }

    public enum EventSeverity
    {
        Info = 0,
        Warning = 1,
        Critical = 2
    }

    [DataContract]
    public class TargetPortConfig
    {
        [DataMember] public string DisplayAlias;
        [DataMember] public string HubLocationPath;
        [DataMember] public string PortLocationPathPci;
        [DataMember] public string PortLocationPathAcpi;
        [DataMember] public string HubInstanceId;
        [DataMember] public int PortNumber;

        public TargetPortConfig()
        {
            DisplayAlias = string.Empty;
            HubLocationPath = string.Empty;
            PortLocationPathPci = string.Empty;
            PortLocationPathAcpi = string.Empty;
            HubInstanceId = string.Empty;
            PortNumber = 0;
        }

        public bool IsConfigured
        {
            get
            {
                return PortNumber > 0 &&
                       (!string.IsNullOrWhiteSpace(HubLocationPath) ||
                        !string.IsNullOrWhiteSpace(HubInstanceId));
            }
        }

        public string EffectiveAlias
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(DisplayAlias)) return DisplayAlias.Trim();
                if (PortNumber > 0) return "USB Port #" + PortNumber;
                return "未绑定 USB 端口";
            }
        }

        public string ShortLocationText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(PortLocationPathPci)) return PortLocationPathPci;
                if (!string.IsNullOrWhiteSpace(HubLocationPath) && PortNumber > 0)
                    return HubLocationPath + "#USB(" + PortNumber + ")";
                if (!string.IsNullOrWhiteSpace(HubInstanceId) && PortNumber > 0)
                    return HubInstanceId + " [Port #" + PortNumber + "]";
                return "未配置目标端口";
            }
        }

        public TargetPortConfig Clone()
        {
            return new TargetPortConfig
            {
                DisplayAlias = DisplayAlias ?? string.Empty,
                HubLocationPath = HubLocationPath ?? string.Empty,
                PortLocationPathPci = PortLocationPathPci ?? string.Empty,
                PortLocationPathAcpi = PortLocationPathAcpi ?? string.Empty,
                HubInstanceId = HubInstanceId ?? string.Empty,
                PortNumber = PortNumber
            };
        }

        public bool SamePortAs(TargetPortConfig other)
        {
            if (other == null) return false;
            if (PortNumber != other.PortNumber) return false;
            if (!string.IsNullOrWhiteSpace(HubLocationPath) && !string.IsNullOrWhiteSpace(other.HubLocationPath))
                return string.Equals(HubLocationPath, other.HubLocationPath, StringComparison.OrdinalIgnoreCase);
            return string.Equals(HubInstanceId ?? string.Empty, other.HubInstanceId ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        public static TargetPortConfig CreateMechrevoWujie15XLeftPort()
        {
            return new TargetPortConfig
            {
                DisplayAlias = "左侧 USB 2.0",
                HubLocationPath = "PCIROOT(0)#PCI(0801)#PCI(0003)#USBROOT(0)",
                PortLocationPathPci = "PCIROOT(0)#PCI(0801)#PCI(0003)#USBROOT(0)#USB(2)",
                PortLocationPathAcpi = "ACPI(_SB_)#ACPI(PCI0)#ACPI(GP17)#ACPI(XHC0)#ACPI(RHUB)#ACPI(PRT2)",
                HubInstanceId = @"USB\ROOT_HUB30\5&3B32ABEF&0&0",
                PortNumber = 2
            };
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember] public TargetPortConfig TargetPort;
        [DataMember] public bool NotificationsEnabled;
        [DataMember] public int NotificationCooldownSeconds;
        [DataMember] public int MicroDisconnectWindowSeconds;
        [DataMember] public int CriticalDropGapSeconds;
        [DataMember] public int FlapWindowSeconds;
        [DataMember] public int FlapCountThreshold;
        [DataMember] public int DiskErrorCriticalThreshold;
        [DataMember] public int PollIntervalMs;
        [DataMember] public bool ShowAllEvents;
        [DataMember] public string IgnoredVidPids;
        [DataMember] public bool TrayHintShown;

        public AppConfig()
        {
            ApplyDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            ApplyDefaults();
        }

        private void ApplyDefaults()
        {
            NotificationsEnabled = true;
            NotificationCooldownSeconds = 25;
            MicroDisconnectWindowSeconds = 12;
            CriticalDropGapSeconds = 4;
            FlapWindowSeconds = 60;
            FlapCountThreshold = 2;
            DiskErrorCriticalThreshold = 5;
            PollIntervalMs = 2000;
            ShowAllEvents = true;
            IgnoredVidPids = string.Empty;
            TrayHintShown = false;
        }

        public void Normalize()
        {
            NotificationCooldownSeconds = Clamp(NotificationCooldownSeconds, 3, 600);
            MicroDisconnectWindowSeconds = Clamp(MicroDisconnectWindowSeconds, 2, 120);
            CriticalDropGapSeconds = Clamp(CriticalDropGapSeconds, 1, MicroDisconnectWindowSeconds);
            FlapWindowSeconds = Clamp(FlapWindowSeconds, 10, 600);
            FlapCountThreshold = Clamp(FlapCountThreshold, 2, 20);
            DiskErrorCriticalThreshold = Clamp(DiskErrorCriticalThreshold, 1, 500);
            PollIntervalMs = Clamp(PollIntervalMs, 500, 10000);
            if (IgnoredVidPids == null) IgnoredVidPids = string.Empty;
        }

        public AppConfig Clone()
        {
            return new AppConfig
            {
                TargetPort = TargetPort != null ? TargetPort.Clone() : null,
                NotificationsEnabled = NotificationsEnabled,
                NotificationCooldownSeconds = NotificationCooldownSeconds,
                MicroDisconnectWindowSeconds = MicroDisconnectWindowSeconds,
                CriticalDropGapSeconds = CriticalDropGapSeconds,
                FlapWindowSeconds = FlapWindowSeconds,
                FlapCountThreshold = FlapCountThreshold,
                DiskErrorCriticalThreshold = DiskErrorCriticalThreshold,
                PollIntervalMs = PollIntervalMs,
                ShowAllEvents = ShowAllEvents,
                IgnoredVidPids = IgnoredVidPids ?? string.Empty,
                TrayHintShown = TrayHintShown
            };
        }

        public HashSet<string> ParseIgnoredVidPids()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(IgnoredVidPids)) return set;
            string[] parts = IgnoredVidPids.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in parts)
            {
                string s = raw.Trim().ToUpperInvariant();
                if (s.Length >= 4) set.Add(s);
            }
            return set;
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    [DataContract]
    public class MonitorEvent
    {
        public const string TimestampFormat = "yyyy-MM-dd HH:mm:ss";

        [DataMember] public string Timestamp;
        [DataMember] public int Severity; // 0=Info, 1=Warning, 2=Critical
        [DataMember] public string Category;
        [DataMember] public string DeviceName;
        [DataMember] public string Message;
        [DataMember] public int Count;
        [DataMember(EmitDefaultValue = false)] public string PortAlias;

        // Parse cache (0 = not parsed yet, -1 = unparsable). A single 64-bit field keeps reads atomic across threads.
        private long _parsedTicks;

        public static string FormatTimestamp(DateTime time)
        {
            // Invariant culture: avoids non-Gregorian calendars (e.g. th-TH) writing/reading shifted years.
            return time.ToString(TimestampFormat, CultureInfo.InvariantCulture);
        }

        public DateTime ParsedTime
        {
            get
            {
                long cached = _parsedTicks;
                if (cached > 0) return new DateTime(cached);
                if (cached < 0) return DateTime.MinValue;

                DateTime dt;
                if (DateTime.TryParseExact(Timestamp, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt) ||
                    DateTime.TryParse(Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                {
                    _parsedTicks = dt.Ticks > 0 ? dt.Ticks : -1;
                    return dt;
                }
                _parsedTicks = -1;
                return DateTime.MinValue;
            }
        }

        public EventSeverity SeverityEnum
        {
            get { return (EventSeverity)Severity; }
        }
    }

    public class PortSnapshot
    {
        public DateTime CapturedAt = DateTime.Now;
        public bool IsConfigured = false;
        public string TargetAlias = string.Empty;
        public string HubLocationPath = string.Empty;
        public string PortLocationPath = string.Empty;
        public string RootHubPath = string.Empty;
        public bool HubAccessible = false;
        public string HubError = string.Empty;

        public int PortNumber = 0;
        // Connector-level capability (primary lane OR its companion lane). A physical USB 3.x Type-A / Type-C
        // connector is exposed by xHCI as two logical ports: a USB 2.0 lane and a SuperSpeed lane.
        public bool PortSupportsUsb2 = true;
        public bool PortSupportsUsb3 = false;
        public bool ActiveLaneSupportsUsb3 = false;
        public bool IsTypeC = false;

        // Companion lane (reported by firmware via IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES)
        public int ActivePortNumber = 0;
        public int CompanionPortNumber = 0;
        public string CompanionHubName = string.Empty; // non-empty only when the companion lives on a different hub
        public bool OnCompanionPort = false;

        public int ConnectionStatus = 0; // USB_CONNECTION_STATUS
        public string ConnectionStatusText = "未连接";
        public bool IsConnected { get { return ConnectionStatus == 1; } }
        public bool IsTransient { get { return ConnectionStatus == 9; } }
        public bool IsResetting { get { return ConnectionStatus == 10; } }
        public bool IsConnectionError { get { return ConnectionStatus >= 2 && ConnectionStatus <= 8; } }

        public ushort VendorId;
        public ushort ProductId;
        public ushort BcdUsb;
        public byte DeviceClass;
        public byte Speed; // 0=Low, 1=Full, 2=High, 3=Super
        public bool OperatingAtSuperSpeed;
        public bool OperatingAtSuperSpeedPlus;
        public bool SuperSpeedCapable;
        public bool DeviceIsHub;
        public ushort DeviceAddress;
        public int NumberOfOpenPipes;

        public string InstanceId = string.Empty;
        public string DeviceName = string.Empty;
        public string RoleTag = "空闲待机";
        public bool IsHidOrMouse = false;
        public bool IsStorage = false;

        public uint ProblemCode = 0;
        public string ProblemDescription = string.Empty;
        public List<string> ChildProblems = new List<string>();
        public List<int> DiskNumbers = new List<int>();
        public List<string> DriveLetters = new List<string>();

        public string VidPid
        {
            get
            {
                if (VendorId == 0 && ProductId == 0) return "-";
                return string.Format("{0:X4}:{1:X4}", VendorId, ProductId);
            }
        }

        public string SpeedText
        {
            get
            {
                if (!IsConnected && !IsConnectionError && !IsTransient && !IsResetting) return "-";
                if (OperatingAtSuperSpeedPlus) return "USB 3.1/3.2 超高速+ (10 Gbps+)";
                if (OperatingAtSuperSpeed || Speed == 3) return "USB 3.x 超高速 (5 Gbps+)";
                switch (Speed)
                {
                    case 0: return "USB 1.0 低速 (1.5 Mbps)";
                    case 1: return "USB 1.1 全速 (12 Mbps)";
                    case 2: return "USB 2.0 高速 (480 Mbps)";
                    default: return "未知 (" + Speed + ")";
                }
            }
        }

        public string PortCapabilityText
        {
            get
            {
                string cap = PortSupportsUsb3 ? "USB 3.x" : (PortSupportsUsb2 ? "USB 2.0" : "USB 1.x");
                return IsTypeC ? cap + " Type-C" : cap;
            }
        }

        public string CompanionText
        {
            get
            {
                if (CompanionPortNumber <= 0) return string.Empty;
                string where = string.IsNullOrEmpty(CompanionHubName) ? string.Empty : (CompanionHubName + " ");
                return string.Format("Port #{0} ⇄ {1}Port #{2}", PortNumber, where, CompanionPortNumber);
            }
        }

        public string ActiveLaneText
        {
            get
            {
                if (!OnCompanionPort) return "Port #" + PortNumber;
                return string.Format("Port #{0}（配对{1}通道）", ActivePortNumber, ActiveLaneSupportsUsb3 ? " USB 3.x " : " USB 2.0 ");
            }
        }

        public string UsbSpecText
        {
            get
            {
                if (BcdUsb == 0) return "-";
                int major = (BcdUsb >> 8) & 0xFF;
                int minor = (BcdUsb >> 4) & 0x0F;
                return string.Format("USB {0}.{1}", major, minor);
            }
        }
    }

    public class UsbHubSummary
    {
        public string InstanceId = string.Empty;
        public string SymLink = string.Empty;
        public string DisplayName = string.Empty;
        public string ControllerName = string.Empty;
        public string LocationPathPci = string.Empty;
        public string LocationPathAcpi = string.Empty;
        public bool IsRootHub = false;
        public bool IsVirtualHub = false;
        public int NumberOfPorts = 0;
        public bool Accessible = false;
        public string Error = string.Empty;
        public List<UsbPortSummary> Ports = new List<UsbPortSummary>();
    }

    public class UsbPortSummary
    {
        public string HubInstanceId = string.Empty;
        public string HubSymLink = string.Empty;
        public string HubDisplayName = string.Empty;
        public string HubControllerName = string.Empty;
        public string HubLocationPathPci = string.Empty;
        public string HubLocationPathAcpi = string.Empty;
        public bool IsRootHub = false;
        public bool IsVirtualHub = false;

        public int PortNumber = 0;
        public string PortLocationPathPci = string.Empty;
        public string PortLocationPathAcpi = string.Empty;

        // Lane-level capability returned by the hub for this exact logical port.
        public bool LaneSupportsUsb2 = true;
        public bool LaneSupportsUsb3 = false;

        // Connector-level capability (this lane OR its companion lane). A physical USB 3.x connector is
        // represented by xHCI as two logical hub ports with paired USB 2.0 and SuperSpeed lanes.
        public bool PortSupportsUsb2 = true;
        public bool PortSupportsUsb3 = false;
        public bool IsTypeC = false;
        public int CompanionPortNumber = 0;
        public bool CompanionSupportsUsb3 = false;
        public string CompanionHubInstanceId = string.Empty;
        public string CompanionHubDisplayName = string.Empty;

        public int ConnectionStatus = 0;
        public string ConnectionStatusText = "未连接";
        public bool IsConnected { get { return ConnectionStatus == 1; } }

        public ushort VendorId;
        public ushort ProductId;
        public byte Speed;
        public bool OperatingAtSuperSpeed;
        public bool OperatingAtSuperSpeedPlus;
        public bool DeviceIsHub;
        public ushort DeviceAddress;
        public string DeviceName = string.Empty;
        public string RoleTag = "空闲";
        public string InstanceId = string.Empty;

        public string Key
        {
            get
            {
                string hubKey = !string.IsNullOrWhiteSpace(HubLocationPathPci) ? HubLocationPathPci : HubInstanceId;
                return (hubKey ?? string.Empty).ToUpperInvariant() + "#P" + PortNumber;
            }
        }

        public string VidPid
        {
            get
            {
                if (VendorId == 0 && ProductId == 0) return "-";
                return string.Format("{0:X4}:{1:X4}", VendorId, ProductId);
            }
        }

        public string SpeedShortText
        {
            get
            {
                if (!IsConnected) return PortSupportsUsb3 ? "空闲 (USB 3.x 口)" : "空闲 (USB 2.0 口)";
                if (OperatingAtSuperSpeedPlus) return "10 Gbps+";
                if (OperatingAtSuperSpeed || Speed == 3) return "5 Gbps+";
                switch (Speed)
                {
                    case 0: return "1.5 Mbps";
                    case 1: return "12 Mbps";
                    case 2: return "480 Mbps";
                    default: return "未知";
                }
            }
        }

        public string ConnectorText
        {
            get
            {
                string cap = PortSupportsUsb3 ? "USB 3.x" : (PortSupportsUsb2 ? "USB 2.0" : "USB 1.x");
                return IsTypeC ? cap + " Type-C" : cap;
            }
        }

        public string CompanionText
        {
            get
            {
                if (CompanionPortNumber <= 0) return string.Empty;
                if (!string.IsNullOrEmpty(CompanionHubDisplayName))
                    return string.Format("Port #{0} ⇄ [{1}] Port #{2}", PortNumber, CompanionHubDisplayName, CompanionPortNumber);
                return string.Format("Port #{0} ⇄ Port #{1}", PortNumber, CompanionPortNumber);
            }
        }

        public TargetPortConfig ToTargetConfig(string customAlias)
        {
            string alias = customAlias;
            if (string.IsNullOrWhiteSpace(alias))
            {
                string speedTag = PortSupportsUsb3 ? "USB 3.x" : "USB 2.0";
                if (IsTypeC) speedTag += " Type-C";
                alias = string.Format("{0} Port #{1} ({2})",
                    IsRootHub ? "主板根口" : "集线器口", PortNumber, speedTag);
            }
            return new TargetPortConfig
            {
                DisplayAlias = alias.Trim(),
                HubLocationPath = HubLocationPathPci ?? string.Empty,
                PortLocationPathPci = PortLocationPathPci ?? string.Empty,
                PortLocationPathAcpi = PortLocationPathAcpi ?? string.Empty,
                HubInstanceId = HubInstanceId ?? string.Empty,
                PortNumber = PortNumber
            };
        }
    }

    public static class AppStorage
    {
        private static readonly object FileLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LeftUsbGuard");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigPath { get { return Path.Combine(DataDir, "config.json"); } }
        public static string EventsPath { get { return Path.Combine(DataDir, "events.jsonl"); } }
        public static string CrashLogPath { get { return Path.Combine(DataDir, "crash.log"); } }

        public static AppConfig LoadConfig()
        {
            lock (FileLock)
            {
                try
                {
                    if (File.Exists(ConfigPath))
                    {
                        var ser = new DataContractJsonSerializer(typeof(AppConfig));
                        using (var fs = File.Open(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            var cfg = ser.ReadObject(fs) as AppConfig;
                            if (cfg != null)
                            {
                                cfg.Normalize();
                                return cfg;
                            }
                        }
                    }
                }
                catch { }
                var def = new AppConfig();
                def.Normalize();
                return def;
            }
        }

        public static void SaveConfig(AppConfig cfg)
        {
            if (cfg == null) return;
            // Work on a private copy: callers may have handed us the engine's live config object.
            AppConfig normalized = cfg.Clone();
            normalized.Normalize();
            lock (FileLock)
            {
                try
                {
                    string tmpPath = ConfigPath + ".tmp";
                    var ser = new DataContractJsonSerializer(typeof(AppConfig));
                    using (var fs = File.Create(tmpPath))
                    {
                        ser.WriteObject(fs, normalized);
                    }
                    ReplaceFileFromTemp(tmpPath, ConfigPath);
                }
                catch { }
            }
        }

        public static void AppendEvent(MonitorEvent ev)
        {
            if (ev == null) return;
            lock (FileLock)
            {
                try
                {
                    var ser = new DataContractJsonSerializer(typeof(MonitorEvent));
                    string line;
                    using (var ms = new MemoryStream())
                    {
                        ser.WriteObject(ms, ev);
                        line = Encoding.UTF8.GetString(ms.ToArray());
                    }
                    File.AppendAllText(EventsPath, line + Environment.NewLine, Utf8NoBom);
                }
                catch { }
            }
        }

        public static List<MonitorEvent> LoadRecentEvents(int maxDays)
        {
            var result = new List<MonitorEvent>();
            lock (FileLock)
            {
                try
                {
                    if (!File.Exists(EventsPath)) return result;
                    DateTime cutoff = DateTime.Now.AddDays(-maxDays);
                    var ser = new DataContractJsonSerializer(typeof(MonitorEvent));
                    string[] lines = File.ReadAllLines(EventsPath, Encoding.UTF8);
                    foreach (string line in lines)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(line);
                            using (var ms = new MemoryStream(bytes))
                            {
                                var ev = ser.ReadObject(ms) as MonitorEvent;
                                if (ev != null && ev.ParsedTime >= cutoff)
                                    result.Add(ev);
                            }
                        }
                        catch { }
                    }

                    // Keep the JSONL store bounded: retain the newest 1500 events once the file exceeds 2500 lines.
                    const int MaxStoredLines = 2500;
                    const int KeptEvents = 1500;
                    if (lines.Length > MaxStoredLines)
                    {
                        if (result.Count > KeptEvents)
                            result.RemoveRange(0, result.Count - KeptEvents);

                        var keep = new List<string>(result.Count);
                        foreach (MonitorEvent ev in result)
                            keep.Add(SerializeMonitorEvent(ser, ev));

                        string tmp = EventsPath + ".tmp";
                        File.WriteAllLines(tmp, keep.ToArray(), Utf8NoBom);
                        ReplaceFileFromTemp(tmp, EventsPath);
                    }
                }
                catch { }
            }
            return result;
        }

        public static void ClearAllEvents()
        {
            lock (FileLock)
            {
                try
                {
                    if (File.Exists(EventsPath))
                        File.WriteAllText(EventsPath, string.Empty, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static void LogCrash(string context, Exception ex)
        {
            lock (FileLock)
            {
                try
                {
                    string entry = string.Format(
                        CultureInfo.InvariantCulture,
                        "[{0}] [{1}] {2}\r\n\r\n",
                        MonitorEvent.FormatTimestamp(DateTime.Now), context, ex != null ? ex.ToString() : "(null)");
                    File.AppendAllText(CrashLogPath, entry, Encoding.UTF8);
                }
                catch { }
            }
        }

        private static string SerializeMonitorEvent(DataContractJsonSerializer ser, MonitorEvent ev)
        {
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, ev);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static void ReplaceFileFromTemp(string tmpPath, string destinationPath)
        {
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Replace(tmpPath, destinationPath, null);
                    return;
                }
                catch { }
                File.Copy(tmpPath, destinationPath, true);
                File.Delete(tmpPath);
            }
            else
            {
                File.Move(tmpPath, destinationPath);
            }
        }

        public static string BuildDiagnosticReport(
            TargetPortConfig target,
            PortSnapshot snap,
            HealthLevel health,
            int sessionDrops,
            int sessionDiskErrors,
            int sevenDayAnomalies,
            int sevenDayDiskErrors,
            List<MonitorEvent> events)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# LeftUsbGuard USB 端口健康诊断报告");
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "- **生成时间**：{0}", MonitorEvent.FormatTimestamp(DateTime.Now)));
            sb.AppendLine(string.Format("- **主机环境**：{0} ({1})", Environment.MachineName, Environment.OSVersion));
            sb.AppendLine(string.Format("- **软件版本**：{0}", AppInfo.DisplayVersion));
            sb.AppendLine();
            sb.AppendLine("## 1. 监控目标物理端口");
            if (target != null && target.IsConfigured)
            {
                sb.AppendLine(string.Format("- **端口别名**：{0}", target.EffectiveAlias));
                sb.AppendLine(string.Format("- **目标逻辑口**：Port #{0}", target.PortNumber));
                sb.AppendLine(string.Format("- **PCI 路径**：`{0}`", target.ShortLocationText));
                if (!string.IsNullOrWhiteSpace(target.PortLocationPathAcpi))
                    sb.AppendLine(string.Format("- **ACPI 路径**：`{0}`", target.PortLocationPathAcpi));
                if (!string.IsNullOrWhiteSpace(target.HubInstanceId))
                    sb.AppendLine(string.Format("- **Hub 实例**：`{0}`", target.HubInstanceId));
                if (snap != null)
                {
                    sb.AppendLine(string.Format("- **物理接口能力**：{0}", snap.PortCapabilityText));
                    sb.AppendLine(string.Format("- **当前活跃通道**：{0}", snap.ActiveLaneText));
                    if (snap.CompanionPortNumber > 0)
                        sb.AppendLine(string.Format("- **配对逻辑通道**：{0}", snap.CompanionText));
                }
            }
            else
            {
                sb.AppendLine("- 尚未绑定目标端口。");
            }

            sb.AppendLine();
            sb.AppendLine("## 2. 当前实时硬件快照");
            sb.AppendLine(string.Format("- **健康评级**：{0}", health == HealthLevel.Critical ? "异常警报 (Critical)" : health == HealthLevel.Warning ? "轻度预警 (Warning)" : "健康稳定 (Healthy)"));
            sb.AppendLine(string.Format("- **Root Hub 探针**：{0}", snap.HubAccessible ? "在线可读" : ("不可访问 (" + snap.HubError + ")")));
            sb.AppendLine(string.Format("- **端口硬件能力**：{0}  |  活跃通道：{1}", snap.PortCapabilityText, snap.ActiveLaneText));
            if (snap.CompanionPortNumber > 0)
                sb.AppendLine(string.Format("- **配对通道拓扑**：{0}", snap.CompanionText));
            sb.AppendLine(string.Format("- **连接状态**：{0} (Code {1})", snap.ConnectionStatusText, snap.ConnectionStatus));
            if (snap.IsConnected)
            {
                sb.AppendLine(string.Format("- **接入设备**：{0} [{1}]", snap.DeviceName, snap.RoleTag));
                sb.AppendLine(string.Format("- **VID:PID**：`{0}` | 协议 `{1}` | 协商速率 `{2}` | 总线地址 `Addr={3}`",
                    snap.VidPid, snap.UsbSpecText, snap.SpeedText, snap.DeviceAddress));
                if (snap.DiskNumbers.Count > 0)
                    sb.AppendLine(string.Format("- **映射磁盘**：Harddisk{0} {1}",
                        string.Join(",", snap.DiskNumbers.ToArray()),
                        snap.DriveLetters.Count > 0 ? "(" + string.Join(" ", snap.DriveLetters.ToArray()) + ")" : ""));
                if (snap.ProblemCode != 0 || snap.ChildProblems.Count > 0)
                    sb.AppendLine(string.Format("- **PnP 异常码**：Code {0} {1} {2}",
                        snap.ProblemCode, snap.ProblemDescription, string.Join("; ", snap.ChildProblems.ToArray())));
            }

            sb.AppendLine();
            sb.AppendLine("## 3. 异常统计摘要");
            sb.AppendLine(string.Format("- **本次运行瞬断 / 复位**：{0} 次", sessionDrops));
            sb.AppendLine(string.Format("- **本次运行存储 I/O 报错**：{0} 条", sessionDiskErrors));
            sb.AppendLine(string.Format("- **近 7 天异常记录总数**：{0} 次", sevenDayAnomalies));
            sb.AppendLine(string.Format("- **近 7 天存储 I/O 累计报错**：{0} 条", sevenDayDiskErrors));

            // Per-category breakdown helps distinguish an isolated port reset from a sustained I/O fault.
            sb.AppendLine();
            sb.AppendLine("### 近 7 天异常类型分布");
            sb.AppendLine();
            sb.AppendLine("| 类型 | 记录数 | 累计次数 |");
            sb.AppendLine("|---|---|---|");
            var categoryTotals = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            DateTime sevenDayCutoff = DateTime.Now.AddDays(-7);
            if (events != null)
            {
                foreach (MonitorEvent ev in events)
                {
                    if (ev == null || ev.Severity < (int)EventSeverity.Warning) continue;
                    if (ev.ParsedTime < sevenDayCutoff) continue;
                    string category = string.IsNullOrWhiteSpace(ev.Category) ? "未分类" : ev.Category;
                    int[] totals;
                    if (!categoryTotals.TryGetValue(category, out totals))
                    {
                        totals = new int[2];
                        categoryTotals[category] = totals;
                    }
                    totals[0]++;
                    totals[1] += Math.Max(1, ev.Count);
                }
            }
            var orderedCategories = new List<KeyValuePair<string, int[]>>(categoryTotals);
            orderedCategories.Sort((a, b) =>
            {
                int byTotal = b.Value[1].CompareTo(a.Value[1]);
                if (byTotal != 0) return byTotal;
                return b.Value[0].CompareTo(a.Value[0]);
            });
            int categoryRows = 0;
            foreach (var pair in orderedCategories)
            {
                sb.AppendLine(string.Format("| {0} | {1} | {2} |",
                    pair.Key.Replace("|", "\\|"), pair.Value[0], pair.Value[1]));
                categoryRows++;
            }
            if (categoryRows == 0)
                sb.AppendLine("| 正常 | 0 | 0 |");

            sb.AppendLine();
            sb.AppendLine("## 4. 近期异常事件记录（最多最近 150 条）");
            sb.AppendLine();
            sb.AppendLine("| 时间 | 级别 | 类型 | 设备 | 详情 |");
            sb.AppendLine("|---|---|---|---|---|");
            int written = 0;
            if (events != null)
            {
                for (int i = events.Count - 1; i >= 0 && written < 150; i--)
                {
                    MonitorEvent ev = events[i];
                    if (ev.Severity < (int)EventSeverity.Warning) continue;
                    string sev = ev.SeverityEnum == EventSeverity.Critical ? "严重" : "警告";
                    string safeMsg = (ev.Message ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
                    string safeDev = (ev.DeviceName ?? "-").Replace("|", "\\|");
                    sb.AppendLine(string.Format("| {0} | {1} | {2} | {3} | {4} |",
                        ev.Timestamp, sev, ev.Category, safeDev, safeMsg));
                    written++;
                }
            }
            if (written == 0)
            {
                sb.AppendLine("| - | 正常 | - | - | 当前周期内无警告或严重异常记录 |");
            }

            return sb.ToString();
        }
    }
}
