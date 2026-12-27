// SPDX-License-Identifier: Artistic-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VirtualSerialMaster.Core;

namespace VirtualSerialMaster.Windows;

/// <summary>
/// The physical COM port. Uses the Windows API directly rather than SerialPort, so that DTR and RTS are set to
/// their configured idle state in the first settings call and removal of a USB device is reported reliably.
/// </summary>
public sealed class SerialDevice : IDeviceFactory
{
    private readonly DeviceConfig _config;

    public SerialDevice(DeviceConfig config) => _config = config;

    public ValueTask<IDeviceConnection> OpenAsync(CancellationToken cancel) => new(Open(_config));

    public static IDeviceConnection Open(DeviceConfig config)
    {
        var handle = CreateFile(@"\\.\" + config.Port, GenericRead | GenericWrite, 0, 0, OpenExisting, FileFlagOverlapped, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException(error switch
            {
                2 or 3 => $"{config.Port} isn't present. Is the device plugged in and switched on?",
                5 or 32 => $"{config.Port} is in use by another program.",
                _ => $"{config.Port} can't be opened: {new Win32Exception(error).Message}",
            });
        }

        try
        {
            var dcb = new Dcb { Length = Marshal.SizeOf<Dcb>() };
            Check(GetCommState(handle, ref dcb), config.Port, "read the settings");
            dcb.BaudRate = config.BaudRate;
            dcb.ByteSize = (byte)config.DataBits;
            dcb.Parity = (byte)config.Parity;     // The enums use the Windows values.
            dcb.StopBits = (byte)config.StopBits;
            dcb.XonChar = 0x11;
            dcb.XoffChar = 0x13;
            dcb.XonLimit = dcb.XoffLimit = 512;
            dcb.Flags = FlagBinary;
            if (config.Parity != SerialParity.None)
                dcb.Flags |= FlagParity;
            if (config.IdleDtr)
                dcb.Flags |= FlagDtrEnable;
            if (config.FlowControl == SerialFlow.RtsCts)
                dcb.Flags |= FlagCtsFlow | FlagRtsHandshake;
            else if (config.IdleRts)
                dcb.Flags |= FlagRtsEnable;
            if (config.FlowControl == SerialFlow.XonXoff)
                dcb.Flags |= FlagOutX | FlagInX;
            Check(SetCommState(handle, ref dcb), config.Port, "apply the settings");

            // A read returns as soon as there is any data. Both reads and writes are ended by the driver itself after a
            // while, so nothing is ever left waiting in it: with Icom's USB driver, a request that was still waiting
            // when the port closed never ended, and kept the port in use until the radio was unplugged.
            var timeouts = new CommTimeouts
            {
                ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = ReadTimeoutMs,
                WriteConstant = WriteTimeoutMs,
            };
            Check(SetCommTimeouts(handle, ref timeouts), config.Port, "apply the timeouts");
            PurgeComm(handle, PurgeAll);
            return new Connection(handle, config);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void Check(bool ok, string port, string action)
    {
        if (!ok)
            throw new IOException($"{port}: couldn't {action}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
    }

    private sealed class Connection(SafeFileHandle handle, DeviceConfig config) : IDeviceConnection
    {
        private int _disposed, _busy;
        private readonly FileStream _stream = new(handle, FileAccess.ReadWrite, bufferSize: 0, isAsync: true);

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                int count;
                var clock = Stopwatch.StartNew();
                Interlocked.Increment(ref _busy);
                try
                {
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                    // Not cancelled part-way, for the reason given above. It ends by itself soon enough.
                    count = await _stream.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                }
                finally { Interlocked.Decrement(ref _busy); }

                if (count > 0)
                    return count;
                if (clock.ElapsedMilliseconds < ReadTimeoutMs / 2)
                {
                    CheckHealth(); // Ended early without data: is the device still there?
                    await Task.Delay(20, cancel).ConfigureAwait(false);
                }
            }
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel)
        {
            var clock = Stopwatch.StartNew();
            Interlocked.Increment(ref _busy);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                await _stream.WriteAsync(data, CancellationToken.None).ConfigureAwait(false);
            }
            finally { Interlocked.Decrement(ref _busy); }
            // Windows reports a write that timed out as a success with fewer bytes, which the stream doesn't pass on.
            if (clock.ElapsedMilliseconds >= WriteTimeoutMs - 100)
                throw new TimeoutException($"{config.Port}: the device isn't accepting data.");
        }

        public void SetLines(bool dtr, bool rts)
        {
            Check(EscapeCommFunction(handle, dtr ? SetDtr : ClearDtr), config.Port, "set DTR");
            if (config.FlowControl != SerialFlow.RtsCts)
                Check(EscapeCommFunction(handle, rts ? SetRts : ClearRts), config.Port, "set RTS");
        }

        public void CheckHealth() => Check(ClearCommError(handle, out _, 0), config.Port, "reach the device");

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            if (!SpinWait.SpinUntil(() => Volatile.Read(ref _busy) == 0, (int)WriteTimeoutMs + 500))
            {
                PurgeComm(handle, PurgeAll); // The driver ignored its own time limits. This is the last resort.
                CancelIoEx(handle, 0);
            }
            _stream.Dispose();
        }
    }

    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    private const uint FlagBinary = 0x1, FlagParity = 0x2, FlagCtsFlow = 0x4, FlagDtrEnable = 0x10, FlagOutX = 0x100, FlagInX = 0x200;
    private const uint FlagRtsEnable = 0x1000, FlagRtsHandshake = 0x2000;
    private const uint SetRts = 3, ClearRts = 4, SetDtr = 5, ClearDtr = 6;
    private const uint PurgeAll = 0xF; // Abort and clear, both directions.
    private const uint ReadTimeoutMs = 200, WriteTimeoutMs = 2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Dcb
    {
        public int Length;
        public int BaudRate;
        public uint Flags;
        public ushort Reserved;
        public ushort XonLimit;
        public ushort XoffLimit;
        public byte ByteSize;
        public byte Parity;
        public byte StopBits;
        public byte XonChar;
        public byte XoffChar;
        public byte ErrorChar;
        public byte EofChar;
        public byte EventChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CommTimeouts
    {
        public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetCommState(SafeFileHandle handle, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommState(SafeFileHandle handle, ref Dcb dcb);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetCommTimeouts(SafeFileHandle handle, ref CommTimeouts timeouts);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool EscapeCommFunction(SafeFileHandle handle, uint function);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PurgeComm(SafeFileHandle handle, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle handle, nint overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ClearCommError(SafeFileHandle handle, out uint errors, nint status);
}
