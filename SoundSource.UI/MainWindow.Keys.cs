using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SoundSource.UI;

/// <summary>
/// Getting around the window without reaching for the mouse every time, and the small
/// conveniences around the list, the tree and the staged pane.
///
/// Nothing here is a new way of doing anything: every shortcut and menu item calls the
/// same method its button or right-click item already calls, so a shortcut cannot drift
/// from what the button does. What is new is reach: playing the selected sound is Space
/// rather than a trip to the toolbar, the tree can be searched, a staged file can be
/// heard and found again from the pane, and the status line keeps what it said.
/// </summary>
public partial class MainWindow
{
    private void HookUsability()
    {
        HookShortcuts();
        HookFilterBox();
        HookTreeFind();
        HookPendingMenu();
        HookStatusHistory();
    }

    /// <summary>The shortcuts, as F1 lists them. One table, so the list cannot go stale.</summary>
    private static readonly (string Keys, string What)[] Shortcuts =
    [
        ("Space",            "play the selected sound (in the list)"),
        ("Shift+Space",      "play the game's original, ignoring what is staged"),
        ("Esc",              "stop playback and autoplay; in a search box, clear it"),
        ("Ctrl+F",           "filter the list"),
        ("Ctrl+Shift+F",     "find a hero, skin or .bnk in the tree"),
        ("Enter / F3",       "in the tree finder: next match (Shift for the previous)"),
        ("Ctrl+Shift+C",     "copy the selected media id(s)"),
        ("Ctrl+M",           "mute or unmute the selection"),
        ("Ctrl+P",           "autoplay from the selection"),
        ("Delete",           "in the staged pane: unstage the picked files"),
        ("Space / dbl-click","in the staged pane: play the staged file"),
        ("Ctrl+S",           "save the project"),
        ("F1",               "this list"),
    ];

    // ---- keys ---------------------------------------------------------------

    private void HookShortcuts()
    {
        // Tunnel, so the window sees a key before the control with focus can swallow it --
        // but every handler below steps aside while someone is typing into a box or a cell.
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Grid_.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
        PendingGrid.AddHandler(KeyDownEvent, OnPendingKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Whether the key is going into a text box: the filter, a finder, or a Notes cell being edited.</summary>
    private static bool Typing(KeyEventArgs e) =>
        e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<TextBox>() is not null;

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        switch (e.Key)
        {
            case Key.F when ctrl && shift:
                TbTreeFind.Focus();
                TbTreeFind.SelectAll();
                e.Handled = true;
                return;
            case Key.F when ctrl:
                TbFilter.Focus();
                TbFilter.SelectAll();
                e.Handled = true;
                return;
            case Key.F3:
                TreeFindStep(shift ? -1 : 1);
                e.Handled = true;
                return;
            case Key.F1:
                _ = Tell("Keyboard shortcuts",
                    string.Join(Environment.NewLine, Shortcuts.Select(s => $"{s.Keys,-18}  {s.What}")));
                e.Handled = true;
                return;
            case Key.S when ctrl && !shift:
                // The same as the project button's Save: a first save asks where.
                _ = SaveProjectShortcut();
                e.Handled = true;
                return;
        }

        if (Typing(e)) return;

        switch (e.Key)
        {
            case Key.Escape:
                // Not marked handled: Esc also closes menus and dialogs, and they must still see it.
                if (AutoplayRunning) StopAutoplay("autoplay stopped.");
                else if (_preview.IsPlaying) { _preview.Stop(); Say("stopped."); }
                return;
            case Key.P when ctrl && !shift:
                ToggleAutoplay();
                e.Handled = true;
                return;
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (Typing(e)) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        switch (e.Key)
        {
            case Key.Space when !ctrl:
                if (CurrentRow is not null) PlayRow(CurrentRow, original: shift);
                else Say("select a sound first.");
                e.Handled = true;
                break;
            case Key.C when ctrl && shift:
                _ = CopyIds();
                e.Handled = true;
                break;
            case Key.M when ctrl && !shift:
                ToggleMute();
                e.Handled = true;
                break;
        }
    }

    private void OnPendingKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Delete or Key.Back when e.KeyModifiers == KeyModifiers.None:
                RemovePending();
                e.Handled = true;
                break;
            case Key.Space when e.KeyModifiers == KeyModifiers.None:
                PlayStaged();
                e.Handled = true;
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                SelectStagedInList();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Ctrl+S: save where the project lives, or ask where on a first save.</summary>
    private async Task SaveProjectShortcut()
    {
        await SaveProject(forcePrompt: false);
    }

    // ---- the filter box -----------------------------------------------------

    /// <summary>Waits out a burst of typing on a big list; see <see cref="FilterTextChanged"/>.</summary>
    private DispatcherTimer _filterTimer;

    /// <summary>Rows above which a keystroke waits for the next one before the list is re-filtered.</summary>
    private const int FilterDebounceRows = 3000;

    private void HookFilterBox()
    {
        BtnClearFilter.Click += (_, _) => { TbFilter.Text = ""; TbFilter.Focus(); };
        TbFilter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(TbFilter.Text))
            {
                TbFilter.Text = "";
                e.Handled = true;
            }
            else if (e.Key is Key.Down or Key.Enter && Grid_.ItemsSource is not null)
            {
                // Into the list, on its first row when nothing there is picked yet, so Space plays it.
                if (Grid_.SelectedItem is null && BrowseListed().FirstOrDefault() is { } first)
                    Grid_.SelectedItem = first;
                Grid_.Focus();
                e.Handled = true;
            }
        };
    }

