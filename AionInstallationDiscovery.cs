using Microsoft.Win32;
using System.IO;
using System.Linq;

namespace Hexor;

public enum AionInstallationClient { Steam, Purple, UserSelected, Unknown }
public sealed record AionInstallation(string InstallationDirectory, string ExecutablePath, AionInstallationClient Client, string Source);

// Discovers local AION2 installs by scanning known launcher install roots.
// Supports Steam library detection and Purple (NCSoft Purple) detection.
// Evidence-led: only paths that actually contain an AION2 executable are returned.
public sealed class AionInstallationDiscoveryService
{
    public string? NormalizeGameRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var candidate = path.Trim().Trim('"');
        if (File.Exists(candidate) && string.Equals(Path.GetFileName(candidate), "AION2.exe", StringComparison.OrdinalIgnoreCase))
            candidate = Path.GetDirectoryName(candidate) ?? candidate;
        return Directory.Exists(candidate) ? Path.GetFullPath(candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) : null;
    }

    public AionInstallation? VerifyInstallation(string? path, AionInstallationClient client, string source)
    {
        var root = NormalizeGameRoot(path);
        if (root == null) return null;
        var exe = Path.Combine(root, "bin64", "AION2.exe");
        if (!File.Exists(exe)) exe = Path.Combine(root, "AION2.exe");
        if (!File.Exists(exe)) return null;
        var identified = IdentifyClient(root);
        var resolvedClient = identified != AionInstallationClient.Unknown ? identified : client;
        return new AionInstallation(root, exe, resolvedClient, source);
    }

    public AionInstallation? VerifyUserSelectedInstallation(string? path)
        => VerifyInstallation(path, AionInstallationClient.UserSelected, "user-selected");

    public AionInstallationClient IdentifyClient(string? path)
    {
        var root = NormalizeGameRoot(path);
        if (root == null) return AionInstallationClient.Unknown;
        // Steam: path contains steamapps/common pattern
        if (root.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
            || root.Contains("/steamapps/common/", StringComparison.OrdinalIgnoreCase))
            return AionInstallationClient.Steam;
        // Purple: check for Purple launcher markers nearby or NCSoft Purple paths
        if (IsPurpleInstallPath(root))
            return AionInstallationClient.Purple;
        return AionInstallationClient.Unknown;
    }

    public AionInstallation? ResolvePreferredInstallation(IEnumerable<string> candidates, IEnumerable<string> steamLibraries)
    {
        foreach (var candidate in candidates)
        {
            var install = VerifyInstallation(candidate, AionInstallationClient.UserSelected, "candidate");
            if (install != null) return install;
        }
        return DiscoverFromSteamLibraries(steamLibraries).FirstOrDefault()
            ?? DiscoverFromPurple().FirstOrDefault();
    }

    // --- Steam discovery ---

    public IReadOnlyList<AionInstallation> DiscoverFromSteamLibraries(IEnumerable<string> steamLibraries)
    {
        var found = new List<AionInstallation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in steamLibraries.Select(NormalizeGameRoot).Where(r => r != null)!)
        {
            if (!seen.Add(root!)) continue;
            foreach (var install in DiscoverFromSteamLibrary(root!))
                if (seen.Add(install.InstallationDirectory))
                    found.Add(install);
        }
        return found;
    }

    public IReadOnlyList<string> ReadSteamLibraries() => GetDefaultSteamLibraries();

    public IReadOnlyList<string> GetDefaultSteamLibraries()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (steam?.GetValue("SteamPath") is string steamPath && Directory.Exists(steamPath))
                roots.Add(Path.GetFullPath(steamPath));
        }
        catch { }

        foreach (var root in roots.ToArray())
        {
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                    File.ReadAllText(vdf), "\\\"path\\\"\\s+\\\"([^\\\"]+)\"\""))
                {
                    var p = m.Groups[1].Value.Replace("\\\\", "\\").Replace('/', '\\');
                    if (Directory.Exists(p)) roots.Add(Path.GetFullPath(p));
                }
            }
            catch (IOException) { }
        }
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private IEnumerable<AionInstallation> DiscoverFromSteamLibrary(string steamRoot)
    {
        var common = Path.Combine(steamRoot, "steamapps", "common");
        if (!Directory.Exists(common)) yield break;
        foreach (var dir in SafeEnumerateDirectories(common))
        {
            var install = VerifyInstallation(dir, AionInstallationClient.Steam, "steam-library");
            if (install != null) yield return install;
        }
    }

    // --- Purple (NCSoft Purple) discovery ---

    public IReadOnlyList<AionInstallation> DiscoverFromPurple()
    {
        var found = new List<AionInstallation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in GetPurpleInstallRoots())
        {
            var install = VerifyInstallation(root, AionInstallationClient.Purple, "purple");
            if (install != null && seen.Add(install.InstallationDirectory))
                found.Add(install);
        }
        return found;
    }

    public IReadOnlyList<string> GetPurpleInstallRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Registry: NCSoft Purple install path
        foreach (var regPath in new[]
        {
            @"Software\NCSOFT\Purple",
            @"Software\NCSoft\Purple",
            @"Software\WOW6432Node\NCSOFT\Purple",
        })
        {
            TryAddRegistryPath(roots, Registry.CurrentUser, regPath, "InstallPath");
            TryAddRegistryPath(roots, Registry.CurrentUser, regPath, "InstallDir");
            TryAddRegistryPath(roots, Registry.LocalMachine, regPath, "InstallPath");
            TryAddRegistryPath(roots, Registry.LocalMachine, regPath, "InstallDir");
        }

        // 2. Well-known Purple install locations
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        foreach (var baseDir in new[] { programFilesX86, programFiles, localAppData }.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            // Common Purple layouts: NCSoft/Purple/AION2, PURPLE/AION2, NCSoft/AION2
            foreach (var sub in new[]
            {
                Path.Combine(baseDir, "NCSoft", "Purple", "AION2"),
                Path.Combine(baseDir, "NCSOFT", "PURPLE", "AION2"),
                Path.Combine(baseDir, "PURPLE", "AION2"),
                Path.Combine(baseDir, "NCSoft", "AION2"),
                Path.Combine(baseDir, "NCSOFT", "AION2"),
            })
            {
                if (Directory.Exists(sub)) roots.Add(Path.GetFullPath(sub));
            }
        }

        // 3. Check Purple launcher default game library dirs from registry/config
        TryAddPurpleGameLibraryPaths(roots);

        return roots.ToArray();
    }

    private static bool IsPurpleInstallPath(string root)
    {
        // Heuristic: path under NCSoft/Purple or PURPLE directories, or has Purple launcher markers
        var normalized = root.Replace('/', '\\');
        if (normalized.Contains(@"\NCSoft\Purple\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\NCSOFT\PURPLE\", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\PURPLE\AION2", StringComparison.OrdinalIgnoreCase))
            return true;
        // Check for Purple launcher sibling/parent markers
        try
        {
            var parent = Directory.GetParent(root);
            for (int i = 0; i < 3 && parent != null; i++, parent = parent.Parent)
            {
                if (File.Exists(Path.Combine(parent.FullName, "PurpleLauncher.exe"))
                    || File.Exists(Path.Combine(parent.FullName, "Purple.exe")))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static void TryAddRegistryPath(HashSet<string> roots, RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            if (key?.GetValue(valueName) is string val && !string.IsNullOrWhiteSpace(val))
            {
                var p = Path.GetFullPath(val.Trim().Trim('"'));
                // The registry value may point to Purple root or game dir; add both the value and value/AION2
                if (Directory.Exists(p)) roots.Add(p);
                var aionSub = Path.Combine(p, "AION2");
                if (Directory.Exists(aionSub)) roots.Add(aionSub);
            }
        }
        catch { }
    }

    private static void TryAddPurpleGameLibraryPaths(HashSet<string> roots)
    {
        // Purple stores game library paths in registry under NCSoft\Purple\GameInstall or similar
        foreach (var regPath in new[]
        {
            @"Software\NCSOFT\Purple",
            @"Software\NCSoft\Purple",
        })
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(regPath);
                if (key == null) continue;
                // Scan all values for paths that look like directories containing AION2
                foreach (var name in key.GetValueNames())
                {
                    if (key.GetValue(name) is string val && !string.IsNullOrWhiteSpace(val))
                    {
                        var p = val.Trim().Trim('"');
                        if (Directory.Exists(p))
                        {
                            roots.Add(Path.GetFullPath(p));
                            var aionSub = Path.Combine(p, "AION2");
                            if (Directory.Exists(aionSub)) roots.Add(aionSub);
                        }
                    }
                }
            }
            catch { }
        }
    }

    public IReadOnlyList<AionInstallation> DiscoverOnFixedDrives(IEnumerable<string>? roots = null)
    {
        var scanRoots = roots ?? DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);
        var found = new List<AionInstallation>();
        foreach (var root in scanRoots)
        {
            if (!Directory.Exists(root)) continue;
            // Check Purple directories
            foreach (var purpleRoot in GetPurpleInstallRoots())
            {
                if (root.EndsWith(purpleRoot, StringComparison.OrdinalIgnoreCase)
                    || root.Contains(purpleRoot, StringComparison.OrdinalIgnoreCase))
                {
                    var install = VerifyInstallation(root, AionInstallationClient.Purple, "fixed-drive");
                    if (install != null) found.Add(install);
                    break;
                }
            }
            // Check Steam directories
            if (root.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
                || root.Contains("/steamapps/common/", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var dir in SafeEnumerateDirectories(root))
                {
                    var install = VerifyInstallation(dir, AionInstallationClient.Steam, "fixed-drive");
                    if (install != null) found.Add(install);
                }
            }
            // Check general AION2 installation
            var generalInstall = VerifyInstallation(root, AionInstallationClient.UserSelected, "fixed-drive");
            if (generalInstall != null) found.Add(generalInstall);
        }
        return found;
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path); }
        catch { return Array.Empty<string>(); }
    }
}
