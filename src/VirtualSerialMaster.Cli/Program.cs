// SPDX-License-Identifier: Artistic-2.0
using Vcns.VirtualCom;
using VirtualSerialMaster.Core;
using VirtualSerialMaster.Windows;

const string usage = """
    vsm run <config.json> [--monitor]   Share the devices in the configuration until Ctrl+C.
    vsm check <config.json>             Check a configuration without opening anything.
    vsm add <config.json> <name> <device port> <baud rate> <first virtual port> <how many, 1 to 10>
                                        Add or replace a device. Creates the file if needed. Example:
                                        vsm add config.json IC-7300MK2 COM7 115200 COM20 3
    vsm example                         Print an example configuration.

    These need an administrator prompt:
    vsm install-driver <vcnsvcom.inf>   Install the virtual-com driver package.
    vsm create-ports <config.json>      Create the configuration's virtual ports that don't exist yet.
    vsm remove-ports <config.json>      Remove the configuration's virtual ports.
    vsm remove-port <COMn>              Remove one virtual port.
    vsm remove-all-ports                Remove every virtual port of the virtual-com driver.
    """;

try
{
    switch (args)
    {
        case ["run", var path, .. var options]:
            await RunAsync(SplitterConfig.Load(path), options.Contains("--monitor"));
            return 0;
        case ["check", var path]:
            Console.WriteLine($"OK: {SplitterConfig.Load(path).Mappings.Count} mapping(s).");
            return 0;
        case ["add", var path, var name, var device, var baud, var firstPort, var howMany]:
            Add(path, name, device, baud, firstPort, howMany);
            return 0;
        case ["example"]:
            Console.WriteLine(Example().ToJson());
            return 0;
        case ["install-driver", var inf]:
            Console.WriteLine(VirtualComDevices.InstallDriver(inf) ? "Installed. Restart Windows to finish." : "Installed.");
            return 0;
        case ["create-ports", var path]:
            foreach (var port in VirtualPorts(path).Where(p => Find(p) == null))
            {
                VirtualComDevices.Create(port);
                Console.WriteLine($"Created {port}.");
            }
            return 0;
        case ["remove-ports", var path]:
            foreach (var port in VirtualPorts(path).Where(p => Find(p) != null))
            {
                VirtualComDevices.Remove(port);
                Console.WriteLine($"Removed {port}.");
            }
            return 0;
        case ["remove-port", var port]:
            if (Find(port) == null)
                throw new InvalidDataException($"{port} is not a virtual port made by this driver.");
            VirtualComDevices.Remove(port);
            Console.WriteLine($"Removed {port}.");
            return 0;
        case ["remove-all-ports"]:
            foreach (var port in VirtualComDevices.List())
            {
                // One whose installation was cut short may have no name yet.
                VirtualComDevices.Remove(port.PortName ?? port.InstanceId);
                Console.WriteLine($"Removed {port.PortName ?? port.InstanceId}.");
            }
            return 0;
        default:
            Console.Error.WriteLine(usage);
            return 2;
    }
}
catch (Exception e)
{
    Console.Error.WriteLine($"Error: {e.Message}");
    return 1;
}

static IEnumerable<string> VirtualPorts(string path) => SplitterConfig.Load(path).Mappings.SelectMany(m => m.Clients).Select(c => c.Port).ToList();

static VirtualComPort? Find(string name) =>
    VirtualComDevices.List().FirstOrDefault(p => string.Equals(p.PortName, name, StringComparison.OrdinalIgnoreCase));

