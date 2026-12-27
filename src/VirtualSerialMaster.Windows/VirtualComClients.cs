// SPDX-License-Identifier: Artistic-2.0
using Vcns.VirtualCom;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.Windows;

/// <summary>Opens the engine's end of ports made by the virtual-com driver.</summary>
public sealed class VirtualComClients : IClientFactory
{
    public ValueTask<IClientConnection> OpenAsync(string portName, CancellationToken cancel) =>
        new(new Connection(VirtualComHost.Open(portName)));

    private sealed class Connection(VirtualComHost host) : IClientConnection
    {
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel) => host.Stream.ReadAsync(buffer, cancel);

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel) => host.Stream.WriteAsync(data, cancel);

        public ClientLineState GetState()
        {
            var state = host.GetState();
            return new ClientLineState(state.ComOpen, state.Dtr, state.Rts);
        }

        public void Dispose() => host.Dispose();
    }
}
