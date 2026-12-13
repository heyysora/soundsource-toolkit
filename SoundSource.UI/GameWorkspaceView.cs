using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SoundSource.Games;

namespace SoundSource.UI;

/// <summary>
/// The workspace for every game that is not Marvel Rivals: one screen, the six steps in the
/// order they are done. Pick a bank on the left, listen in the middle, drop a file on a sound or
/// press Replace, and Build or Install from the toolbar. Everything engine-specific is behind
/// <see cref="AudioWorkspace"/>; this file only arranges it.
/// </summary>
public sealed class GameWorkspaceView : UserControl
{
    private readonly MainWindow _w;
    private AudioWorkspace _ws;
    private FolderProject _project = new();
    private readonly AudioPreview _preview = new();

    private readonly TextBox _filter = new() { Width = 240, PlaceholderText = "Filter sounds…  (Ctrl+F)" };
    private readonly TextBox _bankFind = new() { PlaceholderText = "Find a bank…", Margin = new Thickness(8, 8, 8, 4) };
    private readonly ListBox _banks = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly DataGrid _grid = new()
    {
        IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended, CanUserSortColumns = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HeadersVisibility = DataGridHeadersVisibility.Column,
        Background = Brushes.Transparent,
    };
    private readonly StackPanel _details = new() { Spacing = 6, Margin = new Thickness(14, 12, 14, 12) };
    private readonly StackPanel _staged = new() { Spacing = 2 };
    private readonly TextBlock _counts = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new() { FontSize = 12, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _support = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };

    public GameProfile Profile => _ws?.Profile;
    public string Folder => _ws?.Root;
    internal AudioWorkspace Workspace => _ws;
    internal IReadOnlyDictionary<string, string> Staged => _project.Staged;
    internal IEnumerable<AudioItem> Shown => _grid.ItemsSource as IEnumerable<AudioItem> ?? [];

    public GameWorkspaceView(MainWindow window)
    {
        _w = window;
        Content = Layout();
        _filter.TextChanged += (_, _) => ApplyFilter();
        _bankFind.TextChanged += (_, _) => ShowBanks();
        _banks.SelectionChanged += (_, _) => ApplyFilter();
        _grid.SelectionChanged += (_, _) => ShowDetails();
        _grid.DoubleTapped += (_, _) => Play(original: false);
        _grid.LoadingRow += (_, e) =>
        {
            if (e.Row.DataContext is AudioItem i && _project.Staged.ContainsKey(i.Key))
            {
                e.Row.Background = Palette.RowStaged;
                ToolTip.SetTip(e.Row, "Replaced by " + Path.GetFileName(_project.Staged[i.Key]));
            }
            else { e.Row.ClearValue(BackgroundProperty); ToolTip.SetTip(e.Row, null); }
        };
        KeyDown += OnKey;
        _preview.PlaybackFailed += msg => Dispatcher.UIThread.Post(() => _w.Say("playback failed: " + msg));
        Columns();
    }

    // ---- layout -----------------------------------------------------------------------------------

