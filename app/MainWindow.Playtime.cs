using Avalonia.Controls;
using Avalonia.Interactivity;
using System.ComponentModel;

namespace FarmPhantom;

public sealed partial class MainWindow
{
    private readonly HashSet<uint> _selectedPlaytimeAppIds = [];
    private IReadOnlyList<PlaytimeGameChoice> _visiblePlaytimeGames = [];

    private void RefreshPlaytimePage()
    {
        if (!_isUiInitialized)
        {
            return;
        }

        var searchText = PlaytimeSearchTextBox.Text?.Trim();
        var runningIds = _idleManager.Sessions.Select(session => session.AppId).ToHashSet();
        var selectableGames = _playtimeGames
            .Where(game => !_blacklistedAppIds.Contains(game.AppId) && !runningIds.Contains(game.AppId))
            .ToArray();
        _selectedPlaytimeAppIds.IntersectWith(selectableGames.Select(game => game.AppId));

        _visiblePlaytimeGames = selectableGames
            .Where(game => string.IsNullOrEmpty(searchText)
                || game.Name.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                || game.AppId.ToString().Contains(searchText, StringComparison.Ordinal))
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(game => new PlaytimeGameChoice(game, _selectedPlaytimeAppIds.Contains(game.AppId)))
            .ToArray();

        PlaytimeGamesListBox.ItemsSource = _visiblePlaytimeGames;
        UpdatePlaytimeSelectionControls();
        PlaytimeActiveGamesListBox.ItemsSource = _idleManager.Sessions;
        PlaytimeGamesSummaryText.Text = _playtimeGames.Count == 0
            ? LocalizationService.Instance.Translate("playtime.loadPrompt")
            : LocalizationService.Instance.Format("playtime.gamesSummary", _visiblePlaytimeGames.Count);
        PlaytimeActiveSummaryText.Text = LocalizationService.Instance.Format(
            "playtime.activeSummary",
            _idleManager.Count,
            IdleManager.HardLimit);
    }

    private void UpdatePlaytimeSelectionControls()
    {
        var selectedCount = _selectedPlaytimeAppIds.Count;
        PlaytimeSelectionSummaryText.Text =
            LocalizationService.Instance.Format("playtime.selectedCount", selectedCount);
        StartPlaytimeButton.IsEnabled = selectedCount > 0;
        PlaytimeClearSelectionButton.IsEnabled = selectedCount > 0;
        PlaytimeSelectVisibleButton.IsEnabled = _visiblePlaytimeGames.Count > 0;
    }

    private void PlaytimeSearchTextBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshPlaytimePage();

    private void PlaytimeGameCheckBox_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.DataContext is not PlaytimeGameChoice choice)
        {
            return;
        }

        if (checkBox.IsChecked == true)
        {
            _selectedPlaytimeAppIds.Add(choice.Game.AppId);
        }
        else
        {
            _selectedPlaytimeAppIds.Remove(choice.Game.AppId);
        }

        UpdatePlaytimeSelectionControls();
    }

    private void PlaytimeSelectVisibleButton_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var choice in _visiblePlaytimeGames)
        {
            choice.IsSelected = true;
            _selectedPlaytimeAppIds.Add(choice.Game.AppId);
        }

        UpdatePlaytimeSelectionControls();
    }

    private void PlaytimeClearSelectionButton_Click(object? sender, RoutedEventArgs e)
    {
        _selectedPlaytimeAppIds.Clear();
        foreach (var choice in _visiblePlaytimeGames)
        {
            choice.IsSelected = false;
        }

        UpdatePlaytimeSelectionControls();
    }

    private void PlaytimeActiveGamesListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        StopSelectedPlaytimeButton.IsEnabled = PlaytimeActiveGamesListBox.SelectedItems?.Count > 0;
    }

    private void PlaytimeLoadGamesButton_Click(object? sender, RoutedEventArgs e) =>
        LoadBadgeGamesButton_Click(sender, e);

    private void StartPlaytimeButton_Click(object? sender, RoutedEventArgs e)
    {
        var games = _playtimeGames
            .Where(game => _selectedPlaytimeAppIds.Contains(game.AppId))
            .ToArray();
        if (games.Length == 0)
        {
            PlaytimeGamesSummaryText.Text = LocalizationService.Instance.Translate("playtime.selectGames");
            return;
        }

        foreach (var game in games)
        {
            if (StartIdle(game.AppId, game.Name, runUntilStopped: true))
            {
                _selectedPlaytimeAppIds.Remove(game.AppId);
            }
        }

        RefreshPlaytimePage();
    }

    private void StopSelectedPlaytimeButton_Click(object? sender, RoutedEventArgs e)
    {
        var sessions = PlaytimeActiveGamesListBox.SelectedItems?.OfType<IdleSession>().ToArray() ?? [];
        if (sessions.Length == 0)
        {
            return;
        }

        foreach (var session in sessions)
        {
            if (_queueRunning && _queueSessionAppIds.Contains(session.AppId))
            {
                _finishedThisRun.Add(session.AppId);
            }

            _idleManager.Stop(session.AppId);
        }

        StopSelectedPlaytimeButton.IsEnabled = false;
    }
}

public sealed class PlaytimeGameChoice : INotifyPropertyChanged
{
    private bool _isSelected;

    public PlaytimeGameChoice(SteamGame game, bool isSelected)
    {
        Game = game;
        _isSelected = isSelected;
    }

    public SteamGame Game { get; }
    public string Name => Game.Name;
    public uint AppId => Game.AppId;
    public string HeaderUrl => Game.HeaderUrl;
    public string HeaderFallbackUrl => Game.HeaderFallbackUrl;
    public bool IsInstalled => Game.IsInstalled;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
