using System.Collections.Concurrent;
using System.Net;
using System.Text;
using RichEmu.Achievements;
using RichEmu.Core;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Achievements;

/// <summary>Answers like the RetroAchievements server, on this computer only.</summary>
public sealed class FakeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    public readonly ConcurrentQueue<string> Requests = new();
    public readonly ConcurrentQueue<string> Agents = new();
    public volatile bool Down;
    public string Url { get; }

    public FakeServer()
    {
        for (int port = 47_310; ; port++)
        {
            Url = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add(Url + "/");
            try { _listener.Start(); break; } catch (HttpListenerException) when (port < 47_400) { }
        }
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); } catch { return; }
                string body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
                Requests.Enqueue(body);
                Agents.Enqueue(context.Request.UserAgent ?? "");
                byte[] answer = Down ? [] : Encoding.UTF8.GetBytes(Answer(body));
                context.Response.StatusCode = Down ? 503 : body.Contains("p=wrong") ? 401 : 200;
                context.Response.OutputStream.Write(answer);
                context.Response.Close();
            }
        });
    }

    private static string Answer(string body)
    {
        string what = body.Split('&').FirstOrDefault(p => p.StartsWith("r="))?[2..] ?? "";
        return what switch
        {
            "login2" when body.Contains("p=wrong") => """{"Success":false,"Error":"Invalid User/Password combination. Please try again","Code":"invalid_credentials","Status":401}""",
            "login2" => """{"Success":true,"User":"Player","Token":"TOKEN123","Score":10,"SoftcoreScore":25,"Messages":0,"AvatarUrl":"http://x/a.png"}""",
            "achievementsets" => """
                {"Success":true,"GameId":77,"Title":"Test Game","ConsoleId":7,"ImageIconUrl":"http://x/i.png","RichPresenceGameId":77,
                 "RichPresencePatch":"Display:\nPlaying the test","Sets":[{"AchievementSetId":5,"GameId":77,"Title":"","Type":"core","ImageIconUrl":"http://x/i.png","Leaderboards":[],
                 "Achievements":[
                  {"ID":101,"Title":"Counter","Description":"Reach 60","Flags":3,"Points":5,"MemAddr":"0xH0010>=60","Author":"a","BadgeName":"1","Created":1,"Modified":1,"Type":null,"Rarity":50,"RarityHardcore":10,"BadgeURL":"http://x/1.png","BadgeLockedURL":"http://x/1_lock.png"},
                  {"ID":102,"Title":"Never","Description":"Can't happen","Flags":3,"Points":10,"MemAddr":"0xH0011=99","Author":"a","BadgeName":"2","Created":1,"Modified":1,"Type":null,"Rarity":1,"RarityHardcore":1,"BadgeURL":"http://x/2.png","BadgeLockedURL":"http://x/2_lock.png"},
                  {"ID":103,"Title":"Earlier","Description":"Already earned","Flags":3,"Points":1,"MemAddr":"0xH0011=98","Author":"a","BadgeName":"3","Created":1,"Modified":1,"Type":null,"Rarity":90,"RarityHardcore":1,"BadgeURL":"http://x/3.png","BadgeLockedURL":"http://x/3_lock.png"}]}]}
                """,
            "startsession" => """{"Success":true,"Unlocks":[{"ID":103,"When":1700000000}],"HardcoreUnlocks":[],"ServerNow":1800000000}""",
            "awardachievement" => """{"Success":true,"Score":10,"SoftcoreScore":30,"AchievementID":101,"AchievementsRemaining":1}""",
            _ => """{"Success":true}""",
        };
    }

    public void Dispose() { _listener.Stop(); _listener.Close(); }
}

