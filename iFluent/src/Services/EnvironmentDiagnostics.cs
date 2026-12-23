using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace IphoneFluent.AppleProtocol;

public sealed record EnvironmentDependencyStatus(
    bool UsbmuxPortOpen,
    bool AppleServiceInstalled,
    bool AppleServiceRunning,
    bool VcRuntimeAvailable,
    bool HevcDecoderAvailable,
    bool H264DecoderAvailable,
    IReadOnlyList<IPAddress> ActiveWifiAddresses)
{
    public bool UsbReady => UsbmuxPortOpen || AppleServiceRunning;
}

public static partial class EnvironmentDiagnostics
{
    public const string UsbmuxHost = "127.0.0.1";
    public const int UsbmuxPort = 27015;

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStateRunning = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint hSCManager, string lpServiceName, uint dwDesiredAccess);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatus(nint hService, out ServiceStatus lpServiceStatus);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint hSCObject);

    public static async Task<EnvironmentDependencyStatus> ProbeAsync(
        Func<(bool Hevc, bool H264)>? mediaProbe = null,
        CancellationToken cancellationToken = default)
    {
        bool usbmuxOpen = await ProbeTcpPortAsync(IPAddress.Loopback, UsbmuxPort, TimeSpan.FromMilliseconds(250), cancellationToken);
        var (svcInstalled, svcRunning) = ProbeAppleMobileDeviceService();
        bool vcRuntime = ProbeVcRuntimeLoaded();
        var (hevc, h264) = mediaProbe is not null ? mediaProbe() : (false, false);
        var wifiIps = GetActiveWifiIpv4Addresses();
        return new EnvironmentDependencyStatus(
            UsbmuxPortOpen: usbmuxOpen,
            AppleServiceInstalled: svcInstalled,
            AppleServiceRunning: svcRunning,
            VcRuntimeAvailable: vcRuntime,
            HevcDecoderAvailable: hevc,
            H264DecoderAvailable: h264,
            ActiveWifiAddresses: wifiIps);
    }

    public static async Task<bool> ProbeTcpPortAsync(IPAddress address, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = new TcpClient(address.AddressFamily);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await client.ConnectAsync(address, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Installed, bool Running) ProbeAppleMobileDeviceService()
    {
        nint scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == nint.Zero)
        {
            return (false, false);
        }
        try
        {
            nint svc = OpenServiceW(scm, "Apple Mobile Device Service", ServiceQueryStatus);
            if (svc == nint.Zero)
            {
                return (false, false);
            }
            try
            {
                if (!QueryServiceStatus(svc, out ServiceStatus st))
                {
                    return (true, false);
                }
                return (true, st.dwCurrentState == ServiceStateRunning);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool ProbeVcRuntimeLoaded()
    {
        string appLocal = Path.Combine(AppContext.BaseDirectory, "vcruntime140.dll");
        if (File.Exists(appLocal))
        {
            return true;
        }
        if (NativeLibrary.TryLoad("vcruntime140.dll", out nint handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }
        return false;
    }

    public static IReadOnlyList<IPAddress> GetActiveWifiIpv4Addresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }
                string desc = nic.Description;
                if (desc.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }
                    byte[] bytes = addr.Address.GetAddressBytes();
                    if (IPAddress.IsLoopback(addr.Address) || (bytes[0] == 169 && bytes[1] == 254))
                    {
                        continue;
                    }
                    result.Add(addr.Address);
                }
            }
        }
        catch
        {
            // Adapter enumeration can throw transiently during interface churn.
        }
        return result;
    }
}
