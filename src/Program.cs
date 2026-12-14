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
            if (HasFlag(safeArgs, "--help", "-h", "/?"))
            {
                EnsureConsole();
                Console.WriteLine("LeftUsbGuard v2.0.0 - Physical USB Port Health Sentinel");
                Console.WriteLine("Usage:");
                Console.WriteLine("  LeftUsbGuard.exe                  Launch dashboard GUI");
                Console.WriteLine("  LeftUsbGuard.exe --minimized (-m) Launch silently in system tray");
                Console.WriteLine("  LeftUsbGuard.exe --probe          Probe configured target USB port and write last_probe.txt");
                Console.WriteLine("  LeftUsbGuard.exe --list-ports     Enumerate all USB hubs and physical ports on this PC");
                Console.WriteLine("  LeftUsbGuard.exe --selftest       Run automated hardware & storage self-diagnostics");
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
                {
                    AttachConsole(ATTACH_PARENT_PROCESS);
                    Console.OutputEncoding = Encoding.UTF8;
                }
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
                    Console.WriteLine("    Port #{0,-2} [{1,-7}] {2,-14} | {3,-9} | {4} ({5})",
                        p.PortNumber,
                        p.PortSupportsUsb3 ? "USB 3.x" : "USB 2.0",
                        p.SpeedShortText,
                        p.VidPid,
                        p.DeviceName,
                        p.RoleTag);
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
                "Alias={0}\r\nLocation={1}\r\nRootHub={2}\r\nHubAccessible={3} HubError={4}\r\nPort={5} Capability={6} Status={7} ({8})\r\nDevice={9} VID:PID={10} Role={11}\r\nSpeed={12} Spec={13} Addr={14} Problem={15}\r\nDisks={16} Drives={17}\r\n",
                snap.TargetAlias, snap.PortLocationPath, snap.RootHubPath,
                snap.HubAccessible, snap.HubError,
                snap.PortNumber, snap.PortCapabilityText, snap.ConnectionStatus, snap.ConnectionStatusText,
                snap.DeviceName, snap.VidPid, snap.RoleTag,
                snap.SpeedText, snap.UsbSpecText, snap.DeviceAddress, snap.ProblemCode,
                string.Join(",", snap.DiskNumbers.ToArray()), string.Join(",", snap.DriveLetters.ToArray()));

            File.WriteAllText(Path.Combine(AppStorage.DataDir, "last_probe.txt"), summary, Encoding.UTF8);
            Console.Write(summary);
            return snap.IsConfigured && snap.HubAccessible ? 0 : 1;
        }

        private static int RunSelfTest()
        {
            int failures = 0;
            Console.WriteLine("=== LeftUsbGuard v2.0.0 Self-Test ===");

            // 1. Config serialization & defaults normalization
            try
            {
                var cfg = new AppConfig { PollIntervalMs = 0, CriticalDropGapSeconds = 999 };
                cfg.Normalize();
                if (cfg.PollIntervalMs < 500 || cfg.CriticalDropGapSeconds > cfg.MicroDisconnectWindowSeconds)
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
                string report = AppStorage.BuildDiagnosticReport(defTarget, snap, HealthLevel.Healthy, 0, 0, 0, 0, new List<MonitorEvent>());
                if (report.Contains("LeftUsbGuard"))
                    Console.WriteLine("[PASS] Port snapshot & Markdown diagnostic report builder (AutoTarget={0}, HubAccessible={1}).",
                        defTarget != null ? defTarget.EffectiveAlias : "none", snap.HubAccessible);
                else
                {
                    Console.WriteLine("[FAIL] Diagnostic report missing header.");
                    failures++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] Snapshot/report test threw: " + ex.Message);
                failures++;
            }

            Console.WriteLine(failures == 0 ? "=== ALL SELF-TESTS PASSED ===" : string.Format("=== {0} SELF-TEST(S) FAILED ===", failures));
            return failures == 0 ? 0 : 1;
        }
    }
}
