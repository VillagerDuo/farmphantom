using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FarmPhantom;

public sealed partial class MainWindow
{
    private readonly HashSet<uint> _selectedPlaytimeAppIds = [];
    private IReadOnlyList<SteamGame> _visiblePlaytimeGames = [];
    private bool _restoringPlaytimeSelection;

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
            .ToArray();

        RestorePlaytimeSelection();
        PlaytimeActiveGamesListBox.ItemsSource = _idleManager.Sessions;
        PlaytimeGamesSummaryText.Text = _playtimeGames.Count == 0
            ? LocalizationService.Instance.Translate("playtime.loadPrompt")
            : LocalizationService.Instance.Format("playtime.gamesSummary", _visiblePlaytimeGames.Count);
        PlaytimeActiveSummaryText.Text = LocalizationService.Instance.Format(
            "playtime.activeSummary",
            _idleManager.Count,
            IdleManager.HardLimit);
    }

    private void RestorePlaytimeSelection()
    {
        _restoringPlaytimeSelection = true;
        try
        {
            PlaytimeGamesListBox.ItemsSource = _visiblePlaytimeGames;
            PlaytimeGamesListBox.SelectedItems?.Clear();
            foreach (var game in _visiblePlaytimeGames.Where(game => _selectedPlaytimeAppIds.Contains(game.AppId)))
            {
                PlaytimeGamesListBox.SelectedItems?.Add(game);
            }
        }
        finally
        {
            _restoringPlaytimeSelection = false;
        }

        UpdatePlaytimeSelectionControls();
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

    private void PlaytimeGamesListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_restoringPlaytimeSelection)
        {
            return;
        }

        foreach (var game in e.RemovedItems.OfType<SteamGame>())
        {
            _selectedPlaytimeAppIds.Remove(game.AppId);
        }

        foreach (var game in e.AddedItems.OfType<SteamGame>())
        {
            _selectedPlaytimeAppIds.Add(game.AppId);
        }

        UpdatePlaytimeSelectionControls();
    }

    private void PlaytimeSelectVisibleButton_Click(object? sender, RoutedEventArgs e)
    {
        _selectedPlaytimeAppIds.UnionWith(_visiblePlaytimeGames.Select(game => game.AppId));
        RestorePlaytimeSelection();
    }

    private void PlaytimeClearSelectionButton_Click(object? sender, RoutedEventArgs e)
    {
        _selectedPlaytimeAppIds.Clear();
        RestorePlaytimeSelection();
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
