using Quartz.UI;

namespace Quartz;

internal static class Program
{
    private const string SingleInstanceMutexName = "Local\\Quartz_XboxBatteryMonitor_SingleInstance";
    private const string ShowDashboardEventName = "Local\\Quartz_ShowDashboard_Event";

    [STAThread]
    private static void Main(string[] args)
    {
        var startMinimized = args.Any(a =>
            string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowDashboardEventName);
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isNewInstance);

        if (!isNewInstance)
        {
            // Если Quartz уже работает в трее, просто открываем его окно-дашборд.
            showEvent.Set();
            return;
        }

        ApplicationConfiguration.Initialize();

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, eventArgs) =>
        {
            MessageBox.Show(
                $"Произошла непредвиденная ошибка интерфейса:\n{eventArgs.Exception.Message}",
                "Quartz",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };

        using var context = new TrayApplicationContext(startMinimized, showEvent);
        Application.Run(context);
    }
}
