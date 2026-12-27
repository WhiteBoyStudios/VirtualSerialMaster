// SPDX-License-Identifier: Artistic-2.0
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vcns.VirtualCom;
using VirtualSerialMaster.App;
using VirtualSerialMaster.Core;
using VirtualSerialMaster.Windows;

namespace VirtualSerialMaster.Desktop;

internal sealed class WindowsPlatform : IPlatform
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "VirtualSerialMaster";

    public IReadOnlyList<PhysicalPort> GetPhysicalPorts()
    {
        var ours = GetVirtualPorts().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = SerialPorts.GetFriendlyNames();
        using var map = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        var present = map?.GetValueNames().Select(n => map.GetValue(n) as string).OfType<string>() ?? [];
        return [.. present.Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !ours.Contains(p))
            .OrderBy(p => int.TryParse(p.AsSpan(Math.Min(3, p.Length)), out var n) ? n : int.MaxValue)
            .Select(p => new PhysicalPort(p, names.GetValueOrDefault(p, "")))];
    }

    public IReadOnlyList<string> GetVirtualPorts() => [.. VirtualComDevices.List().Select(p => p.PortName).OfType<string>()];

    public IReadOnlySet<int> GetTakenPortNumbers()
    {
        var taken = new HashSet<int>();
        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\COM Name Arbiter"))
        {
            // One bit per COM number, starting with COM1.
            if (key?.GetValue("ComDB") is byte[] bits)
                for (var i = 0; i < bits.Length * 8; i++)
                    if ((bits[i / 8] & (1 << (i % 8))) != 0)
                        taken.Add(i + 1);
        }
        foreach (var port in GetPhysicalPorts())
            if (port.Name.StartsWith("COM") && int.TryParse(port.Name.AsSpan(3), out var n))
                taken.Add(n);
        return taken;
    }

    public Task ChangeVirtualPortsAsync(IReadOnlyList<string> create, IReadOnlyList<string> remove) => PortChanger.RunElevatedAsync(create, remove);

    public IDeviceFactory CreateDevice(DeviceConfig config) => new SerialDevice(config);
    public IClientFactory CreateClients() => new VirtualComClients();

    public bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string command && command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
                key.SetValue(RunName, $"\"{Environment.ProcessPath}\" --minimized");
            else
                key.DeleteValue(RunName, throwOnMissingValue: false);
        }
    }
}

/// <summary>The names Device Manager shows for the ports that are plugged in.</summary>
internal static class SerialPorts
{
    public static Dictionary<string, string> GetFriendlyNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ports = new Guid("4D36E978-E325-11CE-BFC1-08002BE10318");
        var set = SetupDiGetClassDevs(ref ports, null, 0, Present);
        if (set == -1)
            return names;
        try
        {
            var device = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>() };
            var buffer = new byte[1024];
            for (var i = 0; SetupDiEnumDeviceInfo(set, i, ref device); i++)
            {
                if (!SetupDiGetDeviceRegistryProperty(set, ref device, FriendlyName, out _, buffer, buffer.Length, out var length))
                    continue;
                var text = System.Text.Encoding.Unicode.GetString(buffer, 0, Math.Clamp(length, 0, buffer.Length)).TrimEnd('\0');
                var open = text.LastIndexOf("(COM", StringComparison.OrdinalIgnoreCase);
                var close = open < 0 ? -1 : text.IndexOf(')', open);
                if (close > 0)
                    names[text[(open + 1)..close]] = text[..open].Trim();
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return names;
    }

    private const int Present = 2, FriendlyName = 12;

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public int Size;
        public Guid Class;
        public int Instance;
        public nint Reserved;
    }

    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode)]
    private static extern nint SetupDiGetClassDevs(ref Guid guid, string? enumerator, nint parent, int flags);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiEnumDeviceInfo(nint set, int index, ref DeviceInfo device);
    [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW")]
    private static extern bool SetupDiGetDeviceRegistryProperty(nint set, ref DeviceInfo device, int property, out int type, byte[] buffer, int size, out int needed);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
}
