using Avalonia.Controls;
using SoundSource.Games;

namespace SoundSource.UI;

/// <summary>
/// One window for every game. Marvel Rivals keeps the full workspace this window was built for;
/// any other game swaps the area under the top bar for a <see cref="GameWorkspaceView"/>, and
/// switching back puts the Rivals workspace back exactly as it was left -- nothing is unloaded.
/// </summary>
public partial class MainWindow
{
    private GameWorkspaceView _gameView;

    /// <summary>The game whose workspace is showing.</summary>
    public GameProfile ActiveGame => _gameView is { IsVisible: true } v && GameHost.IsVisible ? v.Profile : GameRegistry.Default;

    internal GameWorkspaceView GameView => _gameView;

    private void HookGames()
    {
        BtnGame.Click += async (_, _) => await PickGameAsync();
    }

    public async Task PickGameAsync()
    {
        var picker = new GamePickerWindow(Config, ActiveGame.Id);
        await picker.ShowDialog(this);
        if (picker.Result is not { } r) return;
        if (r.Profile.IsMarvelRivals) ShowRivals();
        else await OpenGameAsync(r.Profile, r.Folder);
    }

    /// <summary>Open a folder-based game. The Rivals workspace stays loaded behind it.</summary>
    public async Task<bool> OpenGameAsync(GameProfile profile, string folder)
    {
        _gameView ??= new GameWorkspaceView(this);
        if (!await _gameView.OpenAsync(profile, folder)) return false;
        GameHost.Content = _gameView;
        GameHost.IsVisible = true;
        _gameView.IsVisible = true;
        Tabs.IsVisible = false;
        ToolbarRow.IsVisible = false;
        Body.IsVisible = false;
        BtnGame.Content = profile.Name + " ▾";
        Title = $"SoundSource — {profile.Name}";
        Config.ActiveGame = profile.Id;
        Config.GameFolders[profile.Id] = folder;
        SaveSettingsQuietly();
        return true;
    }

    public void ShowRivals()
    {
        _gameView?.Stop();
        GameHost.IsVisible = false;
        Tabs.IsVisible = true;
        ToolbarRow.IsVisible = true;
        Body.IsVisible = true;
        BtnGame.Content = GameRegistry.Default.Name + " ▾";
        Title = _project is null ? "SoundSource" : $"SoundSource — {_project.Title}";
        Config.ActiveGame = "";
        SaveSettingsQuietly();
    }

    private void SaveSettingsQuietly()
    {
        if (!RemembersLayout) return;
        try { Config.Save(); } catch { }
    }

    /// <summary>On launch: reopen the game the window was closed on, when that was not Rivals.</summary>
    private bool ReopenLastGame()
    {
        if (!RemembersLayout || string.IsNullOrEmpty(Config.ActiveGame)) return false;
        var p = GameRegistry.Find(Config.ActiveGame);
        if (p is null || p.IsMarvelRivals) return false;
        var folder = Config.GameFolders.GetValueOrDefault(p.Id) ?? p.DetectInstall();
        if (folder is null || !Directory.Exists(folder)) return false;
        _ = OpenGameAsync(p, folder);
        return true;
    }

    /// <summary>A drop while another game is showing belongs to that game's view.</summary>
    private bool DropIntoGame(IReadOnlyList<string> paths, Avalonia.Point at)
    {
        if (_gameView is null || !GameHost.IsVisible) return false;
        _gameView.Drop(paths, at);
        return true;
    }
}
