// SPDX-License-Identifier: Artistic-2.0
namespace VirtualSerialMaster.Core;

/// <summary>What the engine knows about the application side of a virtual port.</summary>
public readonly record struct ClientLineState(bool IsOpen, bool Dtr, bool Rts);

/// <summary>An open connection to the physical serial device.</summary>
public interface IDeviceConnection : IDisposable
{
    /// <summary>Completes as soon as at least one byte is available. Returns 0 or throws when the device is gone.</summary>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel);

    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel);

    void SetLines(bool dtr, bool rts);

    /// <summary>Throws if the device has gone away without failing a pending read.</summary>
    void CheckHealth();
}

/// <summary>Opens the physical device. Called again after every disconnect.</summary>
public interface IDeviceFactory
{
    ValueTask<IDeviceConnection> OpenAsync(CancellationToken cancel);
}

/// <summary>The engine's end of one virtual COM port.</summary>
public interface IClientConnection : IDisposable
{
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel);

    /// <summary>May wait for as long as the application doesn't read.</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel);

    ClientLineState GetState();
}

public interface IClientFactory
{
    ValueTask<IClientConnection> OpenAsync(string portName, CancellationToken cancel);
}
