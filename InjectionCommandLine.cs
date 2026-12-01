using System.Text.Json;
using System.IO;

namespace Hexor;

internal static class InjectionCommandLine
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        var isInject = args.Any(x => x.Equals("--inject", StringComparison.OrdinalIgnoreCase));
        var isList = args.Any(x => x.Equals("--list-aion2-targets", StringComparison.OrdinalIgnoreCase));
        if (!isInject && !isList) return false;

        var output = GetArg(args, "--output");
        try
        {
            if (isList)
            {
                var targets = VendorInjectionService.DiscoverTargets();
                WriteReport(output, new { status = "ok", targets = targets.Select(t => new { t.ProcessId, ProcessStartTimeTicks = t.ProcessStartTimeTicks.ToString(), t.ProcessName, Client = t.Client?.ToString(), t.InstallPath }) });
                return true;
            }

            var modeStr = GetArg(args, "--mode") ?? "DirectX64";
            var mode = modeStr.Equals("AS", StringComparison.OrdinalIgnoreCase) || modeStr.Equals("AsSuperInject", StringComparison.OrdinalIgnoreCase)
                ? VendorInjectionMode.AsSuperInject : VendorInjectionMode.DirectX64;
            var pidStr = GetArg(args, "--pid");
            var ticksStr = GetArg(args, "--start-ticks");
            var clientDll = GetArg(args, "--client-dll");
            var auto = args.Any(x => x.Equals("--auto", StringComparison.OrdinalIgnoreCase));

            VendorInjectionTarget? target = null;
            if (auto || string.IsNullOrWhiteSpace(pidStr))
            {
                var targets = VendorInjectionService.DiscoverTargets();
                var steam = targets.Where(t => t.Client == AionInstallationClient.Steam).ToArray();
                var other = targets.Where(t => t.Client != AionInstallationClient.Steam).ToArray();
                target = steam.FirstOrDefault() ?? other.FirstOrDefault() ?? targets.FirstOrDefault();
                if (target == null) { WriteReport(output, new { status = "error", error = "No running AION2 process found." }); exitCode = 2; return true; }
            }
            else
            {
                if (!int.TryParse(pidStr, out var pid) || pid <= 0) { WriteReport(output, new { status = "error", error = "Invalid --pid." }); exitCode = 2; return true; }
                if (!long.TryParse(ticksStr, out var ticks) || ticks <= 0)
                {
                    // Try to read live start ticks for PID validation convenience
                    try { using var p = System.Diagnostics.Process.GetProcessById(pid); ticks = p.StartTime.Ticks; } catch { }
                }
                if (ticks <= 0) { WriteReport(output, new { status = "error", error = "Invalid or missing --start-ticks; could not read live process start time." }); exitCode = 2; return true; }
                var installs = new AionInstallationDiscoveryService().DiscoverOnFixedDrives();
                AionInstallationClient? client = null; string? install = null;
                try
                {
                    using var p = System.Diagnostics.Process.GetProcessById(pid);
                    var exe = p.MainModule?.FileName;
                    var match = exe != null ? installs.FirstOrDefault(i => exe.StartsWith(i.InstallationDirectory, StringComparison.OrdinalIgnoreCase)) : null;
                    client = match?.Client; install = match?.InstallationDirectory ?? (exe != null ? Path.GetDirectoryName(exe) : null);
                } catch { }
                target = new VendorInjectionTarget(pid, ticks, "Aion2", client, install);
            }

            var result = VendorInjectionService.Inject(mode, target, clientDll);
            WriteReport(output, new { status = result.Succeeded ? "ok" : "error", mode = mode.ToString(), target = new { target.ProcessId, ProcessStartTimeTicks = target.ProcessStartTimeTicks.ToString(), target.Client, target.InstallPath }, result = new { result.Succeeded, result.DmGuardResult, result.TargetStillRunning, result.Message, result.Detail } });
            exitCode = result.Succeeded ? 0 : 1;
            return true;
        }
        catch (Exception ex)
        {
            WriteReport(output, new { status = "error", error = ex.Message });
            exitCode = 1;
            return true;
        }
    }

    static string? GetArg(string[] args, string name)
    {
        var i = Array.FindIndex(args, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    static void WriteReport(string? output, object report)
    {
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        if (!string.IsNullOrWhiteSpace(output))
        {
            var dir = Path.GetDirectoryName(output);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(output, json);
        }
        Console.WriteLine(json);
    }
}
