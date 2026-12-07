using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Net.Http;

namespace FarmPhantom;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _badgeGamesCancellation;

    /// <summary>steamLoginSecure çerezinin başındaki 17 haneli SteamID64'ü çıkarır.</summary>
    private static bool TryExtractSteamId(string? loginSecure, out string steamId)
    {
        steamId = string.Empty;
        var text = (loginSecure ?? string.Empty).Trim().Trim('"');
        const string prefix = "steamLoginSecure=";
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            text = text[prefix.Length..];
        }

        var end = text.IndexOf("%7C%7C", StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            end = text.IndexOf("||", StringComparison.Ordinal);
        }

        if (end != 17 || !text[..17].All(char.IsAsciiDigit))
        {
            return false;
        }

        steamId = text[..17];
        return true;
    }

    private async void LoadBadgeGamesButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!TryGetSession(out var session, out var sessionError))
        {
            IdleStatus.Text = sessionError;
            return;
        }

        _badgeGamesCancellation?.Cancel();
        _badgeGamesCancellation?.Dispose();
        _badgeGamesCancellation = new CancellationTokenSource();
        var ct = _badgeGamesCancellation.Token;

        LoadBadgeGamesButton.IsEnabled = false;
        PlaytimeLoadGamesButton.IsEnabled = false;
        IdleStatus.Text = LocalizationService.Instance.Translate("badges.loading");

        try
        {
            string? installScanNote = null;
            IReadOnlyList<SteamGame> installedGames = [];
            _installedAppIds.Clear();
            try
            {
                installedGames = SteamLibraryScanner.FindInstalledGames();
                _installedAppIds.UnionWith(installedGames.Select(game => game.AppId));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                installScanNote = LocalizationService.Instance.Translate("playtime.installedScanFailed");
            }

            SteamOwnedGamesResult? accountGames = null;
            string? accountGamesError = null;
            try
            {
                IdleStatus.Text = LocalizationService.Instance.Translate("playtime.loadingOwnedGames");
                accountGames = await _steamOwnedGameClient.GetOwnedGamesAsync(session, ct);
            }
            catch (InvalidDataException ex)
            {
                accountGamesError = ex.Message;
            }
            catch (HttpRequestException ex)
            {
                accountGamesError = ex.Message;
            }
            catch (System.Text.Json.JsonException ex)
            {
                accountGamesError = ex.Message;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                IdleStatus.Text = LocalizationService.Instance.Translate("badges.cancelled");
                return;
            }
            catch (OperationCanceledException)
            {
                accountGamesError = LocalizationService.Instance.Translate("common.steamTimeout");
            }

            IReadOnlyList<BadgeGame> badgeGames = [];
            string? badgeGamesError = null;
            try
            {
                badgeGames = await _badgeClient.GetBadgeGamesAsync(
                    session,
                    page => IdleStatus.Text = LocalizationService.Instance.Format("badges.pageLoading", page),
                    ct);
            }
            catch (InvalidDataException ex)
            {
                badgeGamesError = ex.Message;
            }
            catch (HttpRequestException ex)
            {
                badgeGamesError = ex.Message;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                IdleStatus.Text = LocalizationService.Instance.Translate("badges.cancelled");
                return;
            }
            catch (OperationCanceledException)
            {
                badgeGamesError = LocalizationService.Instance.Translate("common.steamTimeout");
            }

            _blacklistedAppIds.UnionWith(LoadBlacklistSafely());
            if (badgeGamesError is null)
            {
                _ownedGames = badgeGames
                    .Select(game => new SteamGame(
                        game.AppId,
                        game.Name,
                        _blacklistedAppIds.Contains(game.AppId),
                        _installedAppIds.Contains(game.AppId),
                        game.Remaining))
                    .ToArray();
            }

            var playtimeSource = accountGames?.Games ?? _playtimeGames;
            _playtimeGames = MergePlaytimeGames(playtimeSource, installedGames, _ownedGames);

            GameSortComboBox.SelectedIndex = 4;
            RefreshGamesDisplay();
            RefreshPlaytimePage();
            UpdateSteamStatus();

            var withCards = badgeGames.Count(game => game.Remaining is > 0);
            var remainingTotal = badgeGames.Sum(game => game.Remaining ?? 0);
            var statusMessages = new List<string>();
            if (accountGames is not null)
            {
                statusMessages.Add(LocalizationService.Instance.Format("playtime.ownedGamesLoaded", accountGames.Games.Count));
                var mergedNames = _playtimeGames.ToDictionary(game => game.AppId, game => game.Name);
                var unnamedGames = accountGames.Games.Count(game =>
                    mergedNames.TryGetValue(game.AppId, out var name) && name == $"Steam App {game.AppId}");
                if (unnamedGames > 0)
                {
                    statusMessages.Add(LocalizationService.Instance.Format("playtime.unnamedGames", unnamedGames));
                }
            }

            if (accountGamesError is not null)
            {
                statusMessages.Add(LocalizationService.Instance.Format("playtime.ownedGamesLoadFailed", accountGamesError));
            }

            if (badgeGamesError is null)
            {
                statusMessages.Add(LocalizationService.Instance.Format("badges.summary", badgeGames.Count, withCards, remainingTotal));
            }
            else
            {
                statusMessages.Add(LocalizationService.Instance.Format("badges.fetchFailed", badgeGamesError));
            }

            if (installScanNote is not null)
            {
                statusMessages.Add(installScanNote);
            }

            IdleStatus.Text = string.Join(" ", statusMessages);

            if (badgeGamesError is null && AutoQueueCheckBox.IsChecked == true)
            {
                var queuedCount = QueueGamesWithRemainingCards(removeFinished: true, out var removedCount, out _);
                var removedText = removedCount > 0 ? $", {removedCount} bitmiş oyun sıradan çıkarıldı" : string.Empty;
                IdleStatus.Text += $" {queuedCount} oyun sıraya eklendi{removedText}.";

                if (!_queueRunning && _idleQueue.Count > 0)
                {
                    _finishedThisRun.Clear();
                    _queueRunning = true;
                    FillSlots();
                }
            }
        }
        finally
        {
            LoadBadgeGamesButton.IsEnabled = true;
            PlaytimeLoadGamesButton.IsEnabled = true;
        }
    }

    private IReadOnlyList<SteamGame> MergePlaytimeGames(
        IEnumerable<SteamGame> accountGames,
        IEnumerable<SteamGame> installedGames,
        IEnumerable<SteamGame> badgeGames)
    {
        var games = new Dictionary<uint, SteamGame>();
        foreach (var game in accountGames.Concat(installedGames).Concat(badgeGames))
        {
            if (games.TryGetValue(game.AppId, out var existing))
            {
                var name = existing.Name == $"Steam App {game.AppId}" ? game.Name : existing.Name;
                games[game.AppId] = new SteamGame(
                    game.AppId,
                    name,
                    _blacklistedAppIds.Contains(game.AppId),
                    existing.IsInstalled || game.IsInstalled || _installedAppIds.Contains(game.AppId),
                    game.RemainingCards ?? existing.RemainingCards);
            }
            else
            {
                games.Add(game.AppId, game with
                {
                    IsBlacklisted = _blacklistedAppIds.Contains(game.AppId),
                    IsInstalled = game.IsInstalled || _installedAppIds.Contains(game.AppId)
                });
            }
        }

        return games.Values
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(game => game.AppId)
            .ToArray();
    }

    private IEnumerable<uint> LoadBlacklistSafely()
    {
        try
        {
            return _gameBlacklistStore.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    /// <summary>Kalan kart düşüşü olan (kara listede olmayan) oyunları, kalan kart sayısı çoktan aza, sıraya ekler.</summary>
    private int QueueGamesWithRemainingCards(bool removeFinished, out int removed, out int skippedBlacklisted)
    {
        removed = 0;
        skippedBlacklisted = 0;

        if (removeFinished && !_queueRunning)
        {
            var finishedIds = _ownedGames
                .Where(game => game.RemainingCards == 0)
                .Select(game => game.AppId)
                .ToHashSet();
            for (var i = _idleQueue.Count - 1; i >= 0; i--)
            {
                if (finishedIds.Contains(_idleQueue[i].AppId) && !_idleManager.IsRunning(_idleQueue[i].AppId))
                {
                    _idleQueue.RemoveAt(i);
                    removed++;
                }
            }
        }

        var existingIds = _idleQueue.Select(game => game.AppId).ToHashSet();
        var added = 0;
        var candidates = _ownedGames
            .Where(game => game.RemainingCards is > 0)
            .OrderByDescending(game => game.RemainingCards)
            .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var game in candidates)
        {
            if (_blacklistedAppIds.Contains(game.AppId))
            {
                skippedBlacklisted++;
                continue;
            }

            if (existingIds.Add(game.AppId))
            {
                _idleQueue.Add(game with { IsBlacklisted = false });
                added++;
            }
        }

        UpdateQueueControls();
        return added;
    }

    private void QueueRemainingButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!_ownedGames.Any(game => game.RemainingCards is not null))
        {
            IdleStatus.Text = LocalizationService.Instance.Translate("queue.remainingUnknownFirst");
            return;
        }

        var added = QueueGamesWithRemainingCards(removeFinished: false, out _, out var skipped);
        var skippedText = skipped > 0 ? $" {skipped} kara listedeki oyun eklenmedi." : string.Empty;
        IdleStatus.Text = added == 0
            ? LocalizationService.Instance.Format("queue.noRemainingGames", skippedText)
            : LocalizationService.Instance.Format("queue.gamesAdded", added, skippedText);
    }

    /// <summary>İzleme sırasında rozet sayfasından okunan güncel kalan kart sayısını oyun listesine yansıtır.</summary>
    private void UpdateRemainingCards(uint appId, int remaining)
    {
        if (!_ownedGames.Any(game => game.AppId == appId && game.RemainingCards != remaining))
        {
            return;
        }

        _ownedGames = _ownedGames
            .Select(game => game.AppId == appId ? game with { RemainingCards = remaining } : game)
            .ToArray();
        RefreshGamesDisplay();
    }
}
