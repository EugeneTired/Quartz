using System.Runtime.InteropServices;
using System.Text;
using Quartz.Models;

namespace Quartz.Services;

public sealed class BluetoothBatterySource
{
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const uint CR_SUCCESS = 0x00000000;
    private const uint DN_STARTED = 0x00000008;

    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    private static readonly string[] BluetoothEnumerators =
    [
        "BTHENUM",
        "BTHLE",
        "BTHLEDEVICE"
    ];

    // DEVPKEY_Bluetooth_Battery: {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, PID 2
    private static readonly DEVPROPKEY DevpkeyBluetoothBattery = new()
    {
        fmtid = new Guid(0x104EA319, 0x6EE2, 0x4701, 0xBD, 0x47, 0x8D, 0xDB, 0xF4, 0x25, 0xBB, 0xE5),
        pid = 2
    };

    // DEVPKEY_Device_FriendlyName: {A45C254E-DF1C-4EFD-8020-67D146A850E0}, PID 14
    private static readonly DEVPROPKEY DevpkeyFriendlyName = new()
    {
        fmtid = new Guid(0xA45C254E, 0xDF1C, 0x4EFD, 0x80, 0x20, 0x67, 0xD1, 0x46, 0xA8, 0x50, 0xE0),
        pid = 14
    };

    // DEVPKEY_Device_DeviceDesc: {A45C254E-DF1C-4EFD-8020-67D146A850E0}, PID 4
    private static readonly DEVPROPKEY DevpkeyDeviceDesc = new()
    {
        fmtid = new Guid(0xA45C254E, 0xDF1C, 0x4EFD, 0x80, 0x20, 0x67, 0xD1, 0x46, 0xA8, 0x50, 0xE0),
        pid = 4
    };

    // DEVPKEY_Device_IsPresent: {540B947E-8B40-45BC-A8A2-6A0B894CBDA2}, PID 5
    private static readonly DEVPROPKEY DevpkeyIsPresent = new()
    {
        fmtid = new Guid(0x540B947E, 0x8B40, 0x45BC, 0xA8, 0xA2, 0x6A, 0x0B, 0x89, 0x4C, 0xBD, 0xA2),
        pid = 5
    };

    // DEVPKEY_Aep_IsConnected: {83DA6326-97A6-4088-9453-A1923F573B29}, PID 15
    private static readonly DEVPROPKEY DevpkeyAepIsConnected = new()
    {
        fmtid = new Guid(0x83DA6326, 0x97A6, 0x4088, 0x94, 0x53, 0xA1, 0x92, 0x3F, 0x57, 0x3B, 0x29),
        pid = 15
    };

    // DEVPKEY_Device_ContainerId: {8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C}, PID 2
    private static readonly DEVPROPKEY DevpkeyContainerId = new()
    {
        fmtid = new Guid(0x8C7ED206, 0x3F8A, 0x4827, 0xB3, 0xAB, 0xAE, 0x9E, 0x1F, 0xAE, 0xFC, 0x6C),
        pid = 2
    };

    private sealed record RawPnpEntry(
        string DeviceName,
        string InstanceId,
        Guid? ContainerId,
        bool IsPresent,
        bool IsStarted,
        bool? IsAepConnected,
        byte? BatteryPercent,
        uint DevNodeStatus,
        uint ProblemCode);

