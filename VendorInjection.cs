using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Hexor;

public enum VendorInjectionMode { DirectX64 = 100, AsSuperInject = 200 }

public sealed record VendorInjectionTarget(int ProcessId, long ProcessStartTimeTicks, string ProcessName, AionInstallationClient? Client, string? InstallPath);

public sealed record VendorInjectionResult(bool Succeeded, int DmGuardResult, bool TargetStillRunning, string Message, string? Detail = null);

internal static class VendorInjectionService
{
    const int HelperTimeoutMs = 30000;

    public static VendorInjectionResult Inject(VendorInjectionMode mode, VendorInjectionTarget target, string? clientDllPath = null)
    {
        if (target.ProcessId <= 0) return Fail("Invalid process id.");
        if (target.ProcessStartTimeTicks <= 0) return Fail("Missing process start-tick validation.");
        if (!IsTargetRunning(target)) return Fail($"AION2 process {target.ProcessId} is not running or start tick does not match.");

        var dll = ResolveClientDll(target, clientDllPath);
        if (dll == null) return Fail("ClientDll.dll not found for target installation.");
        if (!File.Exists(dll)) return Fail($"ClientDll.dll not found: {dll}");

        return mode == VendorInjectionMode.AsSuperInject
            ? InjectAs(target, dll)
            : InjectDirect(target, dll);
    }

    public static IReadOnlyList<VendorInjectionTarget> DiscoverTargets(AionInstallationDiscoveryService? discovery = null)
    {
        discovery ??= new AionInstallationDiscoveryService();
        var installs = discovery.DiscoverOnFixedDrives()
            .Concat(discovery.DiscoverFromSteamLibraries(discovery.ReadSteamLibraries()))
            .Concat(discovery.DiscoverFromPurple())
            .DistinctBy(x => x.InstallationDirectory, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var results = new List<VendorInjectionTarget>();
        foreach (var proc in Process.GetProcessesByName("Aion2"))
        {
            try
            {
                var start = TryGetStartTicks(proc);
                if (start <= 0) continue;
                var exe = TryGetProcessPath(proc);
                var install = exe != null ? installs.FirstOrDefault(i => PathsEqual(i.ExecutablePath, exe) || PathsEqual(i.InstallationDirectory, Path.GetDirectoryName(exe))) : null;
                if (install == null && exe != null)
                    install = installs.FirstOrDefault(i => exe.StartsWith(i.InstallationDirectory, StringComparison.OrdinalIgnoreCase));
                var client = install?.Client;
                results.Add(new VendorInjectionTarget(proc.Id, start, proc.ProcessName, client, install?.InstallationDirectory ?? (exe != null ? Path.GetDirectoryName(exe) : null)));
            }
            catch { }
            finally { try { proc.Dispose(); } catch { } }
        }
        return results;
    }

    static VendorInjectionResult InjectDirect(VendorInjectionTarget target, string clientDllPath)
    {
        var helper = ResolveInjectorPath(VendorInjectionMode.DirectX64);
        if (helper == null || !File.Exists(helper)) return Fail("LegionInjector.exe (DirectX64) not found. Set HEXOR_VENDOR_INJECTOR or place it alongside Hexor.");
        return RunHelper(helper, target, clientDllPath, "DirectX64");
    }

    static VendorInjectionResult InjectAs(VendorInjectionTarget target, string clientDllPath)
    {
        var helper = ResolveInjectorPath(VendorInjectionMode.AsSuperInject);
        if (helper == null || !File.Exists(helper)) return Fail("AS injector helper not found. Set HEXOR_AS_INJECTOR or place it alongside Hexor.");
        return RunHelper(helper, target, clientDllPath, "AS");
    }

    static VendorInjectionResult RunHelper(string helper, VendorInjectionTarget target, string clientDllPath, string label)
    {
        var requestPath = Path.Combine(Path.GetTempPath(), "hexor-inject-request-" + Guid.NewGuid().ToString("N") + ".json");
        var responsePath = Path.Combine(Path.GetTempPath(), "hexor-inject-response-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var request = new Dictionary<string, object> {
                ["processId"] = target.ProcessId,
                ["processStartTimeTicks"] = target.ProcessStartTimeTicks.ToString(CultureInfo.InvariantCulture),
                ["clientDllPath"] = clientDllPath
            };
            File.WriteAllText(requestPath, JsonSerializer.Serialize(request));
            if (File.Exists(responsePath)) File.Delete(responsePath);
            var psi = new ProcessStartInfo(helper) {
                UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(helper) ?? AppContext.BaseDirectory,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            psi.ArgumentList.Add("--request"); psi.ArgumentList.Add(requestPath);
            psi.ArgumentList.Add("--response"); psi.ArgumentList.Add(responsePath);
            using var proc = Process.Start(psi);
            if (proc == null) return Fail($"Failed to start {label} injector helper.");
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(HelperTimeoutMs)) { try { proc.Kill(entireProcessTree: true); } catch { } return Fail($"{label} injector helper timed out."); }
            var outText = stdout.GetAwaiter().GetResult();
            var errText = stderr.GetAwaiter().GetResult();
            if (!File.Exists(responsePath))
                return Fail($"{label} injector produced no response. exit={proc.ExitCode} {(string.IsNullOrWhiteSpace(errText) ? outText : errText)}".Trim());
            using var doc = JsonDocument.Parse(File.ReadAllText(responsePath));
            var root = doc.RootElement;
            var ok = root.TryGetProperty("succeeded", out var s) && s.ValueKind == JsonValueKind.True;
            var guard = root.TryGetProperty("dmGuardResult", out var g) && g.TryGetInt32(out var gv) ? gv : 0;
            var running = !root.TryGetProperty("targetStillRunning", out var r) || r.ValueKind != JsonValueKind.False;
            var detail = root.TryGetProperty("detail", out var d) ? d.ToString() : null;
            var respPid = root.TryGetProperty("processId", out var p) && p.TryGetInt32(out var pv) ? pv : target.ProcessId;
            var respTicks = root.TryGetProperty("processStartTimeTicks", out var t) ? ParseLong(t) : target.ProcessStartTimeTicks;
            if (respPid != target.ProcessId || respTicks != target.ProcessStartTimeTicks)
                return Fail($"{label} injector response identity mismatch (PID/start-tick).");
            return new VendorInjectionResult(ok && guard == 1 && running, guard, running, ok ? $"{label} injection succeeded." : $"{label} injection failed.", detail ?? TrimDetail(outText, errText));
        }
        catch (Exception ex) { return Fail($"{label} injector call failed: " + ex.Message); }
        finally { TryDelete(requestPath); TryDelete(responsePath); }
    }

