// SPDX-License-Identifier: Artistic-2.0
using Vcns.VirtualCom;
using VirtualSerialMaster.Core;
using VirtualSerialMaster.Windows;

const string usage = """
    vsm run <config.json> [--monitor]   Share the devices in the configuration until Ctrl+C.
    vsm check <config.json>             Check a configuration without opening anything.
    vsm example                         Print an example configuration.

    These need an administrator prompt:
    vsm install-driver <vcnsvcom.inf>   Install the virtual-com driver package.
    vsm create-ports <config.json>      Create the configuration's virtual ports that don't exist yet.
    vsm remove-ports <config.json>      Remove the configuration's virtual ports.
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

static SplitterConfig Example() => new()
{
    Mappings =
    [
        new MappingConfig
        {
            Name = "IC-7300MK2",
            Device = new DeviceConfig { Port = "COM7", BaudRate = 115200 },
            Clients = [.. Enumerable.Range(20, 10).Select(n => new ClientConfig { Port = $"COM{n}" })],
        },
        new MappingConfig
        {
            Name = "IC-7100",
            Device = new DeviceConfig { Port = "COM4", BaudRate = 19200 },
            Clients = [.. Enumerable.Range(30, 10).Select(n => new ClientConfig { Port = $"COM{n}" })],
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
