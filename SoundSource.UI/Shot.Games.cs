using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using SoundSource.Games;

namespace SoundSource.UI;

public static partial class Shot
{
    /// <summary>
    /// SoundSource --shot-game &lt;png&gt; &lt;profile&gt; [folder] [--picker] [--bank name] [--filter text]
    /// Renders another game's workspace (or the game picker over it) the way a user sees it.
    /// Staging is pointed at a temp folder, so a render never changes what a user has staged.
    /// </summary>
    public static int TakeGame(string path, string profileId, string folder, bool picker, string bank, string filter, string stageFile)
    {
        var keep = FolderProject.AutoDir;
        FolderProject.AutoDir = Path.Combine(Path.GetTempPath(), "ss-shot-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            AppBuilder.Configure<App>().UseBundledFonts().UseSkia()
                      .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                      .SetupWithoutStarting();
            var main = new MainWindow { Width = 1440, Height = 840 };
            main.Show();
            Dispatcher.UIThread.RunJobs();

            var profile = GameRegistry.Find(profileId) ?? throw new ArgumentException("unknown profile " + profileId);
            if (!profile.IsMarvelRivals)
            {
                folder ??= profile.DetectInstall() ?? throw new InvalidOperationException($"{profile.Name} is not installed here");
                var opening = main.OpenGameAsync(profile, folder);
                while (!opening.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
                if (!opening.Result) throw new InvalidOperationException("could not open " + folder);
                var view = main.GameView;
                if (bank is not null) view.SelectBank(view.Workspace.Containers.FirstOrDefault(c => c.Path.Contains(bank, StringComparison.OrdinalIgnoreCase))?.Path ?? "");
                if (filter is not null) view.SetFilter(filter);
                Dispatcher.UIThread.RunJobs();
                var shown = view.Shown.ToList();
                if (stageFile is not null && shown.Count > 1)
                {
                    view.Stage([(shown[1], stageFile)]);
                    Dispatcher.UIThread.RunJobs();
                }
                if (shown.Count > 1) view.Select(view.Shown.ElementAt(1));
                main.Say($"{profile.Name}: {view.Workspace.Items.Count:N0} sounds in {view.Workspace.Containers.Count(c => c.Count > 0)} banks.");
            }
            Dispatcher.UIThread.RunJobs();

            Window target = main;
            if (picker)
            {
                var p = new GamePickerWindow(main.Config, profile.Id) { Width = 980, Height = 620, ScanWhenEmpty = false };
                p.Show();
                target = p;
            }
            for (var i = 0; i < 6; i++)
            {
                Thread.Sleep(60);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            var frame = target.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame was rendered");
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using (var file = File.Create(full)) frame.Save(file);
            Console.WriteLine($"{target.Bounds.Width:0}x{target.Bounds.Height:0} -> {full}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("could not render: " + ex);
            return 1;
        }
        finally
        {
            try { Directory.Delete(FolderProject.AutoDir, true); } catch { }
            FolderProject.AutoDir = keep;
        }
    }
}
