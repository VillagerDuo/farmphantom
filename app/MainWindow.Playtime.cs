using Avalonia.Controls;
using Avalonia.Interactivity;

namespace FarmPhantom;

public sealed partial class MainWindow
{
    private void RefreshPlaytimePage()
    {
        if (!_isUiInitialized)
        {
            return;
        }

        var searchText = PlaytimeSearchTextBox.Text?.Trim();
        var runningIds = _idleManager.Sessions.Select(session => session.AppId).ToHashSet();
        var games = _playtimeGames
            .Where(game => !_blacklistedAppIds.Contains(game.AppId) && !runningIds.Contains(game.AppId))
            .Where(game => string.IsNullOrEmpty(searchText)
                || game.Name.Contains(searchText, StringComparison.CurrentCultureIgnoreCase)
                || game.AppId.ToString().Contains(searchText, StringComparison.Ordinal))
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        PlaytimeGamesListBox.ItemsSource = games;
        PlaytimeActiveGamesListBox.ItemsSource = _idleManager.Sessions;
        PlaytimeGamesSummaryText.Text = _playtimeGames.Count == 0
            ? LocalizationService.Instance.Translate("playtime.loadPrompt")
            : LocalizationService.Instance.Format("playtime.gamesSummary", games.Length);
        PlaytimeActiveSummaryText.Text = LocalizationService.Instance.Format(
            "playtime.activeSummary",
            _idleManager.Count,
            IdleManager.HardLimit);
        StartPlaytimeButton.IsEnabled = false;
    }

    private void PlaytimeSearchTextBox_TextChanged(object? sender, TextChangedEventArgs e) =>
        RefreshPlaytimePage();

    private void PlaytimeGamesListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        StartPlaytimeButton.IsEnabled = PlaytimeGamesListBox.SelectedItems?.Count > 0;
    }

    private void PlaytimeActiveGamesListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        StopSelectedPlaytimeButton.IsEnabled = PlaytimeActiveGamesListBox.SelectedItems?.Count > 0;
    }

    private void PlaytimeLoadGamesButton_Click(object? sender, RoutedEventArgs e) =>
        LoadBadgeGamesButton_Click(sender, e);

    private void StartPlaytimeButton_Click(object? sender, RoutedEventArgs e)
    {
        var games = PlaytimeGamesListBox.SelectedItems?.OfType<SteamGame>().ToArray() ?? [];
        if (games.Length == 0)
        {
            PlaytimeGamesSummaryText.Text = LocalizationService.Instance.Translate("playtime.selectGames");
            return;
        }

        foreach (var game in games)
        {
            StartIdle(game.AppId, game.Name, runUntilStopped: true);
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
            _idleManager.Stop(session.AppId);
        }

        StopSelectedPlaytimeButton.IsEnabled = false;
    }
}
