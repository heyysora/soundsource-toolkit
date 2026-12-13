using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SoundSource.Games;

namespace SoundSource.UI;

/// <summary>
/// The game library: every installed game that uses FMOD or Wwise, found by scanning the
/// launchers and the folders added here, with what the toolkit can and cannot do for each.
/// Pick one and Open goes straight to its audio. Rescan after installing a game; Validate runs
/// the whole workflow against the installed game without changing it.
/// </summary>
public sealed class GamePickerWindow : Window
{
    private readonly ListBox _list = new() { Width = 300, Background = Brushes.Transparent };
    private readonly StackPanel _info = new() { Spacing = 8 };
    private readonly TextBlock _summary = new() { Foreground = Palette.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _progress = new() { Foreground = Palette.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button _open = new() { Content = "Open", Width = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _validate = new() { Content = "Validate" };
    private readonly Button _rescan = new() { Content = "Rescan" };
    private readonly Button _addFolder = new() { Content = "Add a folder…" };
    private readonly Settings _settings;
    private readonly string _currentId;
    private GameLibrary _library = new();
    private bool _busy;

    public (GameProfile Profile, string Folder)? Result { get; private set; }

    /// <summary>Where the library is kept; a render or a test points it elsewhere.</summary>
    public string LibraryPath { get; init; }

    /// <summary>Scan by itself when the library has never been scanned (off for renders and tests).</summary>
    public bool ScanWhenEmpty { get; init; } = true;

    public GamePickerWindow(Settings settings, string currentId)
    {
        _settings = settings;
        _currentId = currentId;
        Title = "Game library";
        Width = 980; Height = 620; MinWidth = 780; MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Bg"));

        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ScannedGame>((g, _) =>
        {
            if (g is null) return new TextBlock();
            var s = new StackPanel { Margin = new Thickness(2, 5), Opacity = g.Status == LibraryStatus.DetectedUnsupported ? 0.6 : 1 };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            top.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = StatusBrush(g.Status), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(new TextBlock { Text = g.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            s.Children.Add(top);
            s.Children.Add(new TextBlock
            {
                Text = $"{g.MiddlewareLabel} · {g.StatusLabel}" + (g.ValidationPassed is { } v ? v ? " · validated" : " · validation failed" : ""),
                FontSize = 11, Foreground = Palette.Muted, Margin = new Thickness(16, 0, 0, 0),
            });
            return s;
        });
        _list.SelectionChanged += (_, _) => ShowGame();

        foreach (var b in new[] { _validate, _rescan, _addFolder }) b.Classes.Add("tool");
        _open.Classes.Add("accent");
        _open.Click += (_, _) => Accept();
        _validate.Click += async (_, _) => await ValidateAsync();
        _rescan.Click += async (_, _) => await ScanAsync();
        _addFolder.Click += async (_, _) => await AddFolderAsync();
        ToolTip.SetTip(_validate, "Run the whole workflow against the installed game -- list, preview, extract, replace, build, install and restore -- in a temporary copy. The game itself is not changed.");
        ToolTip.SetTip(_rescan, "Look for FMOD and Wwise games again: Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net, Riot, game folders and the folders added here.");
        ToolTip.SetTip(_addFolder, "Scan a game folder no launcher knows about, and keep it in the library.");
        var close = new Button { Content = "Close", Width = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();

        var header = new DockPanel { Margin = new Thickness(16, 12, 16, 10) };
        var hb = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        hb.Children.Add(_rescan); hb.Children.Add(_addFolder);
        DockPanel.SetDock(hb, Dock.Right);
        header.Children.Add(hb);
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(new TextBlock { Text = "FMOD and Wwise games on this PC", FontSize = 16, FontWeight = FontWeight.SemiBold });
        titles.Children.Add(_summary);
        header.Children.Add(titles);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_validate); buttons.Children.Add(close); buttons.Children.Add(_open);
        var right = new DockPanel { Margin = new Thickness(20, 14, 20, 16) };
        var bottom = new StackPanel { Spacing = 8 };
        bottom.Children.Add(_progress);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        right.Children.Add(bottom);
        right.Children.Add(new ScrollViewer { Content = _info });

        var left = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(8), Child = _list };
        var body = new DockPanel();
        DockPanel.SetDock(left, Dock.Left);
        body.Children.Add(left);
        body.Children.Add(right);
        var root = new DockPanel();
        var headerBorder = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        DockPanel.SetDock(headerBorder, Dock.Top);
        root.Children.Add(headerBorder);
        root.Children.Add(body);
        Content = root;

        Opened += async (_, _) =>
        {
            _library = GameLibrary.Load(LibraryPath);
            Fill(_currentId);
            if (ScanWhenEmpty && _library.ScannedUtc == default) await ScanAsync();
        };
    }

    private static IBrush StatusBrush(LibraryStatus s) => s switch
    {
        LibraryStatus.Full => Palette.TagGreen,
        LibraryStatus.Supported => Palette.Accent,
        LibraryStatus.Experimental => Palette.TagPurple,
        _ => Palette.Muted,
    };

    private ScannedGame Picked => _list.SelectedItem as ScannedGame;

    /// <summary>The games listed, for tests and renders.</summary>
    internal IReadOnlyList<ScannedGame> Listed => _library.Games;

    internal void Select(string folder) =>
        _list.SelectedItem = _library.Games.FirstOrDefault(g => g.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));

    internal string DetailsText =>
        string.Join("\n", _info.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private void Fill(string selectId = null, string selectFolder = null)
    {
        var games = _library.Games.ToList();
        _list.ItemsSource = games;
        _summary.Text = _library.ScannedUtc == default
            ? "Not scanned yet."
            : $"{games.Count} of {_library.GamesLookedAt} installed games use FMOD or Wwise · " +
              $"{games.Count(g => g.Status != LibraryStatus.DetectedUnsupported)} can be modded here · scanned {_library.ScannedUtc.ToLocalTime():g}";
        _list.SelectedItem = games.FirstOrDefault(g => selectFolder is not null && g.Folder.Equals(selectFolder, StringComparison.OrdinalIgnoreCase))
                             ?? games.FirstOrDefault(g => selectId is not null && g.ProfileId == selectId && g.CanOpen)
                             ?? games.FirstOrDefault(g => g.CanOpen) ?? games.FirstOrDefault();
        if (games.Count == 0) ShowGame();
    }

    private void Line(string label, string text, IBrush brush = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("130,*") };
        g.Children.Add(new TextBlock { Text = label, Foreground = Palette.Muted, FontSize = 12 });
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = brush ?? Palette.Fg };
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        _info.Children.Add(g);
    }

    private void ShowGame()
    {
        _info.Children.Clear();
        var g = Picked;
        _open.IsEnabled = !_busy && g is { CanOpen: true };
        _validate.IsEnabled = !_busy && g is { CanOpen: true } && g.Profile is { IsMarvelRivals: false };
        if (g is null)
        {
            _info.Children.Add(new TextBlock
            {
                Text = _library.ScannedUtc == default
                    ? "Rescan finds the installed games that use FMOD or Wwise."
                    : "No FMOD or Wwise games were found. Add a game's folder if no launcher knows it.",
                Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap,
            });
            return;
        }
        _info.Children.Add(new TextBlock { Text = g.Name, FontSize = 20, FontWeight = FontWeight.SemiBold });
        _info.Children.Add(new TextBlock { Text = $"{g.MiddlewareLabel}   ·   {g.StatusLabel}", Foreground = StatusBrush(g.Status) });
        _info.Children.Add(new TextBlock
        {
            Text = g.Profile is { } p && g.Status != LibraryStatus.DetectedUnsupported && !p.IsGeneric ? p.Summary : g.Reason,
            TextWrapping = TextWrapping.Wrap,
        });
        _info.Children.Add(new Border { Height = 4 });
        Line("Installed at", g.Folder);
        Line("Launcher", g.Launcher);
        Line("Audio", g.PackagingLabel + (g.Engine.Length > 0 && !g.PackagingLabel.Contains(g.Engine) ? $" ({g.Engine})" : ""));
        Line("Can", g.FeaturesLabel);
        Line("Missing", string.Join("; ", g.Missing), g.Missing.Count > 0 ? Palette.TagRed : null);
        Line("Found by", string.Join("; ", g.Evidence));
        Line("Scan", $"{g.ScannedUtc.ToLocalTime():g}" + (g.FilesSeen > 0 ? $", {g.FilesSeen:N0} files looked at" : "") + (g.Truncated ? " (stopped early: very large folder)" : ""));
        if (g.Status != LibraryStatus.DetectedUnsupported && g.Profile is { IsMarvelRivals: false })
        {
            Line("Last validation", g.ValidatedUtc is { } at
                ? $"{(g.ValidationPassed == true ? "passed" : "FAILED")}, {at.ToLocalTime():g}"
                : "not run yet: Validate checks the whole workflow without changing the game",
                g.ValidationPassed switch { true => Palette.TagGreen, false => Palette.TagRed, _ => Palette.Muted });
            if (!string.IsNullOrEmpty(g.LastValidation))
                _info.Children.Add(new Expander
                {
                    Header = "Validation details", HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = new SelectableTextBlock { Text = g.LastValidation, FontFamily = new FontFamily("Consolas,Menlo,monospace"), FontSize = 11, TextWrapping = TextWrapping.Wrap },
                });
        }
        else if (g.Profile is { IsMarvelRivals: true })
            Line("Validation", "Marvel Rivals is checked by its own self-tests (--selftest, --mutetest).");
        if (g.Status == LibraryStatus.Experimental)
            _info.Children.Add(new TextBlock
            {
                Text = "Experimental: builds are checked by decoding them back, but have not been tested in the game.",
                TextWrapping = TextWrapping.Wrap, Foreground = Palette.Muted, FontSize = 12,
            });
        _open.Content = g.Profile is { IsMarvelRivals: true } ? "Switch" : "Open";
    }

    private void SetBusy(bool busy, string text = "")
    {
        _busy = busy;
        _rescan.IsEnabled = _addFolder.IsEnabled = !busy;
        _progress.Text = text;
        ShowGame();
    }

    public async Task ScanAsync()
    {
        if (_busy) return;
        var selected = Picked?.Folder;
        SetBusy(true, "Scanning installed games…");
        var lib = _library;
        try
        {
            await Task.Run(() => lib.Scan(m => Dispatcher.UIThread.Post(() => _progress.Text = "Scanning " + m)));
            lib.Save(LibraryPath);
            SetBusy(false, $"Scan finished: {lib.Games.Count} FMOD/Wwise game(s) of {lib.GamesLookedAt} installed.");
        }
        catch (Exception ex) { SetBusy(false, "Scan failed: " + ex.Message); }
        Fill(null, selected);
    }

    private async Task AddFolderAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "A game's install folder" });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
        path = Path.GetFullPath(path).TrimEnd('\\', '/');
        if (!_library.ExtraFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) _library.ExtraFolders.Add(path);
        await ScanAsync();
        if (_library.Find(path) is { } found) _list.SelectedItem = found;
        else _progress.Text = $"{Path.GetFileName(path)}: no FMOD or Wwise audio was found there.";
    }

    private async Task ValidateAsync()
    {
        var g = Picked;
        if (g is null || _busy) return;
        SetBusy(true, $"Validating {g.Name} in a temporary copy; the game is not changed…");
        var vgm = string.IsNullOrWhiteSpace(_settings.VgmstreamPath) ? null : _settings.VgmstreamPath;
        var (ok, summary) = await Task.Run(() => GameLibrary.Validate(g, vgm, m => Dispatcher.UIThread.Post(() => _progress.Text = m.Trim())));
        g.ValidationPassed = ok;
        g.ValidatedUtc = DateTime.UtcNow;
        g.LastValidation = summary;
        try { _library.Save(LibraryPath); } catch { }
        SetBusy(false, ok ? $"{g.Name}: validation passed." : $"{g.Name}: validation failed; see the details.");
        Fill(null, g.Folder);
    }

    private void Accept()
    {
        var g = Picked;
        if (g is not { CanOpen: true }) return;
        var p = g.Profile;
        if (p.IsMarvelRivals) { Result = (p, null); Close(); return; }
        // A game's own profile knows where its audio is under the install; a shared one is
        // pointed at the folder the scan found the audio in.
        Result = (p, p.IsGeneric && g.AudioFolder.Length > 0 ? g.AudioFolder : g.Folder);
        Close();
    }
}