static void Add(string path, string name, string device, string baud, string firstPort, string howMany)
{
    if (!int.TryParse(baud, out var baudRate))
        throw new InvalidDataException($"\"{baud}\" is not a baud rate.");
    if (!int.TryParse(howMany, out var count) || count is < 1 or > MappingConfig.MaxClients)
        throw new InvalidDataException($"Choose 1 to {MappingConfig.MaxClients} virtual ports, not \"{howMany}\".");
    if (!firstPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || !int.TryParse(firstPort.AsSpan(3), out var first) || first < 1)
        throw new InvalidDataException($"\"{firstPort}\" is not a COM port name.");

    var config = File.Exists(path) ? SplitterConfig.Load(path) : new SplitterConfig();
    var old = config.Mappings.FirstOrDefault(m => m.Name == name);
    var ports = Enumerable.Range(first, count).Select(n => $"COM{n}").ToList();
    var mapping = (old ?? new MappingConfig { Name = name }) with
    {
        Device = (old?.Device ?? new DeviceConfig()) with { Port = device, BaudRate = baudRate },
        // A port that stays keeps its own settings.
        Clients = [.. ports.Select(p => old?.Clients.FirstOrDefault(c => c.Port == p) ?? new ClientConfig { Port = p })],
    };
    (config with { Mappings = [.. config.Mappings.Where(m => m.Name != name), mapping] }).Save(path);
    Console.WriteLine($"{name}: {device} shared as {string.Join(", ", ports)}.");
    var gone = old?.Clients.Select(c => c.Port).Except(ports).ToList() ?? [];
    if (gone.Count > 0)
        Console.WriteLine($"No longer used, but still installed: {string.Join(", ", gone)}. Remove with: vsm remove-port <name>");
}

static SplitterConfig Example() => new()
{
    Mappings =
    [
        new MappingConfig
        {
            Name = "IC-7300MK2",
            Device = new DeviceConfig { Port = "COM7", BaudRate = 115200 },
            Clients = [.. Enumerable.Range(20, 3).Select(n => new ClientConfig { Port = $"COM{n}" })],
        },
        new MappingConfig
        {
            Name = "IC-7100",
            Device = new DeviceConfig { Port = "COM4", BaudRate = 19200 },
            Clients = [.. Enumerable.Range(30, 2).Select(n => new ClientConfig { Port = $"COM{n}" })],
        },
    ],
};

static async Task RunAsync(SplitterConfig config, bool monitor)
{
    var stop = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.TrySetResult(); };

    var engines = config.Mappings.Select(m => new MappingEngine(m, new SerialDevice(m.Device), new VirtualComClients())).ToList();
    foreach (var engine in engines)
    {
        if (monitor)
            engine.Traffic += t => Console.WriteLine($"{t.Time:HH:mm:ss.fff} {t.Kind,-10} {t.Port,-6} {Convert.ToHexString(t.Data.Span)}");
        engine.Start();
    }

    Console.WriteLine("Running. Press Ctrl+C to stop.");
    var last = "";
    while (await Task.WhenAny(stop.Task, Task.Delay(1000)) != stop.Task)
    {
        var text = string.Join(Environment.NewLine, engines.Select(e => Describe(e.GetStatus())));
        if (!monitor && text != last)
            Console.WriteLine(text);
        last = text;
    }
    foreach (var engine in engines)
        await engine.DisposeAsync();
}

static string Describe(MappingStatus s)
{
    var lines = new List<string>
    {
        $"{s.Name} ({s.DevicePort}): {(s.IsConnected ? "connected" : "waiting for the device")}, in {s.BytesFromDevice}, out {s.BytesToDevice}, noise {s.NoiseFrames}"
        + (s.LastError == null ? "" : $" [{s.LastError}]"),
    };
    lines.AddRange(s.Clients.Where(c => c.IsOpen || c.LastError != null || c.BytesFromClient > 0).Select(c =>
        $"  {c.Port,-6} {(c.IsOpen ? "in use" : c.IsReady ? "idle" : "not ready"),-9} sent {c.RequestsSent}, replies {c.Replies}, timeouts {c.Timeouts}, dropped {c.DroppedFrames}, broken {c.BrokenFrames}"
        + (c.LastError == null ? "" : $" [{c.LastError}]")));
    return string.Join(Environment.NewLine, lines);
}
