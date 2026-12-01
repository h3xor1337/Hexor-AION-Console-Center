using System.IO;
using System.Linq;

namespace Hexor;

public enum CleanupItemKind { Cache, CacheReset, UpdaterData, UpdaterRegistry }
public sealed record CleanupPlanItem(CleanupItemKind Kind, string TargetPath, VendorOverlayCleanupState State, string Message, string? GameExecutablePath = null, string? ScopeRoot = null, string? ExpectedFingerprint = null);
public sealed record CleanupPlan(IReadOnlyList<CleanupPlanItem> Items)
{
    public int RemovableCount => Items.Count(x => x.State == VendorOverlayCleanupState.Skipped && x.Message.StartsWith("Verified", StringComparison.Ordinal));
    public string CustomerSummary => RemovableCount == 0 ? "No verified components are available to remove." : $"{RemovableCount} verified component(s) are ready for cleanup.";
}

// Orchestrates existing verification; it does not infer ownership or scan arbitrary drives.
public sealed class CleanupWorkflow
{
    private readonly AionInstallationDiscoveryService installations;
    private readonly UpdaterCacheCleanupService cache;
    private readonly UpdaterDataCleanupService updaterData;
    private readonly Func<string> cacheRoot;
    public CleanupWorkflow(AionInstallationDiscoveryService? installations = null, UpdaterCacheCleanupService? cache = null, Func<string>? cacheRoot = null, UpdaterDataCleanupService? updaterData = null)
    { this.installations = installations ?? new(); this.cache = cache ?? new(); this.updaterData = updaterData ?? new(); this.cacheRoot = cacheRoot ?? new Func<string>(() => UpdaterCacheCleanupService.DefaultCacheRoot); }

    public Task<CleanupPlan> PrepareAsync(Action<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        progress?.Invoke("Checking updater cache"); cancellationToken.ThrowIfCancellationRequested();
        var items = cache.Inspect(cacheRoot()).ToList();
        progress?.Invoke("Preparing cleanup"); return new CleanupPlan(NormalizeDistinct(items));
    }, cancellationToken);

    public Task<IReadOnlyList<CleanupPlanItem>> ExecuteAsync(CleanupPlan plan, Action<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<CleanupPlanItem>>(() =>
    {
        progress?.Invoke("Removing verified components"); var results = new List<CleanupPlanItem>();
        foreach (var item in plan.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Kind == CleanupItemKind.Cache) { results.Add(cache.Execute(item)); continue; }
            if (item.Kind == CleanupItemKind.CacheReset) { results.Add(cache.ExecuteReset(item)); continue; }
            if (item.Kind == CleanupItemKind.UpdaterData || item.Kind == CleanupItemKind.UpdaterRegistry) { results.Add(updaterData.Execute(item)); continue; }
        }
        progress?.Invoke("Finishing"); return results;
    }, cancellationToken);

    public Task<CleanupPlan> PrepareUpdaterDataAsync(Action<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        progress?.Invoke("Scanning updater-owned data"); cancellationToken.ThrowIfCancellationRequested();
        return new CleanupPlan(NormalizeDistinct(updaterData.Inspect()));
    }, cancellationToken);

    // Deliberately separate from PrepareAsync: callers must explicitly request this broader cache reset.
    public Task<CleanupPlan> PrepareCacheResetAsync(Action<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        progress?.Invoke("Preparing updater download-cache reset"); cancellationToken.ThrowIfCancellationRequested();
        return new CleanupPlan(NormalizeDistinct(cache.InspectReset(cacheRoot())));
    }, cancellationToken);

    private static IReadOnlyList<CleanupPlanItem> NormalizeDistinct(IEnumerable<CleanupPlanItem> items) => items
        .GroupBy(item => item.Kind + "|" + (string.IsNullOrWhiteSpace(item.TargetPath) ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(item.TargetPath))), StringComparer.OrdinalIgnoreCase)
        .Select(group => group.First()).ToArray();
}
