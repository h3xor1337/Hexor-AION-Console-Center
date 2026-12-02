using Hexor;
using System.IO;

internal static class AionInstallationDiscoveryTests
{
    public static void Run(string root, Action<bool, string> assert)
    {
        var library = Path.Combine(root, "steam-library");
        var gameRoot = Path.Combine(library, "steamapps", "common", "AION2");
        var executable = Path.Combine(gameRoot, "bin64", "AION2.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "x");

        var service = new AionInstallationDiscoveryService();
        var discovered = service.DiscoverFromSteamLibraries([library]);
        var inst = discovered.FirstOrDefault();
        assert(discovered.Count == 1 && inst?.Client == AionInstallationClient.Steam && string.Equals(inst.ExecutablePath, executable, StringComparison.OrdinalIgnoreCase),
            $"Steam library discovery finds AION2; count={discovered.Count} client={inst?.Client} exe={inst?.ExecutablePath} expected={executable}");

        var selected = service.VerifyUserSelectedInstallation(gameRoot);
        assert(selected != null && string.Equals(selected.ExecutablePath, executable, StringComparison.OrdinalIgnoreCase),
            "User-selected locations require the exact verified executable layout");

        // Purple discovery should not throw and should return valid installations
        var purpleDiscovered = service.DiscoverFromPurple();
        assert(purpleDiscovered.All(p => !string.IsNullOrWhiteSpace(p.ExecutablePath) && File.Exists(p.ExecutablePath)),
            "Purple discovery returns only verified installations");

        // Forward-slash / backslash dedup
        var forwardSlashLibrary = library.Replace('\\', '/');
        var duplicated = service.DiscoverFromSteamLibraries([forwardSlashLibrary, library]);
        assert(duplicated.Count == 1, "A forward-slashed Steam library and its backslashed spelling resolve to one installation");
    }
}
