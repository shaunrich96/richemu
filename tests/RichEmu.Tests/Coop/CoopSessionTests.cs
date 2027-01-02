using System.Net;
using System.Net.Sockets;
using RichEmu.Coop;
using RichEmu.Core;

namespace RichEmu.Tests.Coop;

/// <summary>A console whose whole memory depends on every button press so far, so any difference between devices shows.</summary>
internal sealed class TinyConsole(SystemId system = SystemId.Nes) : IEmulatorCore
{
    public ulong Memory = (ulong)Random.Shared.NextInt64(); // like a real console, different each time it is switched on
    public List<uint[]> Seen { get; } = [];
    public SystemId System => system;
    public double FramesPerSecond => 60;
    public int SampleRate => 48000;
    public GameStatus Status => GameStatus.Running;
    public VideoFrame Video => default;
    public void Load(string romPath, CorePaths paths, ReadOnlySpan<byte> save) { }
    public void RunFrame(IInputState input)
    {
        uint[] buttons = [.. Enumerable.Range(0, 4).Select(p => PlayerInput.Read(input, p).Buttons)];
        Seen.Add(buttons);
        foreach (uint b in buttons) Memory = (Memory ^ b) * 1099511628211 + 1;
    }
    public int ReadAudio(Span<short> stereo) => 0;
    public (ushort Strong, ushort Weak) Rumble(int player) => default;
    public byte[] SaveState() => BitConverter.GetBytes(Memory);
    public void LoadState(ReadOnlySpan<byte> state) { Memory = BitConverter.ToUInt64(state); Seen.Clear(); }
    public byte[] GetSave() => [];
    public int ReadMemory(uint address, Span<byte> destination) { for (int i = 0; i < destination.Length; i++) destination[i] = (byte)(Memory >> (int)((address + i) % 8 * 8)); return destination.Length; }
    public void Reset() => Memory = 0;
    public void Dispose() { }
}

/// <summary>A connection that is slow, loses messages and swaps them around, the same way every time.</summary>
internal sealed class BadNetwork(int seed, double lost, int slowest)
{
    private readonly Random _random = new(seed);
    private readonly List<(int At, int Order, End To, int From, byte[] Data)> _travelling = [];
    private readonly Dictionary<(End, int), int> _lastInOrder = [];
    private int _order;
    public int Now;

    public sealed class End(BadNetwork net) : ICoopLink
    {
        public readonly Dictionary<int, (End Link, int As)> Peers = [];
        public event Action<int>? Joined;
        public event Action<int, byte[]>? Received;
        public event Action<int, bool>? Left;
        private bool _joined;
        public void Send(int player, byte[] message, bool fast)
        {
            Assert.True(!fast || message.Length <= CoopLink.LargestFastMessage);
            if (Peers.TryGetValue(player, out var peer)) net.Send(peer.Link, peer.As, message, fast);
        }
        public void Poll()
        {
            if (!_joined) { _joined = true; foreach (int p in Peers.Keys) Joined?.Invoke(p); }
            foreach (var m in net.Arrived(this)) Received?.Invoke(m.From, m.Data);
        }
        public void Lose(int player, bool onPurpose) { Peers.Remove(player); Left?.Invoke(player, onPurpose); }
        public void Dispose() { }
    }

    private void Send(End to, int from, byte[] data, bool fast)
    {
        if (fast && _random.NextDouble() < lost) return;
        int at = Now + 1 + _random.Next(slowest);
        if (!fast) _lastInOrder[(to, from)] = at = Math.Max(at, _lastInOrder.GetValueOrDefault((to, from)));
        _travelling.Add((at, _order++, to, from, data));
    }

    private List<(int At, int Order, End To, int From, byte[] Data)> Arrived(End to)
    {
        var here = _travelling.Where(m => m.To == to && m.At <= Now).OrderBy(m => m.At).ThenBy(m => m.Order).ToList();
        _travelling.RemoveAll(here.Contains);
        return here;
    }
}

public class CoopSessionTests
{
    private sealed class Party
    {
        public readonly BadNetwork Net;
        public readonly TinyConsole[] Consoles;
        public readonly BadNetwork.End[] Links;
        public readonly CoopSession[] Sessions;
        private readonly Random _random = new(5);