    public IReadOnlyList<BluetoothBatterySnapshot> Poll(DateTimeOffset now)
    {
        var rawEntries = new List<RawPnpEntry>();

        foreach (var enumerator in BluetoothEnumerators)
        {
            EnumerateBluetoothDevices(enumerator, rawEntries);
        }

        // Собираем ContainerId всех узлов, явно относящихся к Xbox или GameSir контроллерам.
        var controllerContainers = new Dictionary<Guid, string>();
        foreach (var entry in rawEntries)
        {
            if (IsSupportedController(entry.DeviceName, entry.InstanceId) && entry.ContainerId is Guid cid && cid != Guid.Empty)
            {
                if (!controllerContainers.ContainsKey(cid) || HasFriendlyControllerKeyword(entry.DeviceName))
                {
                    controllerContainers[cid] = entry.DeviceName;
                }
            }
        }

        var results = new List<BluetoothBatterySnapshot>();
        var seenInstanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in rawEntries)
        {
            if (!seenInstanceIds.Add(entry.InstanceId))
            {
                continue;
            }

            var belongsToControllerContainer = entry.ContainerId is Guid cid && controllerContainers.ContainsKey(cid);
            var isController = IsSupportedController(entry.DeviceName, entry.InstanceId) || belongsToControllerContainer;

            if (!isController)
            {
                continue;
            }

            // Оставляем узлы, у которых есть батарейное свойство или явное имя контроллера (для диагностики).
            if (entry.BatteryPercent is null && !HasFriendlyControllerKeyword(entry.DeviceName))
            {
                continue;
            }

            var effectiveName = entry.DeviceName;
            if (!HasFriendlyControllerKeyword(effectiveName)
                && entry.ContainerId is Guid containerGuid
                && controllerContainers.TryGetValue(containerGuid, out var containerName))
            {
                effectiveName = $"{containerName} ({entry.DeviceName})";
            }

            results.Add(new BluetoothBatterySnapshot(
                DeviceName: effectiveName,
                InstanceId: entry.InstanceId,
                IsPresent: entry.IsPresent,
                IsStarted: entry.IsStarted,
                IsAepConnected: entry.IsAepConnected,
                BatteryPercent: entry.BatteryPercent,
                DevNodeStatus: entry.DevNodeStatus,
                ProblemCode: entry.ProblemCode,
                CapturedAt: now));
        }

        // Сортируем: сначала активные устройства с известным зарядом.
        results.Sort((a, b) =>
        {
            var scoreA = ComputePriorityScore(a);
            var scoreB = ComputePriorityScore(b);
            return scoreB.CompareTo(scoreA);
        });

