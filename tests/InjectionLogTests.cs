using Hexor;

internal static class InjectionLogTests
{
    internal static void Run(Action<bool, string> check)
    {
        InjectionLog.Clear();
        var changed = 0;
        void OnChanged() => changed++;
        InjectionLog.Changed += OnChanged;
        try
        {
            check(InjectionLog.Snapshot().Count == 0, "Injection log starts empty after clear");
            check(InjectionLog.RenderText().Contains("No injection logs recorded", StringComparison.Ordinal), "Empty injection log renders placeholder");

            InjectionLog.Add("helper start pid=123");
            InjectionLog.Add("helper exit code=0");
            var snap = InjectionLog.Snapshot();
            check(snap.Count == 2, "Injection log records entries");
            check(snap[0].Message == "helper start pid=123", "Injection log preserves message");
            check(changed >= 2, "Injection log raises Changed");

            var text = InjectionLog.RenderText();
            check(text.Contains("helper start pid=123", StringComparison.Ordinal), "Injection log render contains first entry");
            check(text.Contains("helper exit code=0", StringComparison.Ordinal), "Injection log render contains second entry");

            InjectionLog.Clear();
            check(InjectionLog.Snapshot().Count == 0, "Injection log clear empties buffer");
            check(InjectionLog.RenderText().Contains("No injection logs recorded", StringComparison.Ordinal), "Cleared injection log renders placeholder");
        }
        finally
        {
            InjectionLog.Changed -= OnChanged;
            InjectionLog.Clear();
        }
    }
}