        public Party(int players, SystemId system, double lost = 0, int slowest = 1)
        {
            Net = new(1, lost, slowest);
            string[] names = [.. Enumerable.Range(0, players).Select(p => $"P{p}")];
            var options = new CoopOptions(1, false, true);
            Consoles = [.. names.Select(_ => new TinyConsole(system))];
            Links = [.. names.Select(_ => new BadNetwork.End(Net))];
            for (int p = 1; p < players; p++) { Links[0].Peers[p] = (Links[p], 0); Links[p].Peers[0] = (Links[0], p); }
            Sessions = [.. names.Select((_, p) => new CoopSession(new CoopStart(p, names, "t", 0, options, Guests: p == 0 ? [.. Enumerable.Range(1, players - 1).Select(g => new CoopGuest(g, "", 0))] : null), Links[p], Consoles[p]))];
        }

        /// <summary>Passes of 4 ms. Every device tries to run 60 frames a second.</summary>
        public void Run(int passes, Func<int, int, uint>? press = null)
        {
            for (int i = 0; i < passes; i++)
            {
                Net.Now++;
                for (int p = 0; p < Sessions.Length; p++)
                {
                    Sessions[p].Poll(TimeSpan.FromMilliseconds(Net.Now * 4));
                    if ((Net.Now + p) % 4 == 0) Sessions[p].TryRunFrame(new PlayerInput { Buttons = press?.Invoke(p, Net.Now) ?? (uint)_random.Next(1 << 20) });
                }
            }
        }
    }

    private static void AssertSame(Party party)
    {
        int frames = party.Consoles.Min(c => c.Seen.Count);
        foreach (var console in party.Consoles) for (int f = 0; f < frames; f++) Assert.Equal(party.Consoles[0].Seen[f], console.Seen[f]);
    }

    [Theory]
    [InlineData(2, SystemId.Nes, 0, 1)]
    [InlineData(2, SystemId.Snes, 0.3, 12)]
    [InlineData(4, SystemId.N64, 0.3, 12)]
    public void Everyone_sees_the_same_presses_even_on_a_bad_connection(int players, SystemId system, double lost, int slowest)
    {
        var party = new Party(players, system, lost, slowest);
        party.Run(8000);
        AssertSame(party);
        Assert.All(party.Sessions, s => Assert.InRange(s.FramesRun, 1700, 2000)); // 2000 passes' worth is full speed
        Assert.All(party.Sessions, s => Assert.Equal(0, s.Repairs));
        Assert.All(party.Sessions.Skip(1), s => Assert.True(s.Matches > 30));
        for (int p = 0; p < players; p++) Assert.Contains(party.Consoles[0].Seen, frame => frame[p] != 0);
    }

    [Fact]
    public void A_good_connection_gets_a_short_delay()
    {
        var party = new Party(2, SystemId.Nes);
        party.Run(8000);
        Assert.InRange(party.Sessions[1].Delay, 1, 3);
    }

    [Fact]
    public void A_difference_is_noticed_and_put_right()
    {
        var party = new Party(2, SystemId.Nes, 0.1, 4);
        party.Run(2000);
        party.Consoles[1].Memory ^= 0x10;
        party.Run(2000);
        Assert.Equal(1, party.Sessions[1].Repairs);
        int matches = party.Sessions[1].Matches;
        party.Run(2000);
        Assert.Equal(1, party.Sessions[1].Repairs);
        Assert.True(party.Sessions[1].Matches > matches + 5);
    }

    [Fact]
    public void Pausing_on_either_device_stops_both()
    {
        var party = new Party(2, SystemId.Nes, 0.1, 4);
        party.Run(1000);
        foreach (int who in new[] { 1, 0 })
        {
            party.Sessions[who].SetPaused(true);
            party.Run(100);
            long frames = party.Sessions[1 - who].FramesRun;
            party.Run(1000);
            Assert.Equal(frames, party.Sessions[1 - who].FramesRun);
            Assert.Equal($"P{who} paused the game", party.Sessions[1 - who].WaitingFor);
            party.Sessions[who].SetPaused(false);
            party.Run(1000);
            Assert.True(party.Sessions[1 - who].FramesRun > frames + 200);
            Assert.Null(party.Sessions[1 - who].WaitingFor);
        }
        AssertSame(party);
    }

