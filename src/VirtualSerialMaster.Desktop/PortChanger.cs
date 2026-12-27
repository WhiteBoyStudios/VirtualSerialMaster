// SPDX-License-Identifier: Artistic-2.0
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.RegularExpressions;
using Vcns.VirtualCom;

namespace VirtualSerialMaster.Desktop;

/// <summary>
/// Adding and removing virtual ports needs administrator rights, which the app itself doesn't have. It starts a
/// second copy of itself with them, for this one job, and reads what went wrong through a pipe.
/// </summary>
internal static partial class PortChanger
{
    public const string Argument = "--change-ports";
    private const int PermissionDeclined = 1223;

    [GeneratedRegex(@"^COM([1-9]\d{0,2})$")]
    private static partial Regex PortName();

    public static async Task RunElevatedAsync(IReadOnlyList<string> create, IReadOnlyList<string> remove)
    {
        var pipeName = "VirtualSerialMaster-" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        string[] arguments = [Argument, pipeName, .. create.Select(p => "+" + p), .. remove.Select(p => "-" + p)];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("The helper didn't start."); }
        catch (Win32Exception e) when (e.NativeErrorCode == PermissionDeclined) { throw new OperationCanceledException(); }

        using (process)
        {
            var exited = process.WaitForExitAsync();
            var problem = "";
            if (await Task.WhenAny(pipe.WaitForConnectionAsync(), exited) != exited || pipe.IsConnected)
            {
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                problem = await reader.ReadToEndAsync();
            }
            await exited;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(problem.Length > 0 ? problem : "Windows couldn't change the virtual ports.");
        }
    }

    /// <summary>The elevated copy. Accepts nothing but port names, and only ever removes this driver's own ports.</summary>
    public static int RunHere(string pipeName, IReadOnlyList<string> changes)
    {
        var done = new List<string>();
        try
        {
            if (changes.Any(c => c.Length < 2 || c[0] is not ('+' or '-') || !PortName().IsMatch(c[1..])))
                throw new ArgumentException("That isn't a list of port names.");
            foreach (var change in changes.OrderBy(c => c[0] == '-'))
            {
                var port = change[1..];
                var exists = VirtualComDevices.List().Any(p => string.Equals(p.PortName, port, StringComparison.OrdinalIgnoreCase));
                if (change[0] == '+' && !exists)
                {
                    VirtualComDevices.Create(port);
                    done.Add(port);
                }
                else if (change[0] == '-' && exists)
                {
                    VirtualComDevices.Remove(port);
                }
            }
            return 0;
        }
        catch (Exception e)
        {
            foreach (var port in done) // All or nothing for the added ports.
                try { VirtualComDevices.Remove(port); } catch (Exception) { }
            Tell(pipeName, $"{e.Message} Is the virtual-com driver installed?");
            return 1;
        }
    }

    private static void Tell(string pipeName, string message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            pipe.Connect(3000);
            pipe.Write(Encoding.UTF8.GetBytes(message));
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { }
    }
}
