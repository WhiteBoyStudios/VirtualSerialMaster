// SPDX-License-Identifier: Artistic-2.0
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.App;

/// <param name="Description">What Device Manager calls it, such as "IC-7300MK2 Serial Port A (CI-V)".</param>
public sealed record PhysicalPort(string Name, string Description);

/// <summary>What the app needs from the operating system.</summary>
public interface IPlatform
{
    /// <summary>Serial ports that aren't this program's own virtual ports.</summary>
    IReadOnlyList<PhysicalPort> GetPhysicalPorts();

    /// <summary>Virtual ports that exist now, whichever radio they belong to.</summary>
    IReadOnlyList<string> GetVirtualPorts();

    /// <summary>COM numbers Windows has already given to something, plugged in or not.</summary>
    IReadOnlySet<int> GetTakenPortNumbers();

    /// <summary>Asks for administrator permission. Throws OperationCanceledException if it is declined.</summary>
    Task ChangeVirtualPortsAsync(IReadOnlyList<string> create, IReadOnlyList<string> remove);

    IDeviceFactory CreateDevice(DeviceConfig config);
    IClientFactory CreateClients();

    bool StartsWithWindows { get; set; }
}
