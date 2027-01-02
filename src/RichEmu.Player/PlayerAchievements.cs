using RichEmu.Achievements;
using RichEmu.Core.Storage;
using RichEmu.Library;

namespace RichEmu.Player;

public sealed partial class PlayerHost
{
    private void StartAchievements()
    {
        try
        {
            _achievements = new AchievementService(new AccountStore(_request.Paths.Account), _request.Version, _request.AchievementsHost, PspFiles.OpenDisc);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { _achievementsProblem = "Achievements are missing from this copy of RichEMU."; return; }
        _achievements.Noticed += OnNotice;
        _ = SignInAsync(_achievements);
    }

    // Runs alongside the game, which never waits for it.
    private async Task SignInAsync(AchievementService service)
    {
        while (!await service.LoginSavedAsync())
        {
            if (!service.HasSavedLogin || !service.Offline) { _achievementsProblem = "Sign in to RetroAchievements from the library to earn trophies."; return; }
            _achievementsProblem = "RetroAchievements can't be reached. RichEMU keeps trying.";
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
        byte[]? content = RomIdentifier.ReadCartridge(_game.Path, _game.System);
        _achievementsProblem = await service.LoadGameAsync(_core, _game.Path, content);
        if (_achievementsProblem is not null) return;
        var trophies = service.Trophies();
        KeepTrophies();
        Show($"Signed in as {service.Account?.Name}", trophies.Count == 0 ? "This game has no trophies yet."
            : $"{trophies.Count(t => t.Unlocked)} of {trophies.Count} trophies earned", null);
    }

    private void OnNotice(Notice notice)
    {
        switch (notice.Kind)
        {
            case NoticeKind.Unlocked: KeepTrophies(); Show(notice.Title, $"{notice.Text}  ({notice.Points} points)", Badge(notice.PictureUrl)); break;
            case NoticeKind.Progress: Show(notice.Title, notice.Text, Badge(notice.PictureUrl)); break;
            case NoticeKind.Completed: Show("All trophies earned!", _game.Title, null); break;
            case NoticeKind.LeaderboardStarted: Show(notice.Title, "Leaderboard attempt started", null); break;
            case NoticeKind.LeaderboardFailed: Show(notice.Title, "Leaderboard attempt failed", null); break;
            case NoticeKind.LeaderboardSubmitted: Show(notice.Title, $"Submitted {notice.Text}", null); break;
            case NoticeKind.LeaderboardRank: Show(notice.Title, $"{notice.Text}, rank {notice.Points}", null); break;
            case NoticeKind.Offline: Show("RetroAchievements is offline", "Keep RichEMU open until your trophies are sent.", null); break;
            case NoticeKind.BackOnline: Show("RetroAchievements is back", "Your trophies were sent.", null); break;
            case NoticeKind.Error: Show("RetroAchievements", notice.Text, null); break;
        }
    }

    /// <summary>Leaves a copy for the library, which shows trophies without starting the game.</summary>
    private void KeepTrophies()
    {
        if (_achievements is { GameLoaded: true } service) TrophyFile.Save(_request.Paths, _game.Id, service.Trophies());
    }

    private void Show(string title, string text, string? picture)
    {
        _toasts.Add(new Toast(title, text, picture, _clock.Elapsed + TimeSpan.FromSeconds(5)));
        _toastVersion++;
    }

    /// <summary>The file a badge will be in. Starts fetching it if needed; it appears once it arrives.</summary>
    private string? Badge(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !BadgeHosts.Contains(uri.Host)) return null;
        string name = Path.GetFileName(uri.AbsolutePath);
        string path = Path.Combine(_request.Paths.Badges, name);
        if (File.Exists(path) || !_fetching.TryAdd(name, 0)) return path;
        _ = Task.Run(async () =>
        {
            try { AtomicFile.Write(path, await _http.GetByteArrayAsync(uri)); Interlocked.Increment(ref _toastVersion); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { _fetching.TryRemove(name, out _); }
        });
        return path;
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _fetching = new();

    /// <summary>Discord fetches the picture itself, so it gets the address of the public one, never a file from this computer.</summary>
    private async Task<string?> FindBoxArt(CancellationToken stop)
    {
        using var metadata = new MetadataService(_request.Paths.Art, _request.Version);
        return await metadata.FindBoxAddressAsync(_game, stop);
    }
}
