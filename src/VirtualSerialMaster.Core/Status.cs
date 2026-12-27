// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

public enum TrafficKind { ToDevice, FromDevice, ToClient }

/// <param name="Port">The virtual port concerned, or the device's port for FromDevice.</param>
public readonly record struct TrafficEvent(DateTimeOffset Time, TrafficKind Kind, string Port, ReadOnlyMemory<byte> Data);

/// <param name="IsReady">The engine holds its end of the virtual port.</param>
/// <param name="IsOpen">An application has the port open.</param>
/// <param name="DroppedFrames">Frames for this application that didn't fit in its queue.</param>
/// <param name="RefusedRequests">Requests dropped because the device was disconnected.</param>
/// <param name="BrokenFrames">Unfinished frames from this application, never sent to the device.</param>
/// <param name="Timeouts">Requests the device didn't answer in time.</param>
public sealed record ClientStatus(
    string Port, bool IsReady, bool IsOpen, long BytesFromClient, long BytesToClient, long RequestsSent, long Replies,
    long DroppedFrames, long RefusedRequests, long BrokenFrames, long Timeouts, string? LastError);

public sealed record MappingStatus(
    string Name, string DevicePort, bool IsConnected, int Connections, long BytesFromDevice, long BytesToDevice, long NoiseFrames,
    string? LastError, IReadOnlyList<ClientStatus> Clients);
