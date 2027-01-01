using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using RichEmu.Core;
using RichEmu.Native;

namespace RichEmu.Achievements;

public sealed record Trophy(uint Id, string Title, string Description, string PictureUrl, uint Points, bool Unlocked, DateTime? UnlockedAt, float Percent, string Progress, float Rarity);
public sealed record AccountInfo(string Name, uint Score, string PictureUrl);
public enum NoticeKind { Unlocked, Progress, Completed, LeaderboardStarted, LeaderboardFailed, LeaderboardSubmitted, LeaderboardRank, Offline, BackOnline, Error }
public sealed record Notice(NoticeKind Kind, string Title, string Text, string PictureUrl, uint Points);

/// <summary>
/// RetroAchievements for the running game. Everything happens on the thread that calls <see cref="DoFrame"/> or <see cref="Idle"/>;
/// network replies wait in a queue until then. One may be open per process.
/// </summary>
public sealed class AchievementService : IDisposable
{
    private static AchievementService? _open;

    private readonly HttpClient _http;
    private readonly ConcurrentQueue<Action> _replies = new();
    private readonly Dictionary<int, TaskCompletionSource<string?>> _waiting = [];
    private readonly Queue<Notice> _notices = new();
    private readonly HashSet<string> _unsent = [];
    private readonly Dictionary<nint, Stream> _files = [];
    private readonly Func<string, Stream> _openFile;
    private nint _nextFile;
    private readonly AccountStore _accounts;
    private int _nextRequest;
    private IEmulatorCore? _core;
    private bool _disposed;

    /// <summary>Something to show the player.</summary>
    public event Action<Notice>? Noticed;
    public AccountInfo? Account { get; private set; }
    public bool GameLoaded { get; private set; }
    /// <summary>Trophies earned here that RetroAchievements hasn't confirmed yet. They are lost if the program closes.</summary>
    public int Unsent => _unsent.Count;
    /// <summary>True if the last request failed because the site or the connection was down.</summary>
    public bool Offline { get; private set; }
    public bool HasSavedLogin => _accounts.Load() is not null;