[Collection("engine")]
public sealed class AchievementTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeServer _server = new();
    private readonly AccountStore _accounts;
    private readonly AchievementService _service;
    private readonly List<Notice> _notices = [];

    public AchievementTests()
    {
        _ = Engine.Folder;
        _accounts = new AccountStore(AccountFile);
        _service = new AchievementService(_accounts, "1.2.3", _server.Url, RichEmu.Library.PspFiles.OpenDisc);
        _service.Noticed += _notices.Add;
    }
    private string AccountFile => Path.Combine(_folder.Path, "account.bin");
    public void Dispose() { _service.Dispose(); _server.Dispose(); _folder.Dispose(); }

    /// <summary>Plays the part of the game loop while something is in progress.</summary>
    private T Wait<T>(Task<T> task)
    {
        for (int i = 0; i < 1000 && !task.IsCompleted; i++) { _service.Idle(); Thread.Sleep(5); }
        Assert.True(task.IsCompleted, "timed out");
        return task.Result;
    }
    private void Until(Func<bool> condition) { for (int i = 0; i < 600 && !condition(); i++) { _service.Idle(); Thread.Sleep(5); } Assert.True(condition(), "timed out"); }

    private IEmulatorCore StartGame(out string? error)
    {
        byte[] rom = NesTestRom.Build();
        string path = _folder.File("game.nes", rom);
        var core = Engine.Open(SystemId.Nes, path, _folder);
        error = Wait(_service.LoadGameAsync(core, path, rom));
        return core;
    }

    [Fact]
    public void Signs_in_without_keeping_the_password()
    {
        Assert.Null(Wait(_service.LoginAsync("Player", "hunter2secret")));
        Assert.Equal(new AccountInfo("Player", 25, "http://x/a.png"), _service.Account);
        if (AccountStore.CanRemember)
        {
            Assert.Equal(new SavedAccount("Player", "TOKEN123"), new AccountStore(AccountFile).Load());
            string raw = Encoding.Latin1.GetString(File.ReadAllBytes(AccountFile));
            Assert.DoesNotContain("TOKEN123", raw);
            Assert.DoesNotContain("hunter2secret", raw);
        }
        else Assert.False(File.Exists(AccountFile));
        Assert.All(_server.Agents, a => Assert.StartsWith("RichEMU/1.2.3 rcheevos/", a));
    }

    [Fact]
    public void Explains_a_wrong_password()
    {
        Assert.Contains("Invalid User/Password", Wait(_service.LoginAsync("Player", "wrong")));
        Assert.Null(_service.Account);
    }

    [Fact]
    public void Lists_trophies_and_unlocks_once_in_softcore()
    {
        Wait(_service.LoginAsync("Player", "p"));
        using var core = StartGame(out string? error);
        Assert.Null(error);
        var trophies = _service.Trophies().ToDictionary(t => t.Title);
        Assert.Equal(3, trophies.Count);
        Assert.False(trophies["Counter"].Unlocked);
        Assert.Equal("http://x/1_lock.png", trophies["Counter"].PictureUrl);
        Assert.True(trophies["Earlier"].Unlocked);
        Assert.Equal(2023, trophies["Earlier"].UnlockedAt!.Value.Year);

        for (int i = 0; i < 200; i++) { core.Run(1); _service.DoFrame(); }
        var notice = Assert.Single(_notices, n => n.Kind == NoticeKind.Unlocked);
        Assert.Equal(("Counter", "Reach 60", 5u), (notice.Title, notice.Text, notice.Points));
        Until(() => _server.Requests.Any(r => r.Contains("r=awardachievement")));
        string award = Assert.Single(_server.Requests, r => r.Contains("r=awardachievement"));
        Assert.Contains("a=101", award);
        Assert.Contains("h=0", award); // softcore
        Assert.True(_service.Trophies().Single(t => t.Title == "Counter").Unlocked);
        Assert.Equal("Playing the test", _service.RichPresence);
    }

    [Fact]
    public void Knows_when_a_trophy_has_not_been_sent_yet()
    {
        Wait(_service.LoginAsync("Player", "p"));
        using var core = StartGame(out _);
        Assert.Equal(0, _service.Unsent);
        _server.Down = true;
        for (int i = 0; i < 100; i++) { core.Run(1); _service.DoFrame(); }
        Until(() => _service.Unsent == 1);
        _server.Down = false;
        for (int i = 0; i < 2400 && _service.Unsent > 0; i++) { _service.Idle(); Thread.Sleep(5); }
        Assert.Equal(0, _service.Unsent);
    }

    [Fact]
    public void A_problem_while_showing_a_trophy_is_an_ordinary_error()
    {
        Wait(_service.LoginAsync("Player", "p"));
        using var core = StartGame(out _);
        _service.Noticed += _ => throw new IOException("disk full"); // must not pass through native code
        Assert.Throws<IOException>(() => { for (int i = 0; i < 100; i++) { core.Run(1); _service.DoFrame(); } });
        core.Run(1);
    }

    [Fact]
    public void Compressed_psp_discs_are_recognized()
    {
        string path = _folder.File("game.cso", Library.PspTestDisc.Cso(Library.PspTestDisc.Iso("ULUS10041", "x", withProgram: true)));
        using var service = Engine.Open(SystemId.Nes, _folder.File("game.nes", NesTestRom.Build()), _folder);
        Wait(_service.LoginAsync("Player", "p"));
        Wait(_service.LoadGameAsync(new PretendPsp(service), path, null));
        string asked = _server.Requests.Last(r => r.Contains("r=achievementsets"));
        string plain = _folder.File("game.iso", Library.PspTestDisc.Iso("ULUS10041", "x", withProgram: true));
        Wait(_service.LoadGameAsync(new PretendPsp(service), plain, null));
        Assert.Equal(asked, _server.Requests.Last(r => r.Contains("r=achievementsets")));
        Assert.Matches("m=[0-9a-f]{32}", asked);
    }

    private sealed class PretendPsp(IEmulatorCore core) : IEmulatorCore
    {
        public SystemId System => SystemId.Psp;
        public double FramesPerSecond => core.FramesPerSecond;
        public int SampleRate => core.SampleRate;
        public GameStatus Status => core.Status;
        public void Load(string romPath, CorePaths paths, ReadOnlySpan<byte> save) { }
        public void RunFrame(IInputState input) { }
        public VideoFrame Video => core.Video;
        public int ReadAudio(Span<short> stereo) => 0;
        public (ushort Strong, ushort Weak) Rumble(int player) => default;
        public byte[] SaveState() => [];
        public void LoadState(ReadOnlySpan<byte> state) { }
        public byte[] GetSave() => [];
        public int ReadMemory(uint address, Span<byte> destination) => core.ReadMemory(address, destination);
        public void Reset() { }
        public void Dispose() { }
    }

    [Fact]
    public void The_game_still_runs_when_the_server_is_down()
    {
        _server.Down = true;
        using var core = StartGame(out string? error);
        Assert.NotNull(error);
        for (int i = 0; i < 30; i++) { core.Run(1); _service.DoFrame(); }
        Assert.True(core.Video.Number > 20);
        Assert.Empty(_service.Trophies());
    }

    [Fact]
    public void Progress_round_trips_through_a_save_state()
    {
        Wait(_service.LoginAsync("Player", "p"));
        using var core = StartGame(out _);
        byte[] progress = _service.SaveProgress();
        Assert.NotEmpty(progress);
        _service.LoadProgress(progress);
        _service.LoadProgress([1, 2, 3]);
        core.Run(1);
        _service.DoFrame();
    }
}