    private static Button Tool(string text, string tip, Action click, bool key = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) };
        b.Classes.Add("tool");
        if (key) b.Classes.Add("key");
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private static Border Rule(Thickness t) => new() { BorderBrush = Palette.Line, BorderThickness = t };

    private Control Layout()
    {
        var bar = new DockPanel { LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Tool("▶ Play", "Play the selected sound: your replacement if one is staged (Space)", () => Play(false), key: true));
        left.Children.Add(Tool("Original", "Play the game's own sound, even when a replacement is staged (Shift+Space)", () => Play(true)));
        left.Children.Add(Tool("■ Stop", "Stop playback (Esc)", Stop));
        left.Children.Add(new Border { Width = 1, Margin = new Thickness(6, 4), Background = Palette.Line });
        left.Children.Add(Tool("Replace…", "Choose an audio file for the selected sound. Dropping a file on a sound does the same.", () => _ = ReplaceAsync()));
        left.Children.Add(Tool("Unstage", "Remove the selected sounds' replacements (Delete)", Unstage));
        left.Children.Add(Tool("Extract…", "Save the selected sounds' original audio as .wav files", () => _ = ExtractAsync()));
        left.Children.Add(new Border { Width = 1, Margin = new Thickness(6, 4), Background = Palette.Line });
        left.Children.Add(Tool("Build mod", "Write every staged replacement into a folder laid out like the game's audio folder", () => _ = BuildAsync(install: false), key: true));
        left.Children.Add(Tool("Build & install", "Build, then copy the result into the game. The shipped files are backed up first.", () => _ = BuildAsync(install: true)));
        left.Children.Add(Tool("Restore originals", "Put back every game file an install replaced", () => _ = RestoreAsync()));
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        right.Children.Add(_filter);
        right.Children.Add(_counts);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(_support);
        titleRow.Children.Add(new TextBlock { Text = "  ·  ", Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        titleRow.Children.Add(_title);
        header.Children.Add(titleRow);

        var top = new Border
        {
            Padding = new Thickness(12, 10, 12, 10), BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { header, bar } },
        };

        var leftPane = new DockPanel();
        DockPanel.SetDock(_bankFind, Dock.Top);
        leftPane.Children.Add(_bankFind);
        leftPane.Children.Add(_banks);

        var stagedHeader = new TextBlock { Text = "STAGED", FontSize = 11, Foreground = Palette.Muted, Margin = new Thickness(0, 14, 0, 4) };
        var rightPane = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { _details, new Border { Margin = new Thickness(14, 0), Child = new StackPanel { Children = { stagedHeader, _staged } } } } },
        };

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("260,4,*,4,340") };
        var l = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = leftPane };
        Grid.SetColumn(l, 0); body.Children.Add(l);
        var s1 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        Grid.SetColumn(s1, 1); body.Children.Add(s1);
        Grid.SetColumn(_grid, 2); body.Children.Add(_grid);
        var s2 = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, Background = Brushes.Transparent };
        Grid.SetColumn(s2, 3); body.Children.Add(s2);
        var r = new Border { BorderBrush = Palette.Line, BorderThickness = new Thickness(1, 0, 0, 0), Child = rightPane };
        r.Bind(Border.BackgroundProperty, r.GetResourceObservable("Bg2"));
        Grid.SetColumn(r, 4); body.Children.Add(r);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(body);
        return root;
    }

    private void Columns()
    {
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "", Width = new DataGridLength(28), CanUserSort = false,
            Binding = new Avalonia.Data.Binding(".") { Converter = new StagedMark(this) },
        });
        void Col(string header, string path, double width, string sortPath = null) =>
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = header, Binding = new Avalonia.Data.Binding(path),
                Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star),
                SortMemberPath = sortPath ?? path,
            });
        Col("Sound", nameof(AudioItem.Name), 0);
        Col("Length", nameof(AudioItem.Length), 80, nameof(AudioItem.Seconds));
        Col("Format", nameof(AudioItem.Format), 250);
        Col("In", nameof(AudioItem.Where), 170);
        Col("Id", nameof(AudioItem.Id), 96);
    }

    private sealed class StagedMark(GameWorkspaceView v) : Avalonia.Data.Converters.IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) =>
            value is AudioItem i && v._project.Staged.ContainsKey(i.Key) ? "●" : "";
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) => null;
    }

    // ---- opening ---------------------------------------------------------------------------------

    /// <summary>Open a game folder with its profile's module. False, and nothing changed, on failure.</summary>
    public async Task<bool> OpenAsync(GameProfile profile, string folder)
    {
        var ws = AudioWorkspace.Open(profile, folder);
        var ok = await _w.Working($"Reading {profile.Name}", () => { ws.Load(m => Dispatcher.UIThread.Post(() => _w.Status.Text = m)); return true; });
        if (!ok) return false;
        Stop();
        _ws = ws;
        _project = FolderProject.Load(FolderProject.AutoPath(AudioWorkspace.KeyFor(profile, ws.Root))) is { } p && SameFolder(p.Folder, ws.Root) ? p : new FolderProject();
        _project.Game = AudioWorkspace.KeyFor(profile, ws.Root);
        _project.Folder = ws.Root;
        var gone = _project.Staged.Keys.Where(k => _ws.Find(k) is null).ToList();
        foreach (var k in gone) _project.Staged.Remove(k);

        _title.Text = ws.Root;
        ToolTip.SetTip(_title, ws.Root);
        _support.Text = $"{profile.EngineLabel}  ·  {profile.SupportLabel}";
        _support.Foreground = profile.Support switch
        {
            SupportLevel.Full => Palette.TagGreen,
            SupportLevel.Supported => Palette.Accent,
            _ => Palette.Muted,
        };
        ToolTip.SetTip(_support, profile.Summary + "\n\nCan: " + string.Join(", ", profile.CapabilityNames()) +
                                 (profile.Support == SupportLevel.Experimental ? "\n\nExperimental: built mods have not been tested in this game." : ""));
        _filter.Text = "";
        _bankFind.Text = "";
        ShowBanks();
        ApplyFilter();
        ShowDetails();
        ShowStaged();
        var note = ws.Notes.Count > 0 ? "  " + ws.Notes[0] : "";
        _w.Say($"{profile.Name}: {ws.Items.Count:N0} sounds in {ws.Containers.Count(c => c.Count > 0)} banks." +
               (gone.Count > 0 ? $" {gone.Count} staged sound(s) are no longer in this folder and were unstaged." : "") + note);
        return true;
    }

    private static bool SameFolder(string a, string b) =>
        !string.IsNullOrEmpty(a) && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private sealed record BankEntry(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    private void ShowBanks()
    {
        if (_ws is null) return;
        var q = _bankFind.Text?.Trim() ?? "";
        var keep = (_banks.SelectedItem as BankEntry)?.Path;
        var list = new List<BankEntry> { new("", $"All sounds   {_ws.Items.Count:N0}") };
        list.AddRange(_ws.Containers
            .Where(c => q.Length == 0 || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Path.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(c => new BankEntry(c.Path, c.Count > 0 ? $"{c.Path}   {c.Count:N0}" : $"{c.Path}   ({c.Note})")));
        _banks.ItemsSource = list;
        _banks.SelectedItem = list.FirstOrDefault(b => b.Path == keep) ?? list[0];
    }

    private void ApplyFilter()
    {
        if (_ws is null) return;
        var bank = (_banks.SelectedItem as BankEntry)?.Path ?? "";
        var terms = SoundFilter.Parse(_filter.Text ?? "");
        var rows = _ws.In(bank).Where(i => Matches(i, terms)).ToList();
        _grid.ItemsSource = rows;
        var staged = _project.Staged.Count;
        _counts.Text = $"{rows.Count:N0} sounds" + (staged > 0 ? $"   ·   {staged} staged" : "");
        _counts.Foreground = staged > 0 ? Palette.TagGreen : Palette.Muted;
    }

    private static bool Matches(AudioItem i, IReadOnlyList<SoundFilter.Term> terms)
    {
        foreach (var t in terms)
        {
            var hit = i.Name.Contains(t.Text, StringComparison.OrdinalIgnoreCase) || i.Id.Contains(t.Text, StringComparison.OrdinalIgnoreCase) ||
                      i.Where.Contains(t.Text, StringComparison.OrdinalIgnoreCase) || i.Codec.Contains(t.Text, StringComparison.OrdinalIgnoreCase);
            if (hit == t.Exclude) return false;
        }
        return true;
    }

    private List<AudioItem> Selected => _grid.SelectedItems?.OfType<AudioItem>().ToList() ?? [];
    private AudioItem Current => _grid.SelectedItem as AudioItem;

    // ---- the right-hand panel --------------------------------------------------------------------

    private static TextBlock Line(string text, IBrush ink = null, double size = 13, bool wrap = true) =>
        new() { Text = text, Foreground = ink ?? Palette.Fg, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };

    private void ShowDetails()
    {
        _details.Children.Clear();
        var sel = Selected;
        if (_ws is null) return;
        if (sel.Count != 1)
        {
            _details.Children.Add(Line(sel.Count == 0 ? "Nothing selected" : $"{sel.Count} sounds selected", Palette.Muted));
            _details.Children.Add(Line(sel.Count == 0
                ? "Pick a sound to hear it. Drop an audio file on it, or press Replace, to change it."
                : "Unstage and Extract work on all of them.", Palette.Muted, 12));
            foreach (var n in _ws.Notes.Take(4)) _details.Children.Add(Line(n, Palette.Muted, 12));
            return;
        }
        var i = sel[0];
        _details.Children.Add(Line(i.Name, Palette.Fg, 15));
        _details.Children.Add(Line($"{i.Where}   ·   id {i.Id}", Palette.Muted, 12));
        _details.Children.Add(Line($"{i.Format}   ·   {i.Length}", Palette.Muted, 12));

        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (_project.Staged.TryGetValue(i.Key, out var file))
        {
            _details.Children.Add(Line("Replaced by " + Path.GetFileName(file), Palette.TagGreen));
            _details.Children.Add(Line(Path.GetDirectoryName(file), Palette.Muted, 11));
            buttons.Children.Add(Tool("▶ Replacement", "Play your file", () => Play(false)));
            buttons.Children.Add(Tool("▶ Original", "Play the game's sound", () => Play(true)));
            buttons.Children.Add(Tool("Unstage", "Remove the replacement", Unstage));
        }
        else
        {
            buttons.Children.Add(Tool("▶ Play", "Play the game's sound", () => Play(true)));
            if (i.CannotReplace is null) buttons.Children.Add(Tool("Replace…", "Choose a file for this sound", () => _ = ReplaceAsync()));
        }
        _details.Children.Add(buttons);
        if (i.CannotReplace is not null) _details.Children.Add(Line("Cannot be replaced: " + i.CannotReplace, Palette.TagRed, 12));
        if (_ws.Profile.Engine == AudioEngine.Fmod)
            _details.Children.Add(Line("A rebuilt FMOD bank stores its sounds as 16-bit PCM, because FMOD's Vorbis cannot be written here. It plays the same and is larger.", Palette.Muted, 11));
    }

    private void ShowStaged()
    {
        _staged.Children.Clear();
        if (_project.Staged.Count == 0)
        {
            _staged.Children.Add(Line("Nothing staged yet.", Palette.Muted, 12));
            return;
        }
        foreach (var (key, file) in _project.Staged.OrderBy(kv => kv.Key))
        {
            var item = _ws?.Find(key);
            var row = new DockPanel { Margin = new Thickness(0, 1) };
            var x = new Button { Content = "✕", Padding = new Thickness(6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Palette.Muted };
            ToolTip.SetTip(x, "Unstage");
            x.Click += (_, _) => { _project.Staged.Remove(key); Changed(); };
            DockPanel.SetDock(x, Dock.Right);
            row.Children.Add(x);
            var text = new TextBlock { Text = $"{item?.Name ?? key}  ←  {Path.GetFileName(file)}", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            ToolTip.SetTip(text, file);
            row.Children.Add(text);
            row.PointerPressed += (_, e) =>
            {
                if (item is null || e.ClickCount < 1) return;
                _banks.SelectedIndex = 0;
                _filter.Text = "";
                _grid.SelectedItem = item;
                _grid.ScrollIntoView(item, null);
            };
            _staged.Children.Add(row);
        }
    }

    private void Changed()
    {
        try { _project.Save(FolderProject.AutoPath(_project.Game)); } catch (Exception ex) { _w.Say("could not save staging: " + ex.Message); }
        var keep = Selected;
        ApplyFilter();
        foreach (var k in keep) _grid.SelectedItems.Add(k);
        ShowDetails();
        ShowStaged();
    }

    // ---- listening -------------------------------------------------------------------------------

    private void Play(bool original)
    {
        var i = Current;
        if (i is null || _ws is null) return;
        _preview.VgmstreamPath = _w.Config.VgmstreamPath;
        if (!original && _project.Staged.TryGetValue(i.Key, out var file))
        {
            _ = PlayFileAsync(file, MainWindow.PlayKind.Replacement, Path.GetFileName(file));
            return;
        }
        _ = PlayOriginalAsync(i);
    }

    private async Task PlayOriginalAsync(AudioItem i)
    {
        var wav = await _w.Working($"Decoding {i.Name}", () => _ws.OriginalWav(i));
        if (wav is null) return;
        await PlayFileAsync(wav, MainWindow.PlayKind.Original, i.Name);
    }

    private async Task PlayFileAsync(string file, MainWindow.PlayKind kind, string label)
    {
        var wav = file;
        if (!file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            wav = await _w.Working("Decoding " + Path.GetFileName(file), () =>
            {
                var pcm = AudioDecode.ToPcm(file);
                var path = Path.Combine(Path.GetTempPath(), "SoundSource", "replacement-" + Guid.NewGuid().ToString("N")[..8] + ".wav");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, WavBytes(pcm));
                return path;
            });
            if (wav is null) return;
        }
        try
        {
            _preview.Stop();
            _preview.Play(wav);
            _w.ShowNowPlaying(kind, label);
        }
        catch (Exception ex) { _w.Say("playback failed: " + ex.Message); }
    }

    internal void Stop()
    {
        _preview.Stop();
        _w.ClearNowPlaying();
    }

    private static byte[] WavBytes(SoundSource.Core.WwiseWem.WavData d)
    {
        var ms = new MemoryStream();
        var b = new BinaryWriter(ms);
        b.Write("RIFF"u8); b.Write(36 + d.Pcm.Length); b.Write("WAVE"u8); b.Write("fmt "u8); b.Write(16); b.Write((short)1);
        b.Write(d.Channels); b.Write(d.SampleRate); b.Write(d.SampleRate * d.Channels * 2); b.Write((short)(d.Channels * 2)); b.Write((short)16);
        b.Write("data"u8); b.Write(d.Pcm.Length); b.Write(d.Pcm);
        return ms.ToArray();
    }

    // ---- replacing -------------------------------------------------------------------------------

    private async Task ReplaceAsync()
    {
        var i = Current;
        if (i is null) { _w.Say("Select a sound first."); return; }
        if (i.CannotReplace is not null) { _w.Say($"{i.Name} cannot be replaced: {i.CannotReplace}"); return; }
        var files = await _w.PickFiles($"Replacement for {i.Name}", "Audio", AudioDecode.Extensions.Select(e => "*" + e).ToArray());
        if (files is not { Count: > 0 }) return;
        Stage([(i, files[0])]);
    }

    internal void Stage(IEnumerable<(AudioItem Item, string File)> pairs)
    {
        var list = pairs.ToList();
        var refused = list.Where(p => p.Item.CannotReplace is not null).ToList();
        foreach (var (item, file) in list.Except(refused)) _project.Staged[item.Key] = file;
        Changed();
        var done = list.Count - refused.Count;
        _w.Say(done == 1 && refused.Count == 0
            ? $"Staged {Path.GetFileName(list[0].File)} for {list[0].Item.Name}. Press Play to hear it, Build mod when ready."
            : $"Staged {done} replacement(s)." + (refused.Count > 0 ? $" {refused.Count} refused: {refused[0].Item.CannotReplace}" : ""));
    }

    private void Unstage()
    {
        var keys = Selected.Select(i => i.Key).Where(_project.Staged.ContainsKey).ToList();
        if (keys.Count == 0) { _w.Say("None of the selected sounds is staged."); return; }
        foreach (var k in keys) _project.Staged.Remove(k);
        Changed();
        _w.Say($"Unstaged {keys.Count}.");
    }

    /// <summary>
    /// Files dropped on the view. One file on a sound replaces that sound; otherwise each file
    /// finds its sound by name: the sound's name or id, or "{id}-anything" like the Rivals naming.
    /// </summary>
    internal void Drop(IReadOnlyList<string> paths, Point? at)
    {
        if (_ws is null) return;
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories) : [p])
                         .Where(AudioDecode.CanDecode).ToList();
        if (files.Count == 0) { _w.Say("Nothing in that drop is an audio file this can read."); return; }

        var over = at is { } pt ? RowAt(pt) : null;
        if (files.Count == 1 && over is not null) { Stage([(over, files[0])]); return; }

        var byName = _ws.Items.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var byId = _ws.Items.GroupBy(i => i.Id.TrimStart('#'), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var scope = (_banks.SelectedItem as BankEntry)?.Path ?? "";
        var pairs = new List<(AudioItem, string)>();
        var unmatched = 0;
        foreach (var f in files)
        {
            var stem = Path.GetFileNameWithoutExtension(f);
            var id = stem.Split('-', 2)[0].Trim();
            var hits = byName.GetValueOrDefault(stem) ?? byName.GetValueOrDefault(Path.GetFileName(stem)) ?? byId.GetValueOrDefault(id);
            if (hits is { Count: > 1 } && scope.Length > 0) hits = hits.Where(h => h.Container == scope).ToList();
            if (hits is { Count: > 0 }) pairs.AddRange(hits.Select(h => (h, f)));
            else unmatched++;
        }
        if (pairs.Count == 0)
        {
            _w.Say($"None of the {files.Count} file(s) matched a sound. Drop one file onto a sound, or name files after the sound (its name or id).");
            return;
        }
        Stage(pairs);
        if (unmatched > 0) _w.Say(_w.Status.Text + $"  {unmatched} file(s) matched no sound.");
    }

    private AudioItem RowAt(Point windowPoint)
    {
        var local = _w.TranslatePoint(windowPoint, _grid);
        if (local is null || !new Rect(_grid.Bounds.Size).Contains(local.Value)) return null;
        var hit = _grid.InputHitTest(local.Value) as Visual;
        while (hit is not null && hit is not DataGridRow) hit = hit.GetVisualParent();
        return (hit as DataGridRow)?.DataContext as AudioItem;
    }

    // ---- extract, build, install -----------------------------------------------------------------

    private async Task ExtractAsync()
    {
        var sel = Selected;
        if (sel.Count == 0) { _w.Say("Select the sounds to extract."); return; }
        var dir = await _w.PickFolder("Extract to");
        if (dir is null) return;
        var n = await _w.Working($"Extracting {sel.Count} sound(s)", () =>
        {
            var count = 0;
            foreach (var i in sel)
            {
                var safe = string.Concat(i.Name.Split(Path.GetInvalidFileNameChars())).Replace('\\', '_');
                File.Copy(_ws.OriginalWav(i), Path.Combine(dir, $"{i.Id.TrimStart('#')}-{safe}.wav"), overwrite: true);
                count++;
            }
            return count;
        });
        if (n > 0) _w.Say($"Extracted {n} sound(s) to {dir}. The names start with the id, so dropping an edited copy back finds its sound.");
    }

    private async Task BuildAsync(bool install)
    {
        if (_ws is null) return;
        if (_project.Staged.Count == 0) { _w.Say("Nothing is staged. Drop audio files on sounds, or use Replace, first."); return; }
        var missing = _project.Staged.Where(kv => !File.Exists(kv.Value)).ToList();
        if (missing.Count > 0)
        {
            if (!await _w.Ask("Staged files are missing", $"{missing.Count} staged file(s) no longer exist, starting with {missing[0].Value}.\n\nUnstage them and build the rest?", "Unstage and build"))
                return;
            foreach (var m in missing) _project.Staged.Remove(m.Key);
            Changed();
        }

        var outDir = _project.LastOutput;
        if (string.IsNullOrEmpty(outDir) || install)
            outDir = install ? Path.Combine(Settings.AppDataDir, "builds", _ws.GameKey) : await _w.PickFolder("Build into");
        if (outDir is null) return;
        if (install)
        {
            var exp = _ws.Profile.Support == SupportLevel.Experimental ? "\n\nThis game's support is experimental: built mods have not been tested in it." : "";
            if (!await _w.Ask("Install into the game",
                    $"Copy the rebuilt files into\n{_ws.Root}\n\nThe shipped copies are kept in {FolderInstall.BackupDir(_ws.GameKey)} the first time, and Restore originals puts them back. " +
                    "A game update or a file check in the launcher can also undo the install." + exp, "Install"))
                return;
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { }
        }

        var staged = new Dictionary<string, string>(_project.Staged);
        var result = await _w.Working($"Building {staged.Count} replacement(s)", () =>
            _ws.Build(staged, outDir, m => Dispatcher.UIThread.Post(() => _w.Status.Text = m)));
        if (result is null) return;
        if (!install) { _project.LastOutput = outDir; Changed(); }

        if (install && result.Written.Count > 0)
        {
            var copied = await _w.Working("Installing", () => FolderInstall.Install(_ws.GameKey, outDir, _ws.Root));
            if (copied is null) return;
            _w.Say($"{result.Summary} Installed {copied.Count} file(s) into the game. Restore originals undoes it.");
        }
        else
            _w.Say($"{result.Summary} Output: {outDir}" + (result.Notes.Count > 0 ? "   " + string.Join("  ", result.Notes.Take(2)) : ""));
        if (result.Failed > 0)
            await _w.Tell("Some sounds were not built", string.Join("\n", result.Notes));
    }

    private async Task RestoreAsync()
    {
        if (_ws is null) return;
        var n = FolderInstall.BackedUp(_ws.GameKey);
        if (n == 0) { _w.Say("Nothing to restore: no install has replaced a game file yet."); return; }
        if (!await _w.Ask("Restore originals", $"Copy {n} backed-up file(s) back into\n{_ws.Root}?", "Restore")) return;
        var done = await _w.Working("Restoring", () => FolderInstall.Restore(_ws.GameKey, _ws.Root));
        if (done is not null) _w.Say($"Restored {done.Count} original file(s).");
    }

    // ---- keys -------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        var typing = e.Source is TextBox;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control) { _filter.Focus(); _filter.SelectAll(); e.Handled = true; return; }
        if (e.Key == Key.Escape) { if (typing && sender is not null && e.Source == _filter) _filter.Text = ""; Stop(); return; }
        if (typing) return;
        if (e.Key == Key.Space) { Play(original: e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
        else if (e.Key is Key.Delete or Key.Back) { Unstage(); e.Handled = true; }
    }

    // ---- for the self-test -----------------------------------------------------------------------

    internal void SelectBank(string path) => _banks.SelectedItem = (_banks.ItemsSource as IEnumerable<BankEntry>)?.FirstOrDefault(b => b.Path == path);
    internal void SetFilter(string text) => _filter.Text = text;
    internal void Select(AudioItem item) { _grid.SelectedItems.Clear(); _grid.SelectedItem = item; ShowDetails(); }
    internal string DetailsText => string.Join("\n", _details.Children.OfType<TextBlock>().Select(t => t.Text));
    internal void ForgetStaging() { _project.Staged.Clear(); ApplyFilter(); ShowStaged(); }
}