    public AchievementService(AccountStore accounts, string version, string? host = null, Func<string, Stream>? openFile = null)
    {
        if (_open is not null) throw new InvalidOperationException("Achievements are already running in this process.");
        _accounts = accounts;
        _openFile = openFile ?? File.OpenRead;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Native.Load();
        _open = this;
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"RichEMU/{version} {OpenClient(host ?? "")}");
    }

    /// <summary>Returns null on success or a message for the player. The password is sent once and not kept.</summary>
    public async Task<string?> LoginAsync(string user, string password)
    {
        var task = Begin(id => StartLogin(id, user, password, isToken: false));
        string? error = await task;
        if (error is null) RememberUser(user);
        return error;
    }

    /// <summary>Signs in with the saved token. Returns false if there is none or it was refused.</summary>
    public async Task<bool> LoginSavedAsync()
    {
        if (_accounts.Load() is not { } saved) return false;
        string? error = await Begin(id => StartLogin(id, saved.User, saved.Token, isToken: true));
        if (error is null) RememberUser(saved.User);
        return error is null;
    }

    public unsafe void Logout()
    {
        Native.Logout();
        _accounts.Forget();
        Account = null;
        GameLoaded = false;
    }

    /// <summary>Starts achievements for a game. Returns null on success or the reason there are none; the game runs either way.</summary>
    /// <param name="content">The cartridge contents if already in memory (for example from a zip).</param>
    public async Task<string?> LoadGameAsync(IEmulatorCore core, string romPath, byte[]? content)
    {
        _core = core;
        string? error = await Begin(id => StartGame(id, core.System, romPath, content));
        GameLoaded = error is null;
        return error;
    }

    public unsafe void UnloadGame()
    {
        Native.Unload();
        (GameLoaded, _core) = (false, null);
    }

    /// <summary>Call after every emulated frame.</summary>
    public unsafe void DoFrame()
    {
        Deliver();
        if (GameLoaded) Native.Frame();
        Announce();
    }

    /// <summary>Call regularly while paused, so logins and pending unlocks still go through.</summary>
    public unsafe void Idle()
    {
        Deliver();
        Native.Idle();
        Announce();
    }

    public unsafe void Reset() => Native.Reset();

    public unsafe string RichPresence
    {
        get
        {
            var buffer = stackalloc byte[256];
            return Native.Presence(buffer, 256) > 0 ? Text(buffer) : "";
        }
    }

    /// <summary>Progress that belongs in a save state, so loading one doesn't trigger or lose anything.</summary>
    public unsafe byte[] SaveProgress()
    {
        if (!GameLoaded) return [];
        var data = new byte[Native.Save(null, 0)];
        fixed (byte* d = data) Native.Save(d, (nuint)data.Length);
        return data;
    }

    public unsafe void LoadProgress(ReadOnlySpan<byte> data)
    {
        if (!GameLoaded) return;
        fixed (byte* d = data) if (data.Length > 0 && Native.Restore(d, (nuint)data.Length) != 0) return;
        Native.Reset();
    }

    [ThreadStatic] private static List<Trophy>? _listing;
    public unsafe IReadOnlyList<Trophy> Trophies()
    {
        _listing = [];
        if (GameLoaded) Native.List(&OnItem);
        return _listing;
    }

    public unsafe void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Native.Close();
        _http.Dispose();
        foreach (var task in _waiting.Values) task.TrySetResult("Closed.");
        foreach (var file in _files.Values) file.Dispose();
        _open = null;
    }

    // Handlers run here, after native code has returned: an error in one must not pass through it.
    private void Announce() { while (_notices.TryDequeue(out var notice)) Noticed?.Invoke(notice); }

    private void Deliver() { while (_replies.TryDequeue(out var reply)) reply(); }

    private Task<string?> Begin(Action<int> start)
    {
        // Continuations run later, never inside a native callback.
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id = ++_nextRequest;
        _waiting[id] = done;
        start(id);
        return done.Task;
    }

    private unsafe void RememberUser(string user)
    {
        byte* name, token, picture; uint score;
        if (Native.User(&name, &token, &score, &picture) == 0) return;
        Account = new AccountInfo(Text(name), score, Text(picture));
        _accounts.Save(new SavedAccount(user, Text(token)));
    }

    private async Task SendAsync(string url, string? post, string type, nint replyTo)
    {
        byte[] body = [];
        int status;
        try
        {
            using var request = new HttpRequestMessage(post is null ? HttpMethod.Get : HttpMethod.Post, url);
            if (post is not null)
            {
                request.Content = new StringContent(post);
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
            }
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            status = (int)response.StatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            status = -2; // tells rcheevos to try again later
        }
        _replies.Enqueue(() =>
        {
            // These are the answers rcheevos tries again after; anything else is final.
            Offline = status is < 0 or 408 or 429 or >= 500;
            if (!Offline && TrophyIn(post) is { } settled) _unsent.Remove(settled);
            SendReply(replyTo, body, status);
        });
    }

    private static unsafe string OpenClient(string host)
    {
        fixed (byte* h = Utf8(host)) Native.Open(&OnRead, &OnRequest, &OnDone, &OnEvent, h);
        Native.SetFiles(&OnFileOpen, &OnFileSeek, &OnFileTell, &OnFileRead, &OnFileClose);
        var clause = stackalloc byte[128];
        Native.UserAgent(clause, 128);
        return Text(clause);
    }

    private static unsafe void StartLogin(int id, string user, string secret, bool isToken)
    {
        fixed (byte* u = Utf8(user), s = Utf8(secret)) (isToken ? Native.LoginToken : Native.LoginPassword)(id, u, s);
    }

    private static unsafe void StartGame(int id, SystemId system, string path, byte[]? content)
    {
        fixed (byte* p = Utf8(path), c = content) Native.LoadGame(id, (int)system, p, c, (nuint)(content?.Length ?? 0));
    }

    /// <summary>Identifies the trophy an unlock request is for, or null for any other request.</summary>
    private static string? TrophyIn(string? post) =>
        post is not null && post.Contains("r=awardachievement") ? post.Split('&').FirstOrDefault(p => p.StartsWith("a=")) : null;

    private static unsafe void SendReply(nint replyTo, byte[] body, int status)
    {
        fixed (byte* b = body.Length > 0 ? body : [0]) Native.Reply(replyTo, b, (nuint)body.Length, status);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe uint OnRead(uint address, byte* buffer, uint size) =>
        _open?._core is { } core ? (uint)core.ReadMemory(address, new Span<byte>(buffer, (int)size)) : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnRequest(byte* url, byte* post, byte* type, nint replyTo)
    {
        string? text = post is null ? null : Text(post);
        if (TrophyIn(text) is { } trophy) _open!._unsent.Add(trophy);
        _ = _open!.SendAsync(Text(url), text, type is null ? "application/x-www-form-urlencoded" : Text(type), replyTo);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe nint OnFileOpen(byte* path)
    {
        try { var file = _open!._openFile(Text(path)); _open._files[++_open._nextFile] = file; return _open._nextFile; }
        catch (Exception) { return 0; } // reported by rcheevos as an unreadable game
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnFileSeek(nint file, long offset, int origin)
    {
        var stream = _open!._files[file];
        stream.Position = Math.Max(0, offset + (origin == 0 ? 0 : origin == 1 ? stream.Position : stream.Length));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static long OnFileTell(nint file) => _open!._files[file].Position;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe nuint OnFileRead(nint file, byte* data, nuint size)
    {
        try { return (nuint)_open!._files[file].ReadAtLeast(new Span<byte>(data, checked((int)size)), (int)size, throwOnEndOfStream: false); }
        catch (Exception) { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnFileClose(nint file) { if (_open!._files.Remove(file, out var stream)) stream.Dispose(); }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnDone(int id, int result, byte* error)
    {
        if (_open!._waiting.Remove(id, out var task))
            task.TrySetResult(result == 0 ? null : Text(error) is { Length: > 0 } text ? text : "RetroAchievements could not be reached.");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnEvent(uint type, uint id, byte* title, byte* text, byte* picture, uint points)
    {
        NoticeKind? kind = type switch
        {
            1 => NoticeKind.Unlocked, 2 => NoticeKind.LeaderboardStarted, 3 => NoticeKind.LeaderboardFailed, 4 => NoticeKind.LeaderboardSubmitted,
            7 or 9 => NoticeKind.Progress, 13 => NoticeKind.LeaderboardRank, 15 => NoticeKind.Completed, 16 => NoticeKind.Error,
            17 => NoticeKind.Offline, 18 => NoticeKind.BackOnline, _ => null,
        };
        if (kind is { } k) _open!._notices.Enqueue(new Notice(k, Text(title), Text(text), Text(picture), points));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe void OnItem(uint id, byte* title, byte* description, byte* picture, uint points, int unlocked, long time, float percent, byte* progress, float rarity) =>
        _listing!.Add(new Trophy(id, Text(title), Text(description), Text(picture), points, unlocked != 0,
            time > 0 ? DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime : null, percent, Text(progress), rarity));

    private static unsafe string Text(byte* text) => Marshal.PtrToStringUTF8((nint)text) ?? "";
    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + '\0');

    private static unsafe class Native
    {
        private static bool _loaded;
        public static delegate* unmanaged<delegate* unmanaged[Cdecl]<uint, byte*, uint, uint>, delegate* unmanaged[Cdecl]<byte*, byte*, byte*, nint, void>,
            delegate* unmanaged[Cdecl]<int, int, byte*, void>, delegate* unmanaged[Cdecl]<uint, uint, byte*, byte*, byte*, uint, void>, byte*, void> Open;
        public static delegate* unmanaged<delegate* unmanaged[Cdecl]<byte*, nint>, delegate* unmanaged[Cdecl]<nint, long, int, void>, delegate* unmanaged[Cdecl]<nint, long>,
            delegate* unmanaged[Cdecl]<nint, byte*, nuint, nuint>, delegate* unmanaged[Cdecl]<nint, void>, void> SetFiles;
        public static delegate* unmanaged<void> Close, Logout, Unload, Frame, Idle, Reset;
        public static delegate* unmanaged<nint, byte*, nuint, int, void> Reply;
        public static delegate* unmanaged<byte*, nuint, nuint> UserAgent, Presence, Save;
        public static delegate* unmanaged<int, byte*, byte*, void> LoginPassword, LoginToken;
        public static delegate* unmanaged<byte**, byte**, uint*, byte**, int> User;
        public static delegate* unmanaged<int, int, byte*, byte*, nuint, void> LoadGame;
        public static delegate* unmanaged<byte*, nuint, int> Restore;
        public static delegate* unmanaged<delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, uint, int, long, float, byte*, float, void>, void> List;

        public static void Load()
        {
            if (_loaded) return;
            nint library = NativeLibrary.Load(CoreFactory.LibraryPath("richemu_achievements"));
            nint E(string name) => NativeLibrary.GetExport(library, "ra_" + name);
            Open = (delegate* unmanaged<delegate* unmanaged[Cdecl]<uint, byte*, uint, uint>, delegate* unmanaged[Cdecl]<byte*, byte*, byte*, nint, void>,
                delegate* unmanaged[Cdecl]<int, int, byte*, void>, delegate* unmanaged[Cdecl]<uint, uint, byte*, byte*, byte*, uint, void>, byte*, void>)E("open");
            SetFiles = (delegate* unmanaged<delegate* unmanaged[Cdecl]<byte*, nint>, delegate* unmanaged[Cdecl]<nint, long, int, void>, delegate* unmanaged[Cdecl]<nint, long>,
                delegate* unmanaged[Cdecl]<nint, byte*, nuint, nuint>, delegate* unmanaged[Cdecl]<nint, void>, void>)E("set_files");
            Close = (delegate* unmanaged<void>)E("close"); Logout = (delegate* unmanaged<void>)E("logout"); Unload = (delegate* unmanaged<void>)E("unload");
            Frame = (delegate* unmanaged<void>)E("frame"); Idle = (delegate* unmanaged<void>)E("idle"); Reset = (delegate* unmanaged<void>)E("reset");
            Reply = (delegate* unmanaged<nint, byte*, nuint, int, void>)E("reply");
            UserAgent = (delegate* unmanaged<byte*, nuint, nuint>)E("user_agent"); Presence = (delegate* unmanaged<byte*, nuint, nuint>)E("presence");
            Save = (delegate* unmanaged<byte*, nuint, nuint>)E("save");
            LoginPassword = (delegate* unmanaged<int, byte*, byte*, void>)E("login_password"); LoginToken = (delegate* unmanaged<int, byte*, byte*, void>)E("login_token");
            User = (delegate* unmanaged<byte**, byte**, uint*, byte**, int>)E("user");
            LoadGame = (delegate* unmanaged<int, int, byte*, byte*, nuint, void>)E("load");
            Restore = (delegate* unmanaged<byte*, nuint, int>)E("restore");
            List = (delegate* unmanaged<delegate* unmanaged[Cdecl]<uint, byte*, byte*, byte*, uint, int, long, float, byte*, float, void>, void>)E("list");
            _loaded = true;
        }
    }
}
