using DisplayProfileSwitcher.UI;

namespace DisplayProfileSwitcher;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\DisplayProfileSwitcher_SingleInstance_8FC24182";
    private const string ShowSettingsEventName = @"Local\DisplayProfileSwitcher_ShowSettings_8FC24182";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // Signal the running tray instance to open/focus the Settings window instead of spawning a duplicate icon.
            try
            {
                using EventWaitHandle existingSignal = EventWaitHandle.OpenExisting(ShowSettingsEventName);
                _ = existingSignal.Set();
            }
            catch
            {
            }

            return;
        }

        using var showSettingsSignal = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            ShowSettingsEventName);

        ApplicationConfiguration.Initialize();

        using var trayContext = new TrayApplicationContext(showSettingsSignal);

        if (args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase)))
        {
            trayContext.ShowSettingsWindow();
        }

        try
        {
            Application.Run(trayContext);
        }
        finally
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
            }
        }
    }
}