    /// <summary>
    /// The filter, on a keystroke. A bank or a whole hero can be tens of thousands of rows,
    /// and re-listing all of them for every letter of a word made the box lag behind the
    /// typing; there it waits for a pause of a fifth of a second. A small list, and emptying
    /// the box, still answer at once, which is also what the headless test relies on.
    /// </summary>
    private void FilterTextChanged()
    {
        BtnClearFilter.IsVisible = !string.IsNullOrEmpty(TbFilter.Text);
        var big = (_sounds?.Rows.Count ?? 0) > FilterDebounceRows;
        if (!big || string.IsNullOrEmpty(TbFilter.Text))
        {
            _filterTimer?.Stop();
            ApplyFilter();
            return;
        }

        if (_filterTimer is null)
        {
            _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); ApplyFilter(); };
        }
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    // ---- finding something in the tree --------------------------------------

    private List<Node> _treeHits = [];
    private int _treeHitAt = -1;
    private string _treeHitQuery;

    private void HookTreeFind()
    {
        TbTreeFind.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Enter:
                    TreeFindStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                    e.Handled = true;
                    break;
                case Key.Escape when !string.IsNullOrEmpty(TbTreeFind.Text):
                    TbTreeFind.Text = "";
                    e.Handled = true;
                    break;
                case Key.Down:
                    Tree.Focus();
                    e.Handled = true;
                    break;
            }
        };
        // A new word is a new search: TreeFindStep compares the word with the last one and
        // starts again from the first match when it differs. Not reset from TextChanged,
        // which Avalonia may raise after the Enter that should already have used the word.
    }

    /// <summary>Every node whose name, skin id or character id holds the text, top to bottom.</summary>
    internal List<Node> TreeMatches(string query)
    {
        var hits = new List<Node>();
        void Walk(IEnumerable<Node> nodes)
        {
            foreach (var n in nodes ?? [])
            {
                if (Has(n.Label) || Has(n.Bank) || Has(n.Skin?.SkinId) || Has(n.CharId)) hits.Add(n);
                Walk(n.Children);
            }
        }
        bool Has(string s) => !string.IsNullOrEmpty(s) && s.Contains(query, StringComparison.OrdinalIgnoreCase);
        Walk(_roots);
        return hits;
    }

    /// <summary>Select the next (or previous) match in the tree, opening it down to there.</summary>
    internal void TreeFindStep(int direction)
    {
        var q = TbTreeFind.Text?.Trim() ?? "";
        if (q.Length == 0) { Say("type part of a hero, skin or .bnk name in the box above the tree."); return; }
        if (_roots.Count == 0) { Say("load the game first: the tree is empty."); return; }

        if (_treeHitQuery != q)
        {
            _treeHits = TreeMatches(q);
            _treeHitQuery = q;
            _treeHitAt = -1;
        }
        if (_treeHits.Count == 0) { Say($"nothing in the tree matches \"{q}\"."); return; }

        _treeHitAt = _treeHitAt < 0
            ? (direction < 0 ? _treeHits.Count - 1 : 0)
            : (_treeHitAt + direction + _treeHits.Count) % _treeHits.Count;

        var hit = _treeHits[_treeHitAt];
        RevealNode(hit);
        Say($"{hit.Label.Trim()}: match {_treeHitAt + 1} of {_treeHits.Count} for \"{q}\"." +
            (_treeHits.Count > 1 ? " Enter for the next, Shift+Enter for the previous." : ""));
    }

    /// <summary>
    /// Open every node above this one, select it, and scroll it into view.
    ///
    /// The tree's containers are made as a level is opened and laid out, so each level is
    /// asked for its container only after the one above it has been opened and measured.
    /// The node's own flag is set too, which is what a container made later reads.
    /// </summary>
    private void RevealNode(Node node)
    {
        var trail = Trail(_roots, n => ReferenceEquals(n, node));
        if (trail is null) return;

        ItemsControl parent = Tree;
        TreeViewItem item = null;
        foreach (var n in trail)
        {
            n.Expanded = true;
            item = parent.ContainerFromItem(n) as TreeViewItem;
            if (item is null)
            {
                parent.UpdateLayout();
                item = parent.ContainerFromItem(n) as TreeViewItem;
            }
            if (item is null) break;
            item.IsExpanded = true;
            item.UpdateLayout();
            parent = item;
        }

        Tree.SelectedItems.Clear();
        Tree.SelectedItem = node;
        item?.BringIntoView();
    }

    // ---- the staged pane ----------------------------------------------------

    private void HookPendingMenu()
    {
        var menu = new MenuFlyout();
        MenuItem Item(string header, Action run, string hint)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => run();
            ToolTip.SetTip(item, hint);
            menu.Items.Add(item);
            return item;
        }

        Item("Play staged file", PlayStaged,
             "Hear the file you staged, as the build will use it. Space does the same.");
        Item("Select its sound in the list", SelectStagedInList,
             "Find the sound this file replaces in the list and select it. Enter does the same.");
        var reveal = Item("Show in folder", RevealStaged, "Open the folder the staged file is in.");
        menu.Items.Add(new Separator());
        Item("Remove", RemovePending, "Unstage the picked files. Delete does the same; the files on disk are left alone.");
        menu.Opening += (_, _) =>
            reveal.IsEnabled = PendingGrid.SelectedItem is PendingWem p && File.Exists(p.FullPath);

        PendingGrid.ContextFlyout = menu;
        PendingGrid.DoubleTapped += (_, e) =>
        {
            // A double-click on a header is a sort or a resize, not a request to hear anything.
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is not null) return;
            PlayStaged();
        };
    }

    private PendingWem PickedStaged =>
        PendingGrid.SelectedItem as PendingWem;

    /// <summary>The staged file's own audio, decoded and played as it is.</summary>
    private void PlayStaged()
    {
        if (PickedStaged is not { } p) { Say("pick a staged file in the pane first."); return; }

        byte[] data;
        try { data = p.Payload ?? File.ReadAllBytes(p.FullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say($"{p.FileName} could not be read: {ex.Message}");
            return;
        }

        var preview = Preview();
        var wav = preview.Decode(data, p.MediaId, out var err);
        if (wav is null) { Say($"{p.FileName}: {err}"); return; }
        preview.Play(wav, null, out _);
        ShowNowPlaying(PlayKind.Replacement, p.FileName);
        Say($"playing staged {p.FileName} for media {p.MediaId}, {data.Length:N0} B{SilenceNote()}");
    }

    /// <summary>Select the row the picked staged file replaces, saying why when there is none on screen.</summary>
    private void SelectStagedInList()
    {
        if (PickedStaged is not { } p) { Say("pick a staged file in the pane first."); return; }

        var row = BrowseListed().FirstOrDefault(r => r.MediaId == p.MediaId);
        if (row is not null)
        {
            Grid_.SelectedItems?.Clear();
            Grid_.SelectedItem = row;
            Grid_.ScrollIntoView(row, null);
            Say($"{p.MediaId}: {row.Display}.");
            return;
        }

        Say(Sounds?.Rows.Any(r => r.MediaId == p.MediaId) == true
            ? $"{p.MediaId} is in the open .bnk but hidden by the filter box or Settings › Rows."
            : $"{p.MediaId} is not in what the tree has open; it lands in {(string.IsNullOrEmpty(p.Status) ? "a .bnk not read yet" : p.Status)}.");
    }

    /// <summary>The staged file in the desktop's file manager, selected where the platform allows.</summary>
    private void RevealStaged()
    {
        if (PickedStaged is not { } p || !File.Exists(p.FullPath)) { Say("that staged file is no longer on disk."); return; }
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p.FullPath}\"") { UseShellExecute = false });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", ["-R", p.FullPath]);
            else
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(p.FullPath)!) { UseShellExecute = true });
        }
        catch (Exception ex) { Say("could not open the folder: " + ex.Message); }
    }

    // ---- what the status line has said --------------------------------------

    private readonly List<(DateTime At, string Text)> _statusLog = [];
    private const int StatusLogLength = 60;

    /// <summary>Kept by <see cref="Say"/>; one entry per distinct message in a row.</summary>
    private void RememberStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (_statusLog.Count > 0 && _statusLog[^1].Text == message) return;
        _statusLog.Add((DateTime.Now, message));
        if (_statusLog.Count > StatusLogLength) _statusLog.RemoveAt(0);
    }

    /// <summary>The recent messages, newest last, for the tooltip and the copy.</summary>
    internal string StatusHistory(int last = StatusLogLength) =>
        string.Join(Environment.NewLine, _statusLog.TakeLast(last).Select(s => $"{s.At:HH:mm:ss}  {s.Text}"));

    private void HookStatusHistory()
    {
        // The line's own border takes the pointer, so the whole strip answers rather than
        // only the glyphs of whatever it says at the moment.
        if (Status.FindAncestorOfType<Border>() is not { } strip) return;
        strip.Background = Brushes.Transparent;

        strip.PointerEntered += (_, _) =>
            ToolTip.SetTip(strip, _statusLog.Count < 2 ? null
                : "Recent messages (right-click to copy them):" + Environment.NewLine + Environment.NewLine +
                  StatusHistory(15));

        var menu = new MenuFlyout();
        var copyAll = new MenuItem { Header = "Copy recent messages" };
        copyAll.Click += async (_, _) =>
        {
            if (Clipboard is null) { Say("no clipboard on this host."); return; }
            await Clipboard.SetTextAsync(StatusHistory());
            Status.Text = $"copied {_statusLog.Count} message(s).";
        };
        var copyLast = new MenuItem { Header = "Copy this message" };
        copyLast.Click += async (_, _) =>
        {
            if (Clipboard is null) { Say("no clipboard on this host."); return; }
            await Clipboard.SetTextAsync(Status.Text ?? "");
        };
        menu.Items.Add(copyLast);
        menu.Items.Add(copyAll);
        strip.ContextFlyout = menu;
    }

    // ---- what is playing, and whether work is running -----------------------

    /// <summary>Whose audio a preview is: the game's, an opened mod's, or a file you staged.</summary>
    internal enum PlayKind { Original, Mod, Replacement }

    /// <summary>
    /// Say beside the status line what is playing and, above all, WHOSE it is. A staged file
    /// silently wins an ordinary Play, which is right (it is what will ship) and easy to
    /// forget; a coloured "Replacement" against "Game original" makes the comparison
    /// impossible to get backwards. Cleared when the sound ends or is stopped.
    /// </summary>
    internal void ShowNowPlaying(PlayKind kind, string what)
    {
        var (label, ink) = kind switch
        {
            PlayKind.Replacement => ("▶ Your replacement", Palette.TagGreen),
            PlayKind.Mod         => ("▶ Mod's audio", Palette.TagPurple),
            _                    => ("▶ Game original", Palette.Accent),
        };
        NowPlaying.Text = string.IsNullOrWhiteSpace(what) ? label : $"{label}: {Short(what)}";
        NowPlaying.Foreground = ink;
        NowPlaying.IsVisible = true;
        ToolTip.SetTip(NowPlaying, what);
        _nowPlayingSince = DateTime.UtcNow;
        _nowPlayingTimer ??= NewNowPlayingTimer();
        _nowPlayingTimer.Start();

        static string Short(string s) => s.Length <= 48 ? s : s[..45] + "…";
    }

    internal void ClearNowPlaying()
    {
        NowPlaying.IsVisible = false;
        _nowPlayingTimer?.Stop();
    }

    private DispatcherTimer _nowPlayingTimer;
    private DateTime _nowPlayingSince;

    /// <summary>
    /// Watches the output rather than trusting one event: some outputs report the end of a
    /// clip and some (a system player on Linux) only stop being busy. Given a moment's grace
    /// first, because a device can take that long to report that it has started.
    /// </summary>
    private DispatcherTimer NewNowPlayingTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) =>
        {
            if (DateTime.UtcNow - _nowPlayingSince < TimeSpan.FromSeconds(1)) return;
            if (!_preview.IsPlaying && !AutoplayRunning) ClearNowPlaying();
        };
        return t;
    }

    /// <summary>What a row's ordinary Play is about to play, for <see cref="ShowNowPlaying"/>.</summary>
    private static PlayKind KindOf(SoundRow row, bool original) =>
        original ? PlayKind.Original
        : row.ReplacementPath is not null ? PlayKind.Replacement
        : row.ModTag is "MODDED" or "NEW" ? PlayKind.Mod
        : PlayKind.Original;

    private int _busy;

    /// <summary>The bar beside the status line, on for as long as any long work is running.</summary>
    private void BusyChanged(int by)
    {
        _busy = Math.Max(0, _busy + by);
        Busy.IsVisible = _busy > 0;
    }
}