    static string? ResolveClientDll(VendorInjectionTarget target, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return Path.GetFullPath(explicitPath);
        var env = Environment.GetEnvironmentVariable("HEXOR_CLIENT_DLL");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return Path.GetFullPath(env);
        var install = target.InstallPath;
        if (!string.IsNullOrWhiteSpace(install))
        {
            foreach (var c in new[] {
                Path.Combine(install, "ClientDll.dll"),
                Path.Combine(install, "Client", "ClientDll", "ClientDll.dll"),
                Path.Combine(install, "bin64", "ClientDll.dll"),
            }) if (File.Exists(c)) return c;
        }
        return null;
    }

    static string? ResolveInjectorPath(VendorInjectionMode mode)
    {
        var env = Environment.GetEnvironmentVariable(mode == VendorInjectionMode.AsSuperInject ? "HEXOR_AS_INJECTOR" : "HEXOR_VENDOR_INJECTOR");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return Path.GetFullPath(env);
        var baseDir = AppContext.BaseDirectory;
        var names = mode == VendorInjectionMode.AsSuperInject
            ? new[] { "AsInjectorCli.exe", "ASInjectorCli.exe", "LegionAsInjector.exe" }
            : new[] { "LegionInjector.exe", "DirectX64Cli.exe" };
        foreach (var n in names)
        {
            var p = Path.Combine(baseDir, n); if (File.Exists(p)) return p;
            p = Path.Combine(baseDir, "vendor", n); if (File.Exists(p)) return p;
        }
        return null;
    }

    static bool IsTargetRunning(VendorInjectionTarget target)
    {
        try
        {
            using var p = Process.GetProcessById(target.ProcessId);
            if (p.HasExited) return false;
            var ticks = TryGetStartTicks(p);
            return ticks > 0 && ticks == target.ProcessStartTimeTicks;
        }
        catch { return false; }
    }

    static long TryGetStartTicks(Process p) { try { return p.StartTime.Ticks; } catch { return 0; } }
    static string? TryGetProcessPath(Process p) { try { return p.MainModule?.FileName; } catch { return null; } }

    static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try { return string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    static long ParseLong(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var n)) return n;
        if (e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return 0;
    }

    static string TrimDetail(string stdout, string stderr)
    {
        var s = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
        return s.Length > 500 ? s[..500] : s;
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    static VendorInjectionResult Fail(string msg) => new(false, 0, false, msg);
}