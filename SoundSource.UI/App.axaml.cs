using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace SoundSource.UI;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow { AutoLoadOnOpen = true, RemembersLayout = true };
            desktop.MainWindow = window;
            CatchStrays(window);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The real window only, so a self-test still fails loudly on an error it did not expect.
    /// An exception nothing caught is logged (<see cref="CrashLog"/>) and reported on the
    /// status line instead of closing the window on the work in it.
    /// </summary>
    private static void CatchStrays(MainWindow window)
    {
        void Report(string where, Exception ex)
        {
            var log = CrashLog.Write(where, ex);
            var line = $"something went wrong and that action did not finish: {CrashLog.Short(ex)}" +
                       (log is null ? "" : $"   (details: {log})");
            if (Dispatcher.UIThread.CheckAccess()) window.Say(line);
            else Dispatcher.UIThread.Post(() => window.Say(line));
        }

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Report("ui", e.Exception);
            e.Handled = true;
        };

        // A task started and not awaited that faulted: noticed when it is collected.
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Report("task", e.Exception);
            e.SetObserved();
        };

        // Off any thread the dispatcher owns: cannot be stopped, but can be written down.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write("fatal", e.ExceptionObject as Exception);
    }
}