        return results;
    }

    private static int ComputePriorityScore(BluetoothBatterySnapshot snap)
    {
        var score = 0;
        if (snap.BatteryPercent.HasValue) score += 100;
        if (snap.IsPresent) score += 40;
        if (snap.IsStarted) score += 30;
        if (snap.IsAepConnected == true) score += 20;
        if (snap.DeviceName.Contains("Xbox", StringComparison.OrdinalIgnoreCase)) score += 10;
        return score;
    }

    private static bool HasFriendlyControllerKeyword(string name) =>
        name.Contains("Xbox", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GameSir", StringComparison.OrdinalIgnoreCase)
        || name.Contains("G7 Pro", StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportedController(string name, string instanceId)
    {
        if (HasFriendlyControllerKeyword(name))
        {
            return true;
        }

        // GameSir VID 0x3537
        if (instanceId.Contains("VID&023537", StringComparison.OrdinalIgnoreCase)
            || instanceId.Contains("VID_3537", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Microsoft VID 045E + известные PID для Xbox Wireless Controller (One S / Series X|S / Elite 2).
        if (instanceId.Contains("VID&02045E", StringComparison.OrdinalIgnoreCase)
            || instanceId.Contains("VID_045E", StringComparison.OrdinalIgnoreCase))
        {
            if (instanceId.Contains("PID&02E0", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID&02FD", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID&0B05", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID&0B13", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID&0B20", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID&0B22", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_02E0", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_02FD", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_0B05", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_0B13", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_0B20", StringComparison.OrdinalIgnoreCase)
                || instanceId.Contains("PID_0B22", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void EnumerateBluetoothDevices(string enumerator, List<RawPnpEntry> target)
    {
        var devInfoSet = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_ALLCLASSES);
        if (devInfoSet == IntPtr.Zero || devInfoSet == InvalidHandleValue)
        {
            return;
        }

        try
        {
            var devInfoData = new SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInfo(devInfoSet, index, ref devInfoData); index++)
            {
                var instanceId = GetDeviceInstanceId(devInfoSet, ref devInfoData);
                if (string.IsNullOrWhiteSpace(instanceId))
                {
                    continue;
                }

                var friendlyName = GetStringProperty(devInfoSet, ref devInfoData, DevpkeyFriendlyName);
                var deviceDesc = GetStringProperty(devInfoSet, ref devInfoData, DevpkeyDeviceDesc);
                var name = !string.IsNullOrWhiteSpace(friendlyName)
                    ? friendlyName
                    : (!string.IsNullOrWhiteSpace(deviceDesc) ? deviceDesc : instanceId);

                var battery = GetBatteryProperty(devInfoSet, ref devInfoData);
                var containerId = GetGuidProperty(devInfoSet, ref devInfoData, DevpkeyContainerId);
                var isPresentProp = GetBoolProperty(devInfoSet, ref devInfoData, DevpkeyIsPresent);
                var isAepConnected = GetBoolProperty(devInfoSet, ref devInfoData, DevpkeyAepIsConnected);

                var cmResult = CM_Get_DevNode_Status(out var devNodeStatus, out var problemCode, devInfoData.DevInst, 0);
                var cmPresent = cmResult == CR_SUCCESS;
                var isStarted = cmPresent && (devNodeStatus & DN_STARTED) != 0 && problemCode == 0;
                var isPresent = isPresentProp ?? cmPresent;

                target.Add(new RawPnpEntry(
                    DeviceName: name,
                    InstanceId: instanceId,
                    ContainerId: containerId,
                    IsPresent: isPresent,
                    IsStarted: isStarted,
                    IsAepConnected: isAepConnected,
                    BatteryPercent: battery,
                    DevNodeStatus: devNodeStatus,
                    ProblemCode: problemCode));
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static string GetDeviceInstanceId(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        SetupDiGetDeviceInstanceIdW(devInfoSet, ref devInfoData, null, 0, out var requiredSize);
        if (requiredSize == 0)
        {
            return string.Empty;
        }

        var buffer = new char[requiredSize];
        if (!SetupDiGetDeviceInstanceIdW(devInfoSet, ref devInfoData, buffer, requiredSize, out _))
        {
            return string.Empty;
        }

        return new string(buffer).TrimEnd('\0');
    }

    private static byte[]? ReadRawProperty(
        IntPtr devInfoSet,
        ref SP_DEVINFO_DATA devInfoData,
        DEVPROPKEY key,
        out uint propType)
    {
        propType = 0;
        SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out propType, null, 0, out var requiredSize, 0);
        if (requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfoData, ref key, out propType, buffer, requiredSize, out _, 0))
        {
            return null;
        }

        return buffer;
    }

    private static byte? GetBatteryProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData)
    {
        var data = ReadRawProperty(devInfoSet, ref devInfoData, DevpkeyBluetoothBattery, out var propType);
        if (data is null || data.Length == 0)
        {
            return null;
        }

        if (propType == DEVPROP_TYPE_BYTE)
        {
            return data[0] <= 100 ? data[0] : (byte)100;
        }

        if (propType == DEVPROP_TYPE_UINT32 && data.Length >= 4)
        {
            var value = BitConverter.ToUInt32(data, 0);
            return (byte)Math.Clamp(value, 0u, 100u);
        }

        return null;
    }

    private static string? GetStringProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        var data = ReadRawProperty(devInfoSet, ref devInfoData, key, out var propType);
        if (data is null || data.Length < 2 || propType != DEVPROP_TYPE_STRING)
        {
            return null;
        }

        return Encoding.Unicode.GetString(data).TrimEnd('\0');
    }

    private static bool? GetBoolProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        var data = ReadRawProperty(devInfoSet, ref devInfoData, key, out var propType);
        if (data is null || data.Length == 0 || propType != DEVPROP_TYPE_BOOLEAN)
        {
            return null;
        }

        // DEVPROP_TRUE = 0xFF (-1), DEVPROP_FALSE = 0x00.
        return data[0] != 0;
    }

    private static Guid? GetGuidProperty(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, DEVPROPKEY key)
    {
        var data = ReadRawProperty(devInfoSet, ref devInfoData, key, out var propType);
        if (data is null || data.Length != 16 || propType != DEVPROP_TYPE_GUID)
        {
            return null;
        }

        return new Guid(data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        IntPtr ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SP_DEVINFO_DATA DeviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        [Out] char[]? DeviceInstanceId,
        uint DeviceInstanceIdSize,
        out uint RequiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr DeviceInfoSet,
        ref SP_DEVINFO_DATA DeviceInfoData,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_Status(
        out uint pulStatus,
        out uint pulProblemNumber,
        uint dnDevInst,
        uint ulFlags);
}
