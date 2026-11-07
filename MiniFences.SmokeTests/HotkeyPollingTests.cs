using MiniFences;

internal static class HotkeyPollingTests
{
    internal static void Run()
    {
        var probes = 0;
        var desktop = true;
        bool Probe() { probes++; return desktop; }
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
        // One minute at the production polling frequency, with two mouse shortcuts.
        for (var tick = 0; tick < 2400; tick++)
        {
            bool? context = null;
            for (var key = 0; key < 2; key++)
                Check(!MainWindow.IsPolledPageHotkeyAllowed(false, true, true, ref context, Probe),
                    "An incomplete or released shortcut must not be active.");
        }
        Check(probes == 0, "Idle mouse shortcuts must not enumerate desktop windows.");
        bool? cycle = null;
        Check(MainWindow.IsPolledPageHotkeyAllowed(true, true, false, ref cycle, Probe), "Mouse shortcuts use pointer context.");
        Check(MainWindow.IsPolledPageHotkeyAllowed(true, true, false, ref cycle, Probe) && probes == 1,
            "Two held mouse shortcuts must share this poll's hit test.");
        desktop = false;
        cycle = null;
        Check(!MainWindow.IsPolledPageHotkeyAllowed(true, true, true, ref cycle, Probe),
            "An application covering the desktop must block the next poll.");
        Check(!MainWindow.IsPolledPageHotkeyAllowed(true, true, true, ref cycle, Probe) && probes == 2,
            "Negative hit tests must also be shared within a poll.");
        cycle = null;
        Check(MainWindow.IsPolledPageHotkeyAllowed(true, false, true, ref cycle, Probe), "Desktop keyboard shortcut must remain available.");
        Check(!MainWindow.IsPolledPageHotkeyAllowed(true, false, false, ref cycle, Probe), "Keyboard page shortcut stays desktop-scoped.");
        Check(probes == 2 && cycle == null, "Keyboard shortcuts must not query mouse context.");
        desktop = true;
        Check(MainWindow.IsPolledPageHotkeyAllowed(true, true, false, ref cycle, Probe) && probes == 3,
            "Returning to the desktop must work without a stale cached context.");
        Console.WriteLine("Hotkey polling passed: 4800 idle window probes avoided; active shortcuts and per-poll context changes preserved.");
    }
}
