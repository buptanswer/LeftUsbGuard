using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LeftUsbGuard
{
    static class Program
    {
        private const string MutexName = "Local\\LeftUsbGuard_SingleInstance_Mutex_v1";
        private const string ShowEventName = "Local\\LeftUsbGuard_ShowWindow_Event_v1";
        private const int ATTACH_PARENT_PROCESS = -1;

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        static int Main(string[] args)
        {
            string[] safeArgs = args ?? new string[0];

            // CLI modes (work seamlessly in PowerShell/CMD/CI without launching GUI)
            if (HasFlag(safeArgs, "--version", "-v"))
            {
                EnsureConsole();
                Console.WriteLine(AppInfo.DisplayVersion);
                return 0;
            }

            if (HasFlag(safeArgs, "--help", "-h", "/?"))
            {
                EnsureConsole();
                Console.WriteLine(AppInfo.DisplayVersion + " - Physical USB Port Health Sentinel");
                Console.WriteLine("Usage:");
                Console.WriteLine("  LeftUsbGuard.exe                  Launch dashboard GUI");
                Console.WriteLine("  LeftUsbGuard.exe --minimized (-m) Launch silently in system tray");
                Console.WriteLine("  LeftUsbGuard.exe --probe          Probe configured target USB port and write last_probe.txt");
                Console.WriteLine("  LeftUsbGuard.exe --list-ports     Enumerate all USB hubs and physical ports on this PC");
                Console.WriteLine("  LeftUsbGuard.exe --selftest       Run automated hardware & storage self-diagnostics");
                Console.WriteLine("  LeftUsbGuard.exe --version (-v)   Print version information");
                return 0;
            }

            if (HasFlag(safeArgs, "--list-ports"))
            {
                EnsureConsole();
                return RunListPorts();
            }

            if (HasFlag(safeArgs, "--probe"))
            {
                EnsureConsole();
                return RunProbe();
            }

            if (HasFlag(safeArgs, "--selftest"))
            {
                EnsureConsole();
                return RunSelfTest();
            }

            // Global crash handlers for GUI session
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => AppStorage.LogCrash("UIThread", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => AppStorage.LogCrash("AppDomain", e.ExceptionObject as Exception);

            NativeUsb.EnableHighDpi();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (EventWaitHandle existing = EventWaitHandle.OpenExisting(ShowEventName))
                        {
                            existing.Set();
                        }
                    }
                    catch { }
                    return 0;
                }

                bool startMinimized = HasFlag(safeArgs, "--minimized", "-m");

                AppConfig cfg = AppStorage.LoadConfig();
                using (var engine = new UsbMonitorEngine(cfg))
                using (var form = new MainForm(engine, startMinimized))
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                using (var stopWait = new ManualResetEvent(false))
                {
                    var wakeThread = new Thread(() =>
                    {
                        WaitHandle[] handles = new WaitHandle[] { showEvent, stopWait };
                        while (true)
                        {
                            int idx = WaitHandle.WaitAny(handles);
                            if (idx == 0)
                            {
                                form.ShowAndActivate();
                            }
                            else
                            {
                                break;
                            }
                        }
                    })
                    { IsBackground = true };
                    wakeThread.Start();

                    engine.Start();
                    Application.Run(form);

                    stopWait.Set();
                    wakeThread.Join(500);
                }
            }

            return 0;
        }

        private static bool HasFlag(string[] args, params string[] names)
        {
            foreach (string a in args)
            {
                foreach (string n in names)
                {
                    if (string.Equals(a, n, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static void EnsureConsole()
        {
            try
            {
                if (!Console.IsOutputRedirected)
                    AttachConsole(ATTACH_PARENT_PROCESS);
            }
            catch { }

            try
            {
                // Windows PowerShell 7, CI pipes and most modern terminals expect UTF-8 from native tools.
                Console.OutputEncoding = new UTF8Encoding(false);
            }
            catch { }

            try
            {
                // Console.OutputEncoding only changes the console code page on .NET Framework; an already
                // redirected Console.Out can keep the legacy OEM encoding, so replace the writer explicitly.
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            }
            catch { }
        }

        private static int RunListPorts()
        {
            List<UsbHubSummary> hubs = NativeUsb.EnumerateAllUsbPorts();
            Console.WriteLine("Discovered {0} USB Hub(s):", hubs.Count);
            Console.WriteLine();
            foreach (UsbHubSummary hub in hubs)
            {
                if (hub.IsVirtualHub)
                {
                    Console.WriteLine("[VIRT] {0} ({1}, {2} virtual ports — skipped)", hub.DisplayName, hub.ControllerName, hub.NumberOfPorts);
                    continue;
                }
                Console.WriteLine("[{0}] {1}  (Ports: {2}, Accessible: {3})",
                    hub.IsRootHub ? "ROOT" : "HUB ", hub.DisplayName, hub.NumberOfPorts, hub.Accessible);
                if (!string.IsNullOrWhiteSpace(hub.ControllerName))
                    Console.WriteLine("  Controller : {0}", hub.ControllerName);
                Console.WriteLine("  PCI Path   : {0}", string.IsNullOrWhiteSpace(hub.LocationPathPci) ? "(none)" : hub.LocationPathPci);
                Console.WriteLine("  InstanceId : {0}", hub.InstanceId);
                if (!string.IsNullOrWhiteSpace(hub.Error))
                    Console.WriteLine("  Error      : {0}", hub.Error);

                foreach (UsbPortSummary p in hub.Ports)
                {
                    string lane = p.LaneSupportsUsb3 ? "USB 3.x" : (p.LaneSupportsUsb2 ? "USB 2.0" : "USB ?");
                    string connector = (p.PortSupportsUsb3 ? "USB 3.x" : "USB 2.0") + (p.IsTypeC ? " Type-C" : string.Empty);
                    string pair = p.CompanionPortNumber > 0
                        ? "  ⇄ " + (string.IsNullOrEmpty(p.CompanionHubDisplayName) ? string.Empty : p.CompanionHubDisplayName + " ") + "Port #" + p.CompanionPortNumber
                        : string.Empty;
                    Console.WriteLine("    Port #{0,-2} 通道 {1,-7} 接口 {2,-15} | {3,-16} | {4,-9} | {5} ({6}){7}",
                        p.PortNumber, lane, connector, p.SpeedShortText, p.VidPid, p.DeviceName, p.RoleTag, pair);
                }
                Console.WriteLine();
            }
            return 0;
        }

        private static int RunProbe()
        {
            AppConfig cfg = AppStorage.LoadConfig();
            TargetPortConfig target = cfg.TargetPort;
            if (target == null || !target.IsConfigured)
                target = NativeUsb.TryAutoDetectDefaultTarget();

            PortSnapshot snap = NativeUsb.CapturePortSnapshot(target, true);
            string summary = string.Format(
                "Alias={0}\r\nLocation={1}\r\nRootHub={2}\r\nHubAccessible={3} HubError={4}\r\nPort={5} Capability={6} Status={7} ({8})\r\nActiveLane={18} Companion={19}\r\nDevice={9} VID:PID={10} Role={11}\r\nSpeed={12} Spec={13} Addr={14} Problem={15}\r\nDisks={16} Drives={17}\r\n",
                snap.TargetAlias, snap.PortLocationPath, snap.RootHubPath,
                snap.HubAccessible, snap.HubError,
                snap.PortNumber, snap.PortCapabilityText, snap.ConnectionStatus, snap.ConnectionStatusText,
                snap.DeviceName, snap.VidPid, snap.RoleTag,
                snap.SpeedText, snap.UsbSpecText, snap.DeviceAddress, snap.ProblemCode,
                string.Join(",", snap.DiskNumbers.ToArray()), string.Join(",", snap.DriveLetters.ToArray()),
                snap.ActiveLaneText, snap.CompanionText);

            File.WriteAllText(Path.Combine(AppStorage.DataDir, "last_probe.txt"), summary, Encoding.UTF8);
            Console.Write(summary);
            return snap.IsConfigured && snap.HubAccessible ? 0 : 1;
        }

        private static int RunSelfTest()
        {
            int failures = 0;
            Console.WriteLine("=== " + AppInfo.DisplayVersion + " Self-Test ===");

            // 0. Shared version metadata must agree with the compiled assembly version.
            try
            {
                Version assemblyVersion = typeof(Program).Assembly.GetName().Version;
                string expectedVersion = AppInfo.Version + ".0";
                if (assemblyVersion != null &&
                    string.Equals(assemblyVersion.ToString(), expectedVersion, StringComparison.Ordinal))
                {
                    Console.WriteLine("[PASS] Version metadata ({0}).", AppInfo.DisplayVersion);
                }
                else
                {
                    Console.WriteLine("[FAIL] Assembly version ({0}) does not match AppInfo ({1}).",
                        assemblyVersion, expectedVersion);
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Version metadata test: " + ex.Message);
                failures++;
            }

            // 1. Config serialization & defaults normalization
            try
            {
                var cfg = new AppConfig { PollIntervalMs = 0, CriticalDropGapSeconds = 999, TrayHintShown = true };
                cfg.Normalize();
                AppConfig clone = cfg.Clone();
                if (cfg.PollIntervalMs < 500 || cfg.CriticalDropGapSeconds > cfg.MicroDisconnectWindowSeconds ||
                    !clone.TrayHintShown || new AppConfig().TrayHintShown)
                {
                    Console.WriteLine("[FAIL] AppConfig.Normalize bounds check failed.");
                    failures++;
                }
                else
                {
                    Console.WriteLine("[PASS] AppConfig defaults & normalization.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] AppConfig test: " + ex.Message);
                failures++;
            }

            // 2. Problem code classifier (ensure benign safe-eject Code 47 is NOT flagged as critical)
            if (NativeUsb.IsBenignProblemCode(47) && !NativeUsb.IsBenignProblemCode(43))
            {
                Console.WriteLine("[PASS] CM_PROB classifier (Code 47 benign, Code 43 critical).");
            }
            else
            {
                Console.WriteLine("[FAIL] CM_PROB classifier mismatch.");
                failures++;
            }

            // 3. USB Hub & Port enumeration
            try
            {
                List<UsbHubSummary> hubs = NativeUsb.EnumerateAllUsbPorts();
                int totalPorts = hubs.Sum(h => h.Ports.Count);
                Console.WriteLine("[PASS] Enumerated {0} USB Hub(s), {1} physical port(s).", hubs.Count, totalPorts);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] EnumerateAllUsbPorts threw: " + ex.Message);
                failures++;
            }

            // 4. Internal disk detection (fast Win32 SetupDi + IOCTL_STORAGE_GET_DEVICE_NUMBER)
            try
            {
                HashSet<int> internalDisks = NativeUsb.GetInternalDiskIndices();
                Console.WriteLine("[PASS] Internal non-USB disks detected: [{0}].", string.Join(",", internalDisks.ToArray()));
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] GetInternalDiskIndices threw: " + ex.Message);
                failures++;
            }

            // 5. Target port probe & diagnostic report generation
            try
            {
                TargetPortConfig defTarget = NativeUsb.TryAutoDetectDefaultTarget();
                PortSnapshot snap = NativeUsb.CapturePortSnapshot(defTarget, true);
                var sampleEvents = new List<MonitorEvent>
                {
                    new MonitorEvent
                    {
                        Timestamp = MonitorEvent.FormatTimestamp(DateTime.Now),
                        Severity = (int)EventSeverity.Warning,
                        Category = "SELFTEST磁盘事件",
                        DeviceName = "SelfTest",
                        Message = "synthetic event",
                        Count = 2
                    },
                    new MonitorEvent
                    {
                        Timestamp = MonitorEvent.FormatTimestamp(DateTime.Now.AddDays(-10)),
                        Severity = (int)EventSeverity.Critical,
                        Category = "SELFTEST过期事件",
                        DeviceName = "SelfTest",
                        Message = "expired synthetic event",
                        Count = 1
                    }
                };
                string report = AppStorage.BuildDiagnosticReport(defTarget, snap, HealthLevel.Healthy, 0, 0, 1, 2, sampleEvents);
                int categoryStart = report.IndexOf("近 7 天异常类型分布", StringComparison.Ordinal);
                int categoryEnd = categoryStart >= 0 ? report.IndexOf("## 4.", categoryStart, StringComparison.Ordinal) : -1;
                string categorySection = (categoryStart >= 0 && categoryEnd > categoryStart)
                    ? report.Substring(categoryStart, categoryEnd - categoryStart)
                    : string.Empty;
                if (report.Contains(AppInfo.DisplayVersion) &&
                    report.Contains("近 7 天异常类型分布") &&
                    categorySection.Contains("SELFTEST磁盘事件") &&
                    !categorySection.Contains("SELFTEST过期事件"))
                    Console.WriteLine("[PASS] Port snapshot & Markdown diagnostic report builder (AutoTarget={0}, HubAccessible={1}).",
                        defTarget != null ? defTarget.EffectiveAlias : "none", snap.HubAccessible);
                else
                {
                    Console.WriteLine("[FAIL] Diagnostic report missing version/category structure or failed cutoff.");
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Snapshot/report test threw: " + ex.Message);
                failures++;
            }

            // 6. Culture-independent timestamp round-trip
            try
            {
                DateTime stamp = new DateTime(2026, 12, 14, 4, 5, 6);
                string formatted = MonitorEvent.FormatTimestamp(stamp);
                var stamped = new MonitorEvent { Timestamp = formatted };
                if (formatted == "2026-12-14 04:05:06" && stamped.ParsedTime == stamp)
                    Console.WriteLine("[PASS] Timestamp formatting/parsing is culture-independent.");
                else
                {
                    Console.WriteLine("[FAIL] Timestamp round-trip mismatch: '{0}' -> {1}.", formatted, stamped.ParsedTime);
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Timestamp test threw: " + ex.Message);
                failures++;
            }

            // 7. Disk event extraction must work from event properties (153/157/158) and fallback text.
            try
            {
                int fromProperty = UsbMonitorEngine.ExtractDiskIndex(new[] { @"\Device\Harddisk3\DR57" }, null);
                int fromMessage = UsbMonitorEngine.ExtractDiskIndex(null, "The driver detected a controller error on \\Device\\Harddisk2\\DR51.");
                int fromDiskText = UsbMonitorEngine.ExtractDiskIndex(null, "Disk 4 has the same disk identifiers as one or more disks.");
                int fromChinese = UsbMonitorEngine.ExtractDiskIndex(null, "磁盘 5 存在异常。");
                if (fromProperty == 3 && fromMessage == 2 && fromDiskText == 4 && fromChinese == 5)
                    Console.WriteLine("[PASS] Disk event index extraction (properties, path text, 'Disk N', Chinese).");
                else
                {
                    Console.WriteLine("[FAIL] Disk event extraction mismatch: {0}, {1}, {2}, {3}.",
                        fromProperty, fromMessage, fromDiskText, fromChinese);
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Disk event extraction test threw: " + ex.Message);
                failures++;
            }

            // 8. Companion topology detection on this machine (informational; zero pairs is valid on old hardware).
            try
            {
                List<UsbHubSummary> hubs = NativeUsb.EnumerateAllUsbPorts();
                int paired = hubs.Sum(h => h.Ports.Count(p => p.CompanionPortNumber > 0));
                int typeC = hubs.Sum(h => h.Ports.Count(p => p.IsTypeC));
                string normalized = NativeUsb.NormalizeSymLink(@"\\?\usb#root_hub30#5&7ED1145&0&0#{f18a0e88-c30c-11d0-8815-00a0c906bed8}");
                if (normalized == "usb#root_hub30#5&7ed1145&0&0#{f18a0e88-c30c-11d0-8815-00a0c906bed8}")
                    Console.WriteLine("[PASS] Companion topology: {0} paired logical port(s), {1} Type-C port(s).", paired, typeC);
                else
                {
                    Console.WriteLine("[FAIL] Symlink normalization mismatch: {0}", normalized);
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Companion topology test threw: " + ex.Message);
                failures++;
            }

            Console.WriteLine(failures == 0 ? "=== ALL SELF-TESTS PASSED ===" : string.Format("=== {0} SELF-TEST(S) FAILED ===", failures));
            return failures == 0 ? 0 : 1;
        }
    }
}