    [Fact]
    public void Loading_a_state_on_the_host_takes_the_guest_along()
    {
        var party = new Party(2, SystemId.Nes, 0.1, 4);
        party.Run(1000);
        party.Consoles[0].LoadState(BitConverter.GetBytes(42UL));
        party.Sessions[0].Jumped();
        party.Run(2000);
        Assert.Equal(0, party.Sessions[1].Repairs);
        Assert.True(party.Sessions[1].Matches > 10);
    }

    [Fact]
    public void The_host_plays_on_when_a_guest_leaves_and_a_guest_stops_without_the_host()
    {
        var party = new Party(2, SystemId.Nes);
        var notices = new List<string>();
        party.Sessions[0].Notice += (title, _) => notices.Add(title);
        party.Run(400);
        party.Links[0].Lose(1, onPurpose: true);
        party.Links[1].Lose(0, onPurpose: false);
        long frames = party.Sessions[0].FramesRun;
        party.Run(400);
        Assert.Equal(["P1 left the game"], notices);
        Assert.True(party.Sessions[0].FramesRun > frames + 90);
        Assert.Equal("The connection to P0 was lost.", party.Sessions[1].Ended);
    }

    [Fact]
    public void Nonsense_from_the_network_is_ignored()
    {
        var party = new Party(2, SystemId.Nes);
        party.Run(400);
        var random = new Random(3);
        for (int i = 0; i < 3000; i++)
        {
            byte[] junk = new byte[random.Next(0, 60)];
            random.NextBytes(junk);
            if (junk.Length > 1) { junk[0] = (byte)random.Next(1, 3); junk[1] = 1; }
            party.Links[1].Send(0, junk, fast: true); // a guest that misbehaves must not bring the host down
            if (i % 20 == 0) party.Run(4);
        }
        party.Run(50);
    }

    [Fact]
    public void Input_survives_the_trip_exactly()
    {
        var input = new PlayerInput(0x5A5A5A5, -32768, 32767, 1, -2, 3, 32767, PointerInput.From(new PointerState(0.25, 0.999, true)));
        using var data = new MemoryStream();
        using (var w = new BinaryWriter(data, System.Text.Encoding.UTF8, leaveOpen: true)) { input.Write(w); default(PlayerInput).Write(w); }
        data.Position = 0;
        using var r = new BinaryReader(data);
        Assert.Equal(input, PlayerInput.Read(r));
        Assert.Equal(default, PlayerInput.Read(r));
        Assert.Equal(input, PlayerInput.Read(new FrameInput([default, input]), 1));
        Assert.Equal(PointerState.None, new FrameInput([default]).Pointer(0));
    }

    [Fact]
    public void Two_devices_play_over_a_real_connection()
    {
        var (hostPort, guestPort) = (FreePort(), FreePort());
        string[] names = ["Host", "Guest"];
        var options = new CoopOptions(1, false, true);
        var host = new CoopStart(0, names, "secret", hostPort, options, Guests: [new(1, "127.0.0.1", guestPort)]);
        var guest = CoopStart.FromArgument(new CoopStart(1, names, "secret", guestPort, options, "127.0.0.1", hostPort).ToArgument())!;
        TinyConsole[] consoles = [new(), new()];
        using var a = new CoopSession(host, new CoopLink(host), consoles[0]);
        var b = new CoopSession(guest, new CoopLink(guest), consoles[1]);
        string? left = null;
        a.Notice += (title, _) => left = title;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (b.FramesRun < 300 && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            foreach (var s in new[] { a, b }) { s.Poll(clock.Elapsed); s.TryRunFrame(new PlayerInput { Buttons = (uint)clock.ElapsedMilliseconds }); }
            Thread.Sleep(2);
        }
        Assert.True(b.FramesRun >= 300);
        Assert.Equal(0, b.Repairs);
        Assert.True(b.Matches > 5);
        b.Dispose();
        while (left is null && clock.Elapsed < TimeSpan.FromSeconds(25)) { a.Poll(clock.Elapsed); Thread.Sleep(2); }
        Assert.Equal("Guest left the game", left);
    }

    private static int FreePort() { using var s = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); return ((IPEndPoint)s.Client.LocalEndPoint!).Port; }
}
