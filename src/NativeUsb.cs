using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace LeftUsbGuard
{
    public static class NativeUsb
    {
        public static readonly Guid GUID_DEVINTERFACE_USB_HUB = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8");
        public static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
        public static readonly Guid GUID_DEVINTERFACE_HID = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        public static readonly Guid GUID_DEVINTERFACE_DISK = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1;
        private const uint FILE_SHARE_WRITE = 2;
        private const uint OPEN_EXISTING = 3;

        private const uint IOCTL_USB_GET_NODE_INFORMATION = 0x00220408;
        private const uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX = 0x00220448;
        private const uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2 = 0x0022045C;
        private const uint IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES = 0x00220458;
        private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;

        private const uint FILE_DEVICE_DISK = 0x00000007;

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;

        public const int WM_DEVICECHANGE = 0x0219;
        public const int DBT_DEVNODES_CHANGED = 0x0007;
        public const int DBT_DEVICEARRIVAL = 0x8000;
        public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 5;
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        private static readonly Regex VidPidRegex = new Regex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 2 };
        private static readonly DEVPROPKEY DEVPKEY_Device_CompatibleIds = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 4 };
        private static readonly DEVPROPKEY DEVPKEY_Device_Class = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 9 };
        private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };
        private static readonly DEVPROPKEY DEVPKEY_Device_Address = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 30 };
        private static readonly DEVPROPKEY DEVPKEY_Device_LocationPaths = new DEVPROPKEY { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 37 };
        private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new DEVPROPKEY { fmtid = new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), pid = 4 };

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_DEVICE_NUMBER
        {
            public uint DeviceType;
            public uint DeviceNumber;
            public uint PartitionNumber;
        }

        private class HubEntry
        {
            public string SymLink;
            public uint DevInst;
            public string InstanceId;
            public string[] LocationPaths;
            public string LocationPathPci;
            public string LocationPathAcpi;
            public string DisplayName;
            public string ControllerName;
            public bool IsRootHub;
        }

        private struct ConnectionIoctlData
        {
            public bool Accessible;
            public string Error;
            public ushort BcdUsb;
            public byte DeviceClass;
            public ushort VendorId;
            public ushort ProductId;
            public byte Speed;
            public bool DeviceIsHub;
            public ushort DeviceAddress;
            public int NumberOfOpenPipes;
            public int ConnectionStatus;
            public bool PortSupportsUsb2;
            public bool PortSupportsUsb3;
            public bool OperatingAtSuperSpeed;
            public bool OperatingAtSuperSpeedPlus;
            public bool SuperSpeedCapable;
        }

        private class PortConnectorInfo
        {
            public bool Accessible;
            public bool IsUserConnectable;
            public bool HasMultipleCompanions;
            public bool IsTypeC;
            public int CompanionPortNumber;
            public string CompanionHubSymLink = string.Empty;
        }

        private class PortConnectorRecord
        {
            public UsbPortSummary Port;
            public PortConnectorInfo Connector;
            public string OwnHubSymLink;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetProcessDPIAware();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr NotificationFilter, int Flags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterDeviceNotification(IntPtr Handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, int nInBufferSize,
            IntPtr lpOutBuffer, int nOutBufferSize,
            out int lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid,
            uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
            IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize,
            out uint RequiredSize, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Child(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Sibling(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_IDW(uint dnDevInst, StringBuilder Buffer, int BufferLen, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_DevNode_PropertyW(
            uint dnDevInst, ref DEVPROPKEY PropertyKey, out uint PropertyType,
            byte[] PropertyBuffer, ref uint PropertyBufferSize, uint ulFlags);

        public static void EnableHighDpi()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    SetProcessDPIAware();
            }
            catch
            {
                try { SetProcessDPIAware(); } catch { }
            }
        }

        public static void EnableDarkTitleBar(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
                }
            }
            catch { }
        }

        public static IntPtr RegisterUsbNotifications(IntPtr hwnd, Guid interfaceGuid)
        {
            var dbi = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf(typeof(DEV_BROADCAST_DEVICEINTERFACE)),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_reserved = 0,
                dbcc_classguid = interfaceGuid
            };
            IntPtr ptr = Marshal.AllocHGlobal(dbi.dbcc_size);
            try
            {
                Marshal.StructureToPtr(dbi, ptr, false);
                return RegisterDeviceNotification(hwnd, ptr, DEVICE_NOTIFY_WINDOW_HANDLE);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public static TargetPortConfig TryAutoDetectDefaultTarget()
        {
            // Auto-detect known Mechrevo Wujie 15X left USB 2.0 port if present on this machine
            TargetPortConfig wujie = TargetPortConfig.CreateMechrevoWujie15XLeftPort();
            List<HubEntry> hubs = EnumerateHubEntries();
            foreach (HubEntry hub in hubs)
            {
                if (string.Equals(hub.LocationPathPci, wujie.HubLocationPath, StringComparison.OrdinalIgnoreCase))
                {
                    wujie.HubInstanceId = hub.InstanceId;
                    return wujie;
                }
            }
            return null;
        }

        public static List<UsbHubSummary> EnumerateAllUsbPorts()
        {
            var result = new List<UsbHubSummary>();
            var connectorRecords = new List<PortConnectorRecord>();
            List<HubEntry> hubs = EnumerateHubEntries();

            foreach (HubEntry hub in hubs)
            {
                bool isVirtual = hub.IsRootHub && string.IsNullOrWhiteSpace(hub.LocationPathPci);
                var summary = new UsbHubSummary
                {
                    InstanceId = hub.InstanceId,
                    SymLink = hub.SymLink,
                    DisplayName = hub.DisplayName,
                    ControllerName = hub.ControllerName,
                    LocationPathPci = hub.LocationPathPci,
                    LocationPathAcpi = hub.LocationPathAcpi,
                    IsRootHub = hub.IsRootHub,
                    IsVirtualHub = isVirtual
                };

                // Build map of direct child devnodes by port number
                Dictionary<int, uint> childrenByPort = MapDirectChildrenByPort(hub.DevInst, hub.LocationPathPci);

                try
                {
                    using (var h = CreateFile(hub.SymLink, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                    {
                        if (h.IsInvalid)
                        {
                            summary.Error = "无法打开 Hub (错误码 " + Marshal.GetLastWin32Error() + ")";
                        }
                        else
                        {
                            int numPorts;
                            string nodeErr;
                            if (QueryHubPortCount(h, out numPorts, out nodeErr))
                            {
                                summary.Accessible = true;
                                summary.NumberOfPorts = numPorts;

                                for (int port = 1; port <= numPorts; port++)
                                {
                                    ConnectionIoctlData io = QueryPortConnectionIoctl(h, port);
                                    PortConnectorInfo connector = QueryPortConnectorProperties(h, port);
                                    var ps = new UsbPortSummary
                                    {
                                        HubInstanceId = hub.InstanceId,
                                        HubSymLink = hub.SymLink,
                                        HubDisplayName = hub.DisplayName,
                                        HubControllerName = hub.ControllerName,
                                        HubLocationPathPci = hub.LocationPathPci,
                                        HubLocationPathAcpi = hub.LocationPathAcpi,
                                        IsRootHub = hub.IsRootHub,
                                        IsVirtualHub = isVirtual,
                                        PortNumber = port,
                                        PortLocationPathPci = string.IsNullOrWhiteSpace(hub.LocationPathPci)
                                            ? string.Empty
                                            : (hub.LocationPathPci + "#USB(" + port + ")"),
                                        // ACPI node names are firmware-specific (PRT/HS/SS/...): only fill this
                                        // from a real child device below, never from a guessed suffix.
                                        PortLocationPathAcpi = string.Empty,
                                        LaneSupportsUsb2 = io.PortSupportsUsb2,
                                        LaneSupportsUsb3 = io.PortSupportsUsb3,
                                        PortSupportsUsb2 = io.PortSupportsUsb2,
                                        PortSupportsUsb3 = io.PortSupportsUsb3,
                                        IsTypeC = connector.IsTypeC,
                                        CompanionPortNumber = connector.CompanionPortNumber,
                                        ConnectionStatus = io.ConnectionStatus,
                                        ConnectionStatusText = FormatConnectionStatus(io.ConnectionStatus),
                                        VendorId = io.VendorId,
                                        ProductId = io.ProductId,
                                        Speed = io.Speed,
                                        OperatingAtSuperSpeed = io.OperatingAtSuperSpeed,
                                        OperatingAtSuperSpeedPlus = io.OperatingAtSuperSpeedPlus,
                                        DeviceIsHub = io.DeviceIsHub,
                                        DeviceAddress = io.DeviceAddress
                                    };
                                    connectorRecords.Add(new PortConnectorRecord
                                    {
                                        Port = ps,
                                        Connector = connector,
                                        OwnHubSymLink = hub.SymLink
                                    });

                                    uint childInst;
                                    if (childrenByPort.TryGetValue(port, out childInst))
                                    {
                                        var tempSnap = new PortSnapshot
                                        {
                                            PortNumber = port,
                                            ConnectionStatus = io.ConnectionStatus,
                                            VendorId = io.VendorId,
                                            ProductId = io.ProductId,
                                            DeviceClass = io.DeviceClass,
                                            DeviceIsHub = io.DeviceIsHub
                                        };
                                        var tempDisks = new List<uint>();
                                        PopulateFromDevNode(childInst, tempSnap, tempDisks);

                                        ps.InstanceId = tempSnap.InstanceId;
                                        ps.DeviceName = tempSnap.DeviceName;
                                        ps.RoleTag = tempSnap.RoleTag;
                                        if (ps.VendorId == 0 && ps.ProductId == 0)
                                        {
                                            ps.VendorId = tempSnap.VendorId;
                                            ps.ProductId = tempSnap.ProductId;
                                        }

                                        // Capture real ACPI location path if reported by child
                                        string[] childLocs = GetStringListProperty(childInst, DEVPKEY_Device_LocationPaths);
                                        foreach (string loc in childLocs)
                                        {
                                            if (loc.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase))
                                                ps.PortLocationPathPci = loc;
                                            else if (loc.StartsWith("ACPI", StringComparison.OrdinalIgnoreCase))
                                                ps.PortLocationPathAcpi = loc;
                                        }
                                    }
                                    else if (ps.IsConnected)
                                    {
                                        ps.DeviceName = "USB 设备 (" + ps.VidPid + ")";
                                        ps.RoleTag = ps.DeviceIsHub ? "USB 集线器" : "通用 USB 设备";
                                    }
                                    else
                                    {
                                        ps.DeviceName = "空闲端口";
                                        ps.RoleTag = "空闲";
                                    }

                                    summary.Ports.Add(ps);
                                }
                            }
                            else
                            {
                                summary.Error = nodeErr;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    summary.Error = ex.Message;
                }

                result.Add(summary);
            }

            // Resolve companion lanes in a second pass, now that every hub/port has been scanned.
            var hubsBySymLink = new Dictionary<string, UsbHubSummary>(StringComparer.OrdinalIgnoreCase);
            foreach (UsbHubSummary summary in result)
            {
                string symKey = NormalizeSymLink(summary.SymLink);
                if (!string.IsNullOrEmpty(symKey) && !hubsBySymLink.ContainsKey(symKey))
                    hubsBySymLink[symKey] = summary;
            }

            foreach (PortConnectorRecord record in connectorRecords)
            {
                UsbPortSummary ps = record.Port;
                PortConnectorInfo connector = record.Connector;
                if (ps == null || connector == null || connector.CompanionPortNumber <= 0) continue;

                string ownKey = NormalizeSymLink(record.OwnHubSymLink);
                string companionKey = NormalizeSymLink(connector.CompanionHubSymLink);
                bool companionOnOtherHub = !string.IsNullOrEmpty(companionKey) &&
                                           !string.Equals(companionKey, ownKey, StringComparison.OrdinalIgnoreCase);

                UsbHubSummary companionHub;
                string lookupKey = companionOnOtherHub ? companionKey : ownKey;
                if (string.IsNullOrEmpty(lookupKey) || !hubsBySymLink.TryGetValue(lookupKey, out companionHub))
                    continue;

                UsbPortSummary companionPort = null;
                foreach (UsbPortSummary candidate in companionHub.Ports)
                {
                    if (candidate.PortNumber == connector.CompanionPortNumber)
                    {
                        companionPort = candidate;
                        break;
                    }
                }

                if (companionPort != null)
                {
                    ps.CompanionSupportsUsb3 = companionPort.LaneSupportsUsb3;
                    ps.PortSupportsUsb2 = ps.PortSupportsUsb2 || companionPort.LaneSupportsUsb2;
                    ps.PortSupportsUsb3 = ps.PortSupportsUsb3 || companionPort.LaneSupportsUsb3;
                }

                if (companionOnOtherHub)
                {
                    ps.CompanionHubInstanceId = companionHub.InstanceId;
                    ps.CompanionHubDisplayName = companionHub.DisplayName;
                }
            }

            // Sort physical PCI hubs first, then Root Hubs before external hubs, virtual hubs last
            result.Sort((a, b) =>
            {
                int v = a.IsVirtualHub.CompareTo(b.IsVirtualHub);
                if (v != 0) return v;
                int r = b.IsRootHub.CompareTo(a.IsRootHub);
                if (r != 0) return r;
                return string.Compare(a.LocationPathPci, b.LocationPathPci, StringComparison.OrdinalIgnoreCase);
            });

            return result;
        }

        private static bool TryQueryHubPort(
            HubEntry hub,
            int portNumber,
            out ConnectionIoctlData io,
            out PortConnectorInfo connector,
            out string error)
        {
            io = new ConnectionIoctlData();
            connector = new PortConnectorInfo();
            error = string.Empty;
            if (hub == null)
            {
                error = "未找到 USB Hub";
                return false;
            }

            try
            {
                using (var h = CreateFile(hub.SymLink, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid)
                    {
                        error = "无法打开 USB Hub，错误码 " + Marshal.GetLastWin32Error();
                        return false;
                    }

                    io = QueryPortConnectionIoctl(h, portNumber);
                    connector = QueryPortConnectorProperties(h, portNumber);
                    if (!io.Accessible)
                    {
                        error = io.Error ?? "USB 端口查询失败";
                        return false;
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static PortSnapshot CapturePortSnapshot(TargetPortConfig target, bool queryDiskMap)
        {
            var snap = new PortSnapshot();
            if (target == null || !target.IsConfigured)
            {
                snap.IsConfigured = false;
                snap.TargetAlias = "未绑定端口";
                snap.HubError = "尚未选择监控目标端口，请点击「选择/切换端口」锁定目标物理口";
                snap.RoleTag = "等待绑定";
                snap.DeviceName = "未绑定物理 USB 端口";
                return snap;
            }

            snap.IsConfigured = true;
            snap.TargetAlias = target.EffectiveAlias;
            snap.PortNumber = target.PortNumber;
            snap.HubLocationPath = target.HubLocationPath ?? string.Empty;
            snap.PortLocationPath = target.ShortLocationText;

            List<HubEntry> hubs = EnumerateHubEntries();
            HubEntry hub = ResolveTargetHub(target, hubs);
            if (hub == null)
            {
                snap.HubAccessible = false;
                snap.HubError = "未找到目标 USB Hub（如果是外置集线器，可能已拔出）";
                snap.RoleTag = "目标 Hub 离线";
                snap.DeviceName = "未检测到目标 Hub";
                return snap;
            }

            if (string.IsNullOrWhiteSpace(snap.HubLocationPath))
                snap.HubLocationPath = hub.LocationPathPci;

            // 1. Query the configured (primary) logical lane and its connector pairing.
            ConnectionIoctlData primaryIo;
            PortConnectorInfo primaryConnector;
            string primaryError;
            TryQueryHubPort(hub, target.PortNumber, out primaryIo, out primaryConnector, out primaryError);

            int companionPort = primaryConnector.CompanionPortNumber;
            HubEntry companionHub = null;
            PortConnectorInfo companionConnector = new PortConnectorInfo();
            if (companionPort > 0)
            {
                string ownKey = NormalizeSymLink(hub.SymLink);
                string companionKey = NormalizeSymLink(primaryConnector.CompanionHubSymLink);
                if (string.IsNullOrEmpty(companionKey) ||
                    string.Equals(companionKey, ownKey, StringComparison.OrdinalIgnoreCase))
                {
                    companionHub = hub;
                }
                else
                {
                    foreach (HubEntry candidate in hubs)
                    {
                        if (string.Equals(NormalizeSymLink(candidate.SymLink), companionKey, StringComparison.OrdinalIgnoreCase))
                        {
                            companionHub = candidate;
                            break;
                        }
                    }
                }
            }

            ConnectionIoctlData companionIo;
            string companionError;
            if (companionHub != null)
                TryQueryHubPort(companionHub, companionPort, out companionIo, out companionConnector, out companionError);
            else
            {
                companionIo = new ConnectionIoctlData();
                companionError = "未解析到配对通道所在 Hub";
            }

            // Normally only one lane of a physical connector has a device. If the configured lane is idle (or
            // merely resetting) while its companion has a device/error, follow the companion so USB2/USB3
            // negotiation changes do not look like an empty port.
            bool primaryConnected = primaryIo.Accessible && primaryIo.ConnectionStatus == 1;
            bool primaryIdle = primaryIo.Accessible && primaryIo.ConnectionStatus == 0;
            bool companionConnected = companionIo.Accessible && companionIo.ConnectionStatus == 1;
            bool companionActive = companionIo.Accessible && companionIo.ConnectionStatus != 0;
            bool useCompanion = companionHub != null &&
                                ((!primaryConnected && companionConnected) || (primaryIdle && companionActive));

            HubEntry activeHub = useCompanion ? companionHub : hub;
            int activePort = useCompanion ? companionPort : target.PortNumber;
            ConnectionIoctlData activeIo = useCompanion ? companionIo : primaryIo;
            string activeError = useCompanion ? companionError : primaryError;

            snap.ActivePortNumber = activePort;
            snap.OnCompanionPort = useCompanion;
            snap.CompanionPortNumber = companionPort;
            snap.CompanionHubName = (companionHub != null && !ReferenceEquals(companionHub, hub))
                ? companionHub.DisplayName
                : string.Empty;
            snap.IsTypeC = primaryConnector.IsTypeC || (companionHub != null && companionConnector.IsTypeC);
            snap.ActiveLaneSupportsUsb3 = activeIo.Accessible && activeIo.PortSupportsUsb3;
            snap.RootHubPath = activeHub != null ? activeHub.SymLink : hub.SymLink;

            // Connector-level capability is the union of both logical lanes.
            if (primaryIo.Accessible || companionIo.Accessible)
            {
                snap.PortSupportsUsb2 = (primaryIo.Accessible && primaryIo.PortSupportsUsb2) ||
                                        (companionIo.Accessible && companionIo.PortSupportsUsb2);
                snap.PortSupportsUsb3 = (primaryIo.Accessible && primaryIo.PortSupportsUsb3) ||
                                        (companionIo.Accessible && companionIo.PortSupportsUsb3);
            }

            snap.HubAccessible = activeIo.Accessible;
            snap.HubError = activeIo.Accessible ? string.Empty : (activeError ?? string.Empty);
            if (activeIo.Accessible)
            {
                snap.BcdUsb = activeIo.BcdUsb;
                snap.DeviceClass = activeIo.DeviceClass;
                snap.VendorId = activeIo.VendorId;
                snap.ProductId = activeIo.ProductId;
                snap.Speed = activeIo.Speed;
                snap.DeviceIsHub = activeIo.DeviceIsHub;
                snap.DeviceAddress = activeIo.DeviceAddress;
                snap.NumberOfOpenPipes = activeIo.NumberOfOpenPipes;
                snap.ConnectionStatus = activeIo.ConnectionStatus;
                snap.ConnectionStatusText = FormatConnectionStatus(activeIo.ConnectionStatus);
                snap.OperatingAtSuperSpeed = activeIo.OperatingAtSuperSpeed;
                snap.OperatingAtSuperSpeedPlus = activeIo.OperatingAtSuperSpeedPlus;
                snap.SuperSpeedCapable = activeIo.SuperSpeedCapable;
            }

            // 2. Walk CfgMgr32 device tree under the hub that owns the active lane.
            var diskDevInsts = new List<uint>();
            if (activeHub != null && activeHub.DevInst != 0)
            {
                string activePciPath = useCompanion
                    ? (string.IsNullOrWhiteSpace(activeHub.LocationPathPci)
                        ? string.Empty
                        : activeHub.LocationPathPci + "#USB(" + activePort + ")")
                    : target.PortLocationPathPci;
                uint matchedChild = FindDirectChildForPort(
                    activeHub.DevInst,
                    activePort,
                    activePciPath,
                    useCompanion ? string.Empty : target.PortLocationPathAcpi);
                if (matchedChild != 0)
                {
                    PopulateFromDevNode(matchedChild, snap, diskDevInsts);
                }
            }

            // 3. Finalize role & disk mapping
            if (snap.IsConnected)
            {
                if (string.IsNullOrWhiteSpace(snap.DeviceName))
                    snap.DeviceName = "USB 设备 (" + snap.VidPid + ")";

                if (queryDiskMap && (snap.IsStorage || diskDevInsts.Count > 0))
                {
                    MapDiskDevInstsToNumbersAndDrives(diskDevInsts, snap.DiskNumbers, snap.DriveLetters);
                }
            }
            else if (snap.IsTransient)
            {
                snap.RoleTag = "设备枚举中";
                if (string.IsNullOrWhiteSpace(snap.DeviceName))
                    snap.DeviceName = "正在枚举新设备...";
            }
            else if (snap.IsResetting)
            {
                snap.RoleTag = "端口复位中";
                if (string.IsNullOrWhiteSpace(snap.DeviceName))
                    snap.DeviceName = "端口总线复位中";
            }
            else if (snap.IsConnectionError)
            {
                snap.RoleTag = "端口硬件异常";
                if (string.IsNullOrWhiteSpace(snap.DeviceName))
                    snap.DeviceName = "枚举异常设备";
            }
            else
            {
                snap.RoleTag = "空闲待机中";
                snap.DeviceName = "未接入设备";
            }

            return snap;
        }

        public static HashSet<int> GetInternalDiskIndices()
        {
            var internalDisks = new HashSet<int>();

            // Fast Win32 path via GUID_DEVINTERFACE_DISK + IOCTL_STORAGE_GET_DEVICE_NUMBER (zero WMI!)
            try
            {
                Guid diskGuid = GUID_DEVINTERFACE_DISK;
                IntPtr hInfo = SetupDiGetClassDevs(ref diskGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (hInfo != IntPtr.Zero && hInfo != new IntPtr(-1))
                {
                    try
                    {
                        uint idx = 0;
                        while (true)
                        {
                            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                            if (!SetupDiEnumDeviceInterfaces(hInfo, IntPtr.Zero, ref diskGuid, idx++, ref ifData))
                                break;

                            uint reqSize = 0;
                            var devData = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                            SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, IntPtr.Zero, 0, out reqSize, ref devData);
                            if (reqSize <= 4) continue;

                            IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                            try
                            {
                                Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                                if (SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, detailBuf, reqSize, out reqSize, ref devData))
                                {
                                    string symLink = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                                    if (!IsDevInstUnderUsb(devData.DevInst))
                                    {
                                        int diskNum;
                                        if (TryQueryStorageDeviceNumber(symLink, out diskNum))
                                            internalDisks.Add(diskNum);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(detailBuf);
                            }
                        }
                    }
                    finally
                    {
                        SetupDiDestroyDeviceInfoList(hInfo);
                    }
                }
            }
            catch { }

            if (internalDisks.Count > 0) return internalDisks;

            // Properly-disposed WMI fallback if SetupDi returned nothing
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Index, InterfaceType FROM Win32_DiskDrive"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            int idx = Convert.ToInt32(obj["Index"]);
                            string iface = Convert.ToString(obj["InterfaceType"]);
                            if (!string.Equals(iface, "USB", StringComparison.OrdinalIgnoreCase))
                                internalDisks.Add(idx);
                        }
                    }
                }
            }
            catch { }

            return internalDisks;
        }

        private static void MapDiskDevInstsToNumbersAndDrives(List<uint> diskDevInsts, List<int> diskNumbers, List<string> driveLetters)
        {
            if (diskDevInsts.Count == 0) return;

            var targetInsts = new HashSet<uint>(diskDevInsts);
            var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (uint inst in diskDevInsts)
            {
                string id = GetDeviceId(inst);
                if (!string.IsNullOrEmpty(id)) targetIds.Add(id);
            }

            // 1. Fast SetupDi + IOCTL_STORAGE_GET_DEVICE_NUMBER path (no WMI overhead, works without Admin)
            try
            {
                Guid diskGuid = GUID_DEVINTERFACE_DISK;
                IntPtr hInfo = SetupDiGetClassDevs(ref diskGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (hInfo != IntPtr.Zero && hInfo != new IntPtr(-1))
                {
                    try
                    {
                        uint idx = 0;
                        while (true)
                        {
                            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                            if (!SetupDiEnumDeviceInterfaces(hInfo, IntPtr.Zero, ref diskGuid, idx++, ref ifData))
                                break;

                            uint reqSize = 0;
                            var devData = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                            SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, IntPtr.Zero, 0, out reqSize, ref devData);
                            if (reqSize <= 4) continue;

                            IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                            try
                            {
                                Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                                if (SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, detailBuf, reqSize, out reqSize, ref devData))
                                {
                                    bool matched = targetInsts.Contains(devData.DevInst);
                                    if (!matched)
                                    {
                                        string devId = GetDeviceId(devData.DevInst);
                                        matched = !string.IsNullOrEmpty(devId) && targetIds.Contains(devId);
                                    }

                                    if (matched)
                                    {
                                        string symLink = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                                        int diskNum;
                                        if (TryQueryStorageDeviceNumber(symLink, out diskNum))
                                        {
                                            if (!diskNumbers.Contains(diskNum))
                                                diskNumbers.Add(diskNum);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(detailBuf);
                            }
                        }
                    }
                    finally
                    {
                        SetupDiDestroyDeviceInfoList(hInfo);
                    }
                }
            }
            catch { }

            // 2. Map disk numbers to mounted logical drive letters (fast zero-access CreateFile on \\.\X:)
            if (diskNumbers.Count > 0)
            {
                diskNumbers.Sort();
                var diskSet = new HashSet<int>(diskNumbers);
                try
                {
                    string[] drives = Environment.GetLogicalDrives();
                    foreach (string root in drives)
                    {
                        if (string.IsNullOrEmpty(root) || root.Length < 2) continue;
                        string letter = root.Substring(0, 2); // "E:"
                        int diskNum;
                        if (TryQueryStorageDeviceNumber(@"\\.\" + letter, out diskNum) && diskSet.Contains(diskNum))
                        {
                            if (!driveLetters.Contains(letter))
                                driveLetters.Add(letter);
                        }
                    }
                }
                catch { }
                driveLetters.Sort(StringComparer.OrdinalIgnoreCase);
                return;
            }

            // 3. Fallback to properly-disposed WMI if direct IOCTL didn't return disk numbers
            if (targetIds.Count == 0) return;
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Index, PNPDeviceID, DeviceID FROM Win32_DiskDrive WHERE InterfaceType='USB'"))
                using (ManagementObjectCollection disks = searcher.Get())
                {
                    foreach (ManagementObject disk in disks)
                    {
                        using (disk)
                        {
                            string pnpId = Convert.ToString(disk["PNPDeviceID"]);
                            if (string.IsNullOrEmpty(pnpId) || !targetIds.Contains(pnpId)) continue;

                            int diskIdx = Convert.ToInt32(disk["Index"]);
                            if (!diskNumbers.Contains(diskIdx)) diskNumbers.Add(diskIdx);

                            try
                            {
                                using (ManagementObjectCollection parts = disk.GetRelated("Win32_DiskPartition"))
                                {
                                    foreach (ManagementObject part in parts)
                                    {
                                        using (part)
                                        using (ManagementObjectCollection logicals = part.GetRelated("Win32_LogicalDisk"))
                                        {
                                            foreach (ManagementObject logical in logicals)
                                            {
                                                using (logical)
                                                {
                                                    string letter = Convert.ToString(logical["DeviceID"]);
                                                    if (!string.IsNullOrEmpty(letter) && !driveLetters.Contains(letter))
                                                        driveLetters.Add(letter);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                diskNumbers.Sort();
                driveLetters.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
        }

        private static bool TryQueryStorageDeviceNumber(string devicePath, out int diskNumber)
        {
            diskNumber = -1;
            if (string.IsNullOrWhiteSpace(devicePath)) return false;
            try
            {
                using (var h = CreateFile(devicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    int size = Marshal.SizeOf(typeof(STORAGE_DEVICE_NUMBER));
                    IntPtr buf = Marshal.AllocHGlobal(size);
                    try
                    {
                        int returned;
                        if (DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0, buf, size, out returned, IntPtr.Zero))
                        {
                            var sdn = (STORAGE_DEVICE_NUMBER)Marshal.PtrToStructure(buf, typeof(STORAGE_DEVICE_NUMBER));
                            if (sdn.DeviceType == FILE_DEVICE_DISK)
                            {
                                diskNumber = (int)sdn.DeviceNumber;
                                return true;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsDevInstUnderUsb(uint devInst)
        {
            uint curr = devInst;
            for (int depth = 0; depth < 8 && curr != 0; depth++)
            {
                string id = GetDeviceId(curr);
                if (id.StartsWith("USBSTOR\\", StringComparison.OrdinalIgnoreCase) ||
                    id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                uint parent;
                if (CM_Get_Parent(out parent, curr, 0) != 0) break;
                curr = parent;
            }
            return false;
        }

        private static List<HubEntry> EnumerateHubEntries()
        {
            var hubs = new List<HubEntry>();
            Guid hubGuid = GUID_DEVINTERFACE_USB_HUB;
            IntPtr hInfo = SetupDiGetClassDevs(ref hubGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hInfo == IntPtr.Zero || hInfo == new IntPtr(-1))
                return hubs;

            try
            {
                uint idx = 0;
                while (true)
                {
                    var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                    if (!SetupDiEnumDeviceInterfaces(hInfo, IntPtr.Zero, ref hubGuid, idx++, ref ifData))
                        break;

                    uint reqSize = 0;
                    var devData = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                    SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, IntPtr.Zero, 0, out reqSize, ref devData);
                    if (reqSize <= 4) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(hInfo, ref ifData, detailBuf, reqSize, out reqSize, ref devData))
                        {
                            string symLink = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            string instId = GetDeviceId(devData.DevInst);
                            string[] locs = GetStringListProperty(devData.DevInst, DEVPKEY_Device_LocationPaths);

                            string pciLoc = string.Empty;
                            string acpiLoc = string.Empty;
                            foreach (string loc in locs)
                            {
                                if (string.IsNullOrEmpty(pciLoc) && loc.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase))
                                    pciLoc = loc;
                                else if (string.IsNullOrEmpty(acpiLoc) && loc.StartsWith("ACPI", StringComparison.OrdinalIgnoreCase))
                                    acpiLoc = loc;
                            }

                            bool isRoot = instId.IndexOf("ROOT_HUB", StringComparison.OrdinalIgnoreCase) >= 0;
                            string controllerName = string.Empty;
                            uint parentInst;
                            if (CM_Get_Parent(out parentInst, devData.DevInst, 0) == 0)
                                controllerName = GetBestDeviceName(parentInst);

                            string hubName = GetBestDeviceName(devData.DevInst);
                            if (string.IsNullOrWhiteSpace(hubName))
                                hubName = isRoot ? "USB Root Hub" : "USB External Hub";

                            hubs.Add(new HubEntry
                            {
                                SymLink = symLink,
                                DevInst = devData.DevInst,
                                InstanceId = instId,
                                LocationPaths = locs,
                                LocationPathPci = pciLoc,
                                LocationPathAcpi = acpiLoc,
                                DisplayName = hubName,
                                ControllerName = controllerName,
                                IsRootHub = isRoot
                            });
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detailBuf);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hInfo);
            }

            return hubs;
        }

        private static HubEntry ResolveTargetHub(TargetPortConfig target, List<HubEntry> hubs)
        {
            // 1. Exact PCI LocationPath match (most hardware-stable across Windows updates)
            if (!string.IsNullOrWhiteSpace(target.HubLocationPath))
            {
                foreach (HubEntry h in hubs)
                {
                    if (string.Equals(h.LocationPathPci, target.HubLocationPath, StringComparison.OrdinalIgnoreCase))
                        return h;
                    if (h.LocationPaths != null)
                    {
                        foreach (string loc in h.LocationPaths)
                        {
                            if (string.Equals(loc, target.HubLocationPath, StringComparison.OrdinalIgnoreCase))
                                return h;
                        }
                    }
                }
            }

            // 2. InstanceId match fallback
            if (!string.IsNullOrWhiteSpace(target.HubInstanceId))
            {
                foreach (HubEntry h in hubs)
                {
                    if (string.Equals(h.InstanceId, target.HubInstanceId, StringComparison.OrdinalIgnoreCase))
                        return h;
                }
            }

            return null;
        }

        private static bool QueryHubPortCount(SafeFileHandle hHub, out int numberOfPorts, out string error)
        {
            numberOfPorts = 0;
            error = string.Empty;
            int bufSize = 128;
            IntPtr buf = Marshal.AllocHGlobal(bufSize);
            try
            {
                for (int i = 0; i < bufSize; i++) Marshal.WriteByte(buf, i, 0);
                int returned;
                if (DeviceIoControl(hHub, IOCTL_USB_GET_NODE_INFORMATION, buf, bufSize, buf, bufSize, out returned, IntPtr.Zero))
                {
                    // USB_NODE_INFORMATION (pack=1):
                    // offset 0..3: NodeType (0 = UsbHub)
                    // offset 4: bDescriptorLength, offset 5: bDescriptorType, offset 6: bNumberOfPorts
                    numberOfPorts = Marshal.ReadByte(buf, 6);
                    if (numberOfPorts > 0 && numberOfPorts <= 64) return true;
                    error = "异常端口数: " + numberOfPorts;
                    return false;
                }
                error = "IOCTL_USB_GET_NODE_INFORMATION 失败 (错误码 " + Marshal.GetLastWin32Error() + ")";
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static ConnectionIoctlData QueryPortConnectionIoctl(SafeFileHandle hHub, int portNumber)
        {
            var data = new ConnectionIoctlData { PortSupportsUsb2 = true };

            // 1. IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX (4096-byte buffer supports hubs/composite devices with many pipes)
            int bufSize = 4096;
            IntPtr buf = Marshal.AllocHGlobal(bufSize);
            try
            {
                for (int i = 0; i < bufSize; i++) Marshal.WriteByte(buf, i, 0);
                Marshal.WriteInt32(buf, 0, portNumber);
                int returned;
                if (DeviceIoControl(hHub, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, buf, bufSize, buf, bufSize, out returned, IntPtr.Zero))
                {
                    data.Accessible = true;
                    // USB_NODE_CONNECTION_INFORMATION_EX (pack=1)
                    data.BcdUsb = (ushort)Marshal.ReadInt16(buf, 4 + 2);
                    data.DeviceClass = Marshal.ReadByte(buf, 4 + 4);
                    data.VendorId = (ushort)Marshal.ReadInt16(buf, 4 + 8);
                    data.ProductId = (ushort)Marshal.ReadInt16(buf, 4 + 10);
                    data.Speed = Marshal.ReadByte(buf, 23);
                    data.DeviceIsHub = Marshal.ReadByte(buf, 24) != 0;
                    data.DeviceAddress = (ushort)Marshal.ReadInt16(buf, 25);
                    data.NumberOfOpenPipes = Marshal.ReadInt32(buf, 27);
                    data.ConnectionStatus = Marshal.ReadInt32(buf, 31);
                }
                else
                {
                    data.Accessible = false;
                    data.Error = "IOCTL 错误码 " + Marshal.GetLastWin32Error();
                    return data;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            // 2. Optional IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2 for USB 3.x / SuperSpeed+ capability
            IntPtr v2Buf = Marshal.AllocHGlobal(16);
            try
            {
                Marshal.WriteInt32(v2Buf, 0, portNumber); // ConnectionIndex
                Marshal.WriteInt32(v2Buf, 4, 16);         // Length
                Marshal.WriteInt32(v2Buf, 8, 0x07);       // SupportedUsbProtocols = Usb110|Usb200|Usb300
                Marshal.WriteInt32(v2Buf, 12, 0);         // Flags
                int returned;
                if (DeviceIoControl(hHub, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2, v2Buf, 16, v2Buf, 16, out returned, IntPtr.Zero))
                {
                    int protocols = Marshal.ReadInt32(v2Buf, 8);
                    int flags = Marshal.ReadInt32(v2Buf, 12);
                    data.PortSupportsUsb2 = (protocols & 0x02) != 0;
                    data.PortSupportsUsb3 = (protocols & 0x04) != 0;
                    data.OperatingAtSuperSpeed = (flags & 0x01) != 0 || (flags & 0x04) != 0 || data.Speed == 3;
                    data.SuperSpeedCapable = (flags & 0x02) != 0 || (flags & 0x08) != 0;
                    data.OperatingAtSuperSpeedPlus = (flags & 0x04) != 0;
                    if (data.OperatingAtSuperSpeed && data.Speed < 3)
                        data.Speed = 3;
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(v2Buf);
            }

            return data;
        }

        private static PortConnectorInfo QueryPortConnectorProperties(SafeFileHandle hHub, int portNumber)
        {
            var info = new PortConnectorInfo();
            int bufferSize = 1024;

            // The first call may report ERROR_INSUFFICIENT_BUFFER together with ActualLength.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(bufferSize);
                try
                {
                    for (int i = 0; i < bufferSize; i++) Marshal.WriteByte(buf, i, 0);
                    Marshal.WriteInt32(buf, 0, portNumber); // ConnectionIndex
                    // ActualLength and UsbPortProperties are output-only; CompanionIndex is zero-based.

                    int returned;
                    if (DeviceIoControl(hHub, IOCTL_USB_GET_PORT_CONNECTOR_PROPERTIES,
                        buf, bufferSize, buf, bufferSize, out returned, IntPtr.Zero))
                    {
                        int actualLength = Marshal.ReadInt32(buf, 4);
                        int properties = Marshal.ReadInt32(buf, 8);
                        info.Accessible = true;
                        info.IsUserConnectable = (properties & 0x01) != 0;
                        info.HasMultipleCompanions = (properties & 0x04) != 0;
                        info.IsTypeC = (properties & 0x08) != 0;
                        info.CompanionPortNumber = (ushort)Marshal.ReadInt16(buf, 14);

                        if (actualLength > 16)
                        {
                            int stringBytes = Math.Min(actualLength, bufferSize) - 16;
                            int chars = stringBytes / 2;
                            if (chars > 0)
                            {
                                string name = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 16), chars);
                                info.CompanionHubSymLink = (name ?? string.Empty).TrimEnd('\0');
                            }
                        }
                        return info;
                    }

                    int error = Marshal.GetLastWin32Error();
                    if (error == 122 && attempt == 0)
                    {
                        int needed = Marshal.ReadInt32(buf, 4);
                        if (needed > bufferSize && needed <= 65536)
                        {
                            bufferSize = needed;
                            continue;
                        }
                    }
                    info.Accessible = false;
                    return info;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return info;
        }

        internal static string NormalizeSymLink(string symLink)
        {
            if (string.IsNullOrWhiteSpace(symLink)) return string.Empty;
            string s = symLink.Trim();
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
                s = s.Substring(4);
            // Device interface paths use '#' separators while SetupDi detail strings use '\\'.
            s = s.Replace('\\', '#');
            return s.ToLowerInvariant();
        }

        private static Dictionary<int, uint> MapDirectChildrenByPort(uint hubDevInst, string hubPciLoc)
        {
            var map = new Dictionary<int, uint>();
            if (hubDevInst == 0) return map;

            uint child;
            if (CM_Get_Child(out child, hubDevInst, 0) != 0) return map;

            while (child != 0)
            {
                int portNum = TryGetPortNumberOfChild(child, hubPciLoc);
                if (portNum > 0 && !map.ContainsKey(portNum))
                    map[portNum] = child;

                uint next;
                if (CM_Get_Sibling(out next, child, 0) != 0) break;
                child = next;
            }

            return map;
        }

        private static uint FindDirectChildForPort(uint hubDevInst, int portNumber, string portLocationPathPci, string portLocationPathAcpi)
        {
            uint child;
            if (CM_Get_Child(out child, hubDevInst, 0) != 0) return 0;

            uint addressFallback = 0;
            while (child != 0)
            {
                string[] locs = GetStringListProperty(child, DEVPKEY_Device_LocationPaths);
                foreach (string loc in locs)
                {
                    if (!string.IsNullOrWhiteSpace(portLocationPathPci) &&
                        string.Equals(loc, portLocationPathPci, StringComparison.OrdinalIgnoreCase))
                        return child;
                    if (!string.IsNullOrWhiteSpace(portLocationPathAcpi) &&
                        string.Equals(loc, portLocationPathAcpi, StringComparison.OrdinalIgnoreCase))
                        return child;
                }

                // Fallback: DEVPKEY_Device_Address on a USB hub child equals its 1-based port number!
                if (addressFallback == 0)
                {
                    uint portAddr;
                    if (TryGetUInt32Property(child, DEVPKEY_Device_Address, out portAddr) && portAddr == (uint)portNumber)
                        addressFallback = child;
                }

                uint next;
                if (CM_Get_Sibling(out next, child, 0) != 0) break;
                child = next;
            }

            return addressFallback;
        }

        private static int TryGetPortNumberOfChild(uint childDevInst, string hubPciLoc)
        {
            uint addr;
            if (TryGetUInt32Property(childDevInst, DEVPKEY_Device_Address, out addr) && addr > 0 && addr <= 64)
                return (int)addr;

            string[] locs = GetStringListProperty(childDevInst, DEVPKEY_Device_LocationPaths);
            string prefix = string.IsNullOrWhiteSpace(hubPciLoc) ? "#USB(" : (hubPciLoc + "#USB(");
            foreach (string loc in locs)
            {
                int idx = loc.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    int start = idx + prefix.Length;
                    int end = loc.IndexOf(')', start);
                    if (end > start)
                    {
                        int p;
                        if (int.TryParse(loc.Substring(start, end - start), out p) && p > 0)
                            return p;
                    }
                }
            }
            return 0;
        }

        private static void PopulateFromDevNode(uint rootChild, PortSnapshot snap, List<uint> diskDevInsts)
        {
            snap.InstanceId = GetDeviceId(rootChild);
            snap.DeviceName = GetBestDeviceName(rootChild);

            // Parse VID:PID from InstanceId as fallback when IOCTL descriptor is transiently zeroed
            if (snap.VendorId == 0 && snap.ProductId == 0 && !string.IsNullOrEmpty(snap.InstanceId))
            {
                Match m = VidPidRegex.Match(snap.InstanceId);
                if (m.Success)
                {
                    ushort vid, pid;
                    if (ushort.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vid))
                        snap.VendorId = vid;
                    if (ushort.TryParse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid))
                        snap.ProductId = pid;
                }
            }

            uint st, prob;
            if (CM_Get_DevNode_Status(out st, out prob, rootChild, 0) == 0 && prob != 0 && !IsBenignProblemCode(prob))
            {
                snap.ProblemCode = prob;
                snap.ProblemDescription = FormatProblemCode(prob);
            }

            // Classify by USB DeviceClass first
            if (snap.DeviceClass == 0x03) snap.IsHidOrMouse = true;
            else if (snap.DeviceClass == 0x08) snap.IsStorage = true;
            else if (snap.DeviceClass == 0x09) snap.DeviceIsHub = true;

            string betterDiskName = string.Empty;
            string betterHidName = string.Empty;
            bool isAudio = (snap.DeviceClass == 0x01);
            bool isCamera = (snap.DeviceClass == 0x0E);
            bool isNetOrBt = (snap.DeviceClass == 0x02 || snap.DeviceClass == 0xE0);

            // Do not walk downstream plugged devices of a USB Hub when classifying the Hub itself
            if (!snap.DeviceIsHub)
            {
                InspectSubtree(rootChild, true, snap, diskDevInsts, ref betterDiskName, ref betterHidName, ref isAudio, ref isCamera, ref isNetOrBt);
            }

            // Replace overly generic parent names ("USB Storage", "USB Composite Device", "USB 大容量存储设备")
            if (IsGenericDeviceName(snap.DeviceName))
            {
                if (!string.IsNullOrWhiteSpace(betterDiskName))
                    snap.DeviceName = betterDiskName;
                else if (!string.IsNullOrWhiteSpace(betterHidName))
                    snap.DeviceName = betterHidName;
            }

            if (snap.DeviceIsHub)
                snap.RoleTag = "USB 集线器";
            else if (snap.IsStorage)
                snap.RoleTag = "存储设备 / 读卡器";
            else if (isCamera)
                snap.RoleTag = "USB 摄像头 / 采集卡";
            else if (isNetOrBt)
                snap.RoleTag = "网卡 / 蓝牙适配器";
            else if (isAudio && !snap.IsHidOrMouse)
                snap.RoleTag = "USB 音频设备";
            else if (snap.IsHidOrMouse)
                snap.RoleTag = "电竞鼠标 / HID 外设";
            else
                snap.RoleTag = "通用 USB 设备";
        }

        private static void InspectSubtree(
            uint devInst,
            bool isRoot,
            PortSnapshot snap,
            List<uint> diskDevInsts,
            ref string betterDiskName,
            ref string betterHidName,
            ref bool isAudio,
            ref bool isCamera,
            ref bool isNetOrBt)
        {
            string devId = GetDeviceId(devInst);
            string cls = GetStringProperty(devInst, DEVPKEY_Device_Class);
            string[] compatIds = GetStringListProperty(devInst, DEVPKEY_Device_CompatibleIds);

            if (!isRoot)
            {
                uint st, prob;
                if (CM_Get_DevNode_Status(out st, out prob, devInst, 0) == 0 && prob != 0 && !IsBenignProblemCode(prob))
                {
                    string name = GetBestDeviceName(devInst);
                    string entry = string.Format("{0} (Code {1}: {2})",
                        string.IsNullOrEmpty(name) ? devId : name, prob, FormatProblemCode(prob));
                    if (!snap.ChildProblems.Contains(entry))
                        snap.ChildProblems.Add(entry);
                }
            }

            // Inspect CompatibleIds (works immediately on arrival even before child drivers finish loading!)
            foreach (string cid in compatIds)
            {
                if (cid.IndexOf("Class_08", StringComparison.OrdinalIgnoreCase) >= 0)
                    snap.IsStorage = true;
                else if (cid.IndexOf("Class_03", StringComparison.OrdinalIgnoreCase) >= 0)
                    snap.IsHidOrMouse = true;
                else if (cid.IndexOf("Class_09", StringComparison.OrdinalIgnoreCase) >= 0)
                    snap.DeviceIsHub = true;
                else if (cid.IndexOf("Class_01", StringComparison.OrdinalIgnoreCase) >= 0)
                    isAudio = true;
                else if (cid.IndexOf("Class_0E", StringComparison.OrdinalIgnoreCase) >= 0)
                    isCamera = true;
                else if (cid.IndexOf("Class_02", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         cid.IndexOf("Class_E0", StringComparison.OrdinalIgnoreCase) >= 0)
                    isNetOrBt = true;
            }

            if (string.Equals(cls, "Mouse", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "HIDClass", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "Keyboard", StringComparison.OrdinalIgnoreCase))
            {
                snap.IsHidOrMouse = true;
                if (string.IsNullOrEmpty(betterHidName))
                {
                    string n = GetBestDeviceName(devInst);
                    if (!IsGenericDeviceName(n)) betterHidName = n;
                }
            }

            if (devId.StartsWith("USBSTOR\\DISK", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "DiskDrive", StringComparison.OrdinalIgnoreCase))
            {
                snap.IsStorage = true;
                if (!diskDevInsts.Contains(devInst)) diskDevInsts.Add(devInst);
                if (string.IsNullOrEmpty(betterDiskName))
                {
                    string friendly = GetStringProperty(devInst, DEVPKEY_Device_FriendlyName);
                    if (!string.IsNullOrWhiteSpace(friendly) && !IsGenericDeviceName(friendly))
                        betterDiskName = friendly.Trim();
                }
            }
            else if (string.Equals(cls, "WPD", StringComparison.OrdinalIgnoreCase) ||
                     devId.IndexOf("USBSTOR", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                snap.IsStorage = true;
            }
            else if (string.Equals(cls, "MEDIA", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cls, "AudioEndpoint", StringComparison.OrdinalIgnoreCase))
            {
                isAudio = true;
            }
            else if (string.Equals(cls, "Camera", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cls, "Image", StringComparison.OrdinalIgnoreCase))
            {
                isCamera = true;
            }
            else if (string.Equals(cls, "Net", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(cls, "Bluetooth", StringComparison.OrdinalIgnoreCase))
            {
                isNetOrBt = true;
            }

            // Also check device name hints for mouse / dongle / keyboard when class hasn't finished binding yet
            if (!snap.IsHidOrMouse && isRoot && !string.IsNullOrEmpty(snap.DeviceName))
            {
                string lower = snap.DeviceName.ToLowerInvariant();
                if (lower.Contains("mouse") || lower.Contains("dongle") || lower.Contains("receiver") ||
                    lower.Contains("keyboard") || lower.Contains("gamepad") || lower.Contains("鼠标"))
                {
                    snap.IsHidOrMouse = true;
                }
            }

            uint child;
            if (CM_Get_Child(out child, devInst, 0) == 0)
            {
                while (child != 0)
                {
                    InspectSubtree(child, false, snap, diskDevInsts, ref betterDiskName, ref betterHidName, ref isAudio, ref isCamera, ref isNetOrBt);
                    uint next;
                    if (CM_Get_Sibling(out next, child, 0) != 0) break;
                    child = next;
                }
            }
        }

        private static bool IsGenericDeviceName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string n = name.Trim();
            return n.Equals("USB Composite Device", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB Mass Storage Device", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB Storage", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB Input Device", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("HID-compliant mouse", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("HID-compliant vendor-defined device", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB 输入设备", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB 大容量存储设备", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("USB 复合设备", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsBenignProblemCode(uint problemCode)
        {
            // 21 = CM_PROB_WILL_BE_REMOVED (uninstalling / hot-unplugging)
            // 22 = CM_PROB_DISABLED (intentionally disabled by user)
            // 47 = CM_PROB_HELD_FOR_EJECT (user clicked Safely Remove Hardware!)
            return problemCode == 21 || problemCode == 22 || problemCode == 47;
        }

        public static string FormatProblemCode(uint problemCode)
        {
            switch (problemCode)
            {
                case 0: return "正常";
                case 10: return "设备无法启动";
                case 12: return "系统资源不足";
                case 14: return "需要重启生效";
                case 21: return "设备正在移除";
                case 22: return "设备已手动禁用";
                case 28: return "未安装驱动程序";
                case 31: return "驱动程序加载失败";
                case 38: return "上次驱动实例未释放";
                case 43: return "设备报告问题已停止 (常见握手/硬件异常)";
                case 45: return "设备当前未连接";
                case 47: return "已准备安全弹出";
                case 52: return "驱动数字签名无效";
                default: return "Windows 设备异常";
            }
        }

        private static string GetDeviceId(uint devInst)
        {
            var sb = new StringBuilder(512);
            if (CM_Get_Device_IDW(devInst, sb, sb.Capacity, 0) == 0)
                return sb.ToString();
            return string.Empty;
        }

        private static string GetBestDeviceName(uint devInst)
        {
            string busDesc = GetStringProperty(devInst, DEVPKEY_Device_BusReportedDeviceDesc);
            if (!string.IsNullOrWhiteSpace(busDesc) && !IsGenericDeviceName(busDesc))
                return busDesc.Trim();

            string friendly = GetStringProperty(devInst, DEVPKEY_Device_FriendlyName);
            if (!string.IsNullOrWhiteSpace(friendly))
                return friendly.Trim();

            if (!string.IsNullOrWhiteSpace(busDesc))
                return busDesc.Trim();

            string desc = GetStringProperty(devInst, DEVPKEY_Device_DeviceDesc);
            if (!string.IsNullOrWhiteSpace(desc))
                return desc.Trim();

            return string.Empty;
        }

        private static bool TryGetUInt32Property(uint devInst, DEVPROPKEY key, out uint value)
        {
            value = 0;
            uint ptype;
            uint size = 4;
            byte[] buf = new byte[4];
            if (CM_Get_DevNode_PropertyW(devInst, ref key, out ptype, buf, ref size, 0) == 0 && size == 4)
            {
                value = BitConverter.ToUInt32(buf, 0);
                return true;
            }
            return false;
        }

        private static string GetStringProperty(uint devInst, DEVPROPKEY key)
        {
            uint ptype;
            uint size = 1024;
            byte[] buf = new byte[size];
            if (CM_Get_DevNode_PropertyW(devInst, ref key, out ptype, buf, ref size, 0) == 0 && size >= 2)
                return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
            return string.Empty;
        }

        private static string[] GetStringListProperty(uint devInst, DEVPROPKEY key)
        {
            uint ptype;
            uint size = 2048;
            byte[] buf = new byte[size];
            if (CM_Get_DevNode_PropertyW(devInst, ref key, out ptype, buf, ref size, 0) == 0 && size >= 2)
            {
                string raw = Encoding.Unicode.GetString(buf, 0, (int)size);
                return raw.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
            }
            return new string[0];
        }

        public static string FormatConnectionStatus(int status)
        {
            switch (status)
            {
                case 0: return "未连接";
                case 1: return "已连接 (正常)";
                case 2: return "枚举失败 (DeviceFailedEnumeration)";
                case 3: return "通用硬件故障 (DeviceGeneralFailure)";
                case 4: return "触发过流保护 (Overcurrent)";
                case 5: return "供电不足 (NotEnoughPower)";
                case 6: return "带宽不足 (NotEnoughBandwidth)";
                case 7: return "Hub 级联过深";
                case 8: return "旧版 Hub 不兼容";
                case 9: return "正在枚举中 (DeviceEnumerating)";
                case 10: return "端口正在复位 (DeviceReset)";
                default: return "异常状态 (" + status + ")";
            }
        }
    }
}
