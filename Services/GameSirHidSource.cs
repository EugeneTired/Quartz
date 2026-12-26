using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Quartz.Models;

namespace Quartz.Services;

/// <summary>
/// Источник №3: прямой опрос vendor HID-канала контроллеров GameSir (VID 0x3537, UsagePage 0xFFF0 / Usage 0x0040),
/// включая GameSir G7 Pro 8K PC по 2.4 ГГц донглу (PID 0x0928) и по USB (PID 0x0927).
/// </summary>
public sealed class GameSirHidSource
{
    public const ushort GameSirVendorId = 0x3537;
    private const ushort VendorUsagePage = 0xFFF0;
    private const ushort VendorUsage = 0x0040;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    private sealed record HidCandidate(
        string Path,
        ushort VendorId,
        ushort ProductId,
        ushort VersionNumber,
        string ProductName,
        ushort InputLength,
        ushort OutputLength);

    public async Task<IReadOnlyList<GameSirHidSnapshot>> PollAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var candidates = EnumerateVendorInterfaces();
        if (candidates.Count == 0)
        {
            return Array.Empty<GameSirHidSnapshot>();
        }

        var results = new List<GameSirHidSnapshot>(candidates.Count);
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = await QueryDeviceAsync(candidate, now, ct).ConfigureAwait(false);
            results.Add(snapshot);
        }

        return results;
    }

    private static List<HidCandidate> EnumerateVendorInterfaces()
    {
        var list = new List<HidCandidate>();
        HidD_GetHidGuid(out var hidGuid);

        var devInfoSet = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfoSet == IntPtr.Zero || devInfoSet == InvalidHandleValue)
        {
            return list;
        }

        try
        {
            var ifaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInterfaces(devInfoSet, IntPtr.Zero, ref hidGuid, index, ref ifaceData); index++)
            {
                var path = GetInterfacePath(devInfoSet, ref ifaceData);
                if (string.IsNullOrWhiteSpace(path)
                    || !path.Contains("vid_3537", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var handle = CreateFileW(
                    path,
                    0,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (handle.IsInvalid)
                {
                    continue;
                }

                var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                if (!HidD_GetAttributes(handle, ref attrs) || attrs.VendorID != GameSirVendorId)
                {
                    continue;
                }

                if (!HidD_GetPreparsedData(handle, out var preparsed))
                {
                    continue;
                }

                HIDP_CAPS caps;
                try
                {
                    if (HidP_GetCaps(preparsed, out caps) < 0)
                    {
                        continue;
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }

                if (caps.UsagePage != VendorUsagePage || caps.Usage != VendorUsage)
                {
                    continue;
                }

                if (caps.InputReportByteLength < 40 || caps.OutputReportByteLength < 3)
                {
                    continue;
                }

                var prodBuf = new StringBuilder(256);
                var prodName = HidD_GetProductString(handle, prodBuf, prodBuf.Capacity * 2)
                    ? prodBuf.ToString().Trim()
                    : string.Empty;

                list.Add(new HidCandidate(
                    Path: path,
                    VendorId: attrs.VendorID,
                    ProductId: attrs.ProductID,
                    VersionNumber: attrs.VersionNumber,
                    ProductName: prodName,
                    InputLength: caps.InputReportByteLength,
                    OutputLength: caps.OutputReportByteLength));
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }

        return list;
    }

    private static async Task<GameSirHidSnapshot> QueryDeviceAsync(
        HidCandidate device,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var (friendlyName, isWirelessDongle) = ResolveDeviceIdentity(device.ProductId, device.ProductName);

        using var handle = CreateFileW(
            device.Path,
            GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            return new GameSirHidSnapshot(
                DeviceName: friendlyName,
                DevicePath: device.Path,
                VendorId: device.VendorId,
                ProductId: device.ProductId,
                VersionNumber: device.VersionNumber,
                IsWirelessDongle: isWirelessDongle,
                HasTelemetry: false,
                ReportId: null,
                ChargeStateRaw: null,
                BatteryPercent: null,
                ProfileIndex: null,
                RawHeaderHex: string.Empty,
                Error: $"Не удалось открыть HID (Win32={err})",
                CapturedAt: now);
        }

        try
        {
            using var stream = new FileStream(handle, FileAccess.ReadWrite, device.InputLength, isAsync: true);

            // HeartBeat-команда GameSir Connect: [0x0F, 0xF2, 0x00, ...]
            var heartbeat = new byte[device.OutputLength];
            heartbeat[0] = 0x0F;
            heartbeat[1] = 0xF2;
            heartbeat[2] = 0x00;

            using (var writeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                writeCts.CancelAfter(300);
                await stream.WriteAsync(heartbeat, writeCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(writeCts.Token).ConfigureAwait(false);
            }

            var buffer = new byte[device.InputLength];
            string lastHex = string.Empty;

            // Читаем несколько входящих фреймов в поисках живого пакета телеметрии 0x12.
            for (var attempt = 0; attempt < 8; attempt++)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(260);

                int bytesRead;
                try
                {
                    bytesRead = await stream.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    break;
                }

                if (bytesRead < 38)
                {
                    continue;
                }

                lastHex = FormatShortHex(buffer, bytesRead);

                // Пакет телеметрии G7 Pro / G7ProCE: ReportId = 0x12, byte[35] = chargeState, byte[36] = batteryLevel, byte[37] = profile.
                if (buffer[0] == 0x12)
                {
                    var chargeRaw = buffer[35];
                    var battRaw = buffer[36];
                    var profile = buffer[37];

                    // Если донгл подключён, но геймпад спит и шлёт нулевой кадр — не считаем его активным.
                    var isEmptyIdleFrame = buffer[1] == 0 && buffer[2] == 0 && buffer[3] == 0 && buffer[4] == 0
                        && battRaw == 0 && chargeRaw == 0;
                    if (isEmptyIdleFrame)
                    {
                        continue;
                    }

                    byte? parsedPercent = battRaw <= 100
                        ? battRaw
                        : (battRaw == 0xFF ? (byte)100 : (byte)Math.Clamp(battRaw & 0x7F, 0, 100));

                    return new GameSirHidSnapshot(
                        DeviceName: friendlyName,
                        DevicePath: device.Path,
                        VendorId: device.VendorId,
                        ProductId: device.ProductId,
                        VersionNumber: device.VersionNumber,
                        IsWirelessDongle: isWirelessDongle,
                        HasTelemetry: true,
                        ReportId: buffer[0],
                        ChargeStateRaw: chargeRaw,
                        BatteryPercent: parsedPercent,
                        ProfileIndex: profile,
                        RawHeaderHex: lastHex,
                        Error: null,
                        CapturedAt: now);
                }
            }

            return new GameSirHidSnapshot(
                DeviceName: friendlyName,
                DevicePath: device.Path,
                VendorId: device.VendorId,
                ProductId: device.ProductId,
                VersionNumber: device.VersionNumber,
                IsWirelessDongle: isWirelessDongle,
                HasTelemetry: false,
                ReportId: null,
                ChargeStateRaw: null,
                BatteryPercent: null,
                ProfileIndex: null,
                RawHeaderHex: lastHex,
                Error: isWirelessDongle ? "Донгл в сети, геймпад спит или выключен" : "Нет пакета телеметрии 0x12",
                CapturedAt: now);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new GameSirHidSnapshot(
                DeviceName: friendlyName,
                DevicePath: device.Path,
                VendorId: device.VendorId,
                ProductId: device.ProductId,
                VersionNumber: device.VersionNumber,
                IsWirelessDongle: isWirelessDongle,
                HasTelemetry: false,
                ReportId: null,
                ChargeStateRaw: null,
                BatteryPercent: null,
                ProfileIndex: null,
                RawHeaderHex: string.Empty,
                Error: ex.Message,
                CapturedAt: now);
        }
    }

    private static (string Name, bool IsWirelessDongle) ResolveDeviceIdentity(ushort pid, string productString) =>
        pid switch
        {
            0x0928 => ("GameSir G7 Pro 8K PC", true),
            0x0927 => ("GameSir G7 Pro 8K PC", false),
            0x10FC => ("GameSir G7 Pro 8K PC", true),
            0x10FB => ("GameSir G7 Pro 8K PC", false),
            0x0922 => ("GameSir G7 Pro S", true),
            _ => (
                string.IsNullOrWhiteSpace(productString)
                || productString.Contains("Xbox 360", StringComparison.OrdinalIgnoreCase)
                    ? $"GameSir Controller (PID 0x{pid:X4})"
                    : productString,
                true)
        };

    private static string FormatShortHex(byte[] buffer, int length)
    {
        var sb = new StringBuilder();
        var head = Math.Min(6, length);
        for (var i = 0; i < head; i++)
        {
            if (i > 0) sb.Append('-');
            sb.Append(buffer[i].ToString("X2"));
        }

        if (length >= 38)
        {
            sb.Append($" .. [35]={buffer[35]:X2} [36]={buffer[36]:X2}({buffer[36]}) [37]={buffer[37]:X2}");
        }

        return sb.ToString();
    }

    private static string? GetInterfacePath(IntPtr devInfoSet, ref SP_DEVICE_INTERFACE_DATA ifaceData)
    {
        SetupDiGetDeviceInterfaceDetailW(devInfoSet, ref ifaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
        if (requiredSize == 0)
        {
            return null;
        }

        var detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            // Для x64 размер фиксированной части SP_DEVICE_INTERFACE_DETAIL_DATA_W = 8, для x86 = 6.
            Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetailW(devInfoSet, ref ifaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
            {
                return null;
            }

            return Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
        }
        finally
        {
            Marshal.FreeHGlobal(detailBuffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);
}
