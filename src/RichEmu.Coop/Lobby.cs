using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace RichEmu.Coop;

/// <summary>Messages between libraries before a game starts. Lost ones don't matter: everything is repeated until it is answered.</summary>
internal sealed record LobbyMessage(string Kind, ulong Id, string Name = "", ulong From = 0, int Port = 0, byte[]? Beacon = null, CoopStart? Start = null);

/// <summary>One UDP port that reaches every network this device is on.</summary>
internal sealed class LobbySocket : IDisposable
{
    /// <summary>Several, so more than one RichEMU can be open on a computer.</summary>
    public static readonly int[] Ports = [47624, 47625, 47626, 47627];
    private static readonly byte[] Mark = "RichEMU1"u8.ToArray();

    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _closed = new();
    public event Action<LobbyMessage, IPEndPoint>? Received;

    public LobbySocket()
    {
        _udp = Open();
        _udp.EnableBroadcast = true;
        // Without this, Windows reports an unreachable device as a failure of the next read.
        if (OperatingSystem.IsWindows()) _udp.Client.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
    }

    private static UdpClient Open()
    {
        foreach (int port in Ports)
        {
            try { return new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
            catch (SocketException) { }
        }
        return new UdpClient(new IPEndPoint(IPAddress.Any, 0)); // can still find others, just not be found
    }

    public async void Listen()
    {
        while (!_closed.IsCancellationRequested)
        {
            try
            {
                var packet = await _udp.ReceiveAsync(_closed.Token).ConfigureAwait(false);
                if (!packet.Buffer.AsSpan().StartsWith(Mark)) continue;
                if (JsonSerializer.Deserialize<LobbyMessage>(packet.Buffer.AsSpan(Mark.Length)) is { Kind: not null, Name: not null } message) Received?.Invoke(message, packet.RemoteEndPoint);
            }
            catch (JsonException) { }
            catch (SocketException) { }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return; }
        }
    }

    public void Send(LobbyMessage message, IPEndPoint to)
    {
        try { _udp.Send([.. Mark, .. JsonSerializer.SerializeToUtf8Bytes(message)], to); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { } // that network just went away
    }

    public void Shout(LobbyMessage message)
    {
        foreach (var address in Everywhere()) foreach (int port in Ports) Send(message, new IPEndPoint(address, port));
    }

    /// <summary>The "everyone here" address of each network. The general one, 255.255.255.255, would only reach a single network.</summary>
    private static IEnumerable<IPAddress> Everywhere()
    {
        yield return IPAddress.Loopback;
        NetworkInterface[] networks;
        try { networks = NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { yield break; }
        foreach (var network in networks)
        {
            if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var own in network.GetIPProperties().UnicastAddresses)
                if (own.Address.AddressFamily == AddressFamily.InterNetwork) yield return Broadcast(own.Address, own.IPv4Mask);
        }
    }

    internal static IPAddress Broadcast(IPAddress address, IPAddress mask)
    {
        byte[] a = address.GetAddressBytes(), m = mask.GetAddressBytes();
        return new IPAddress([.. a.Zip(m, (x, y) => (byte)(x | ~y))]);
    }

    /// <summary>A port for the game itself, which runs in its own process. Close it just before that starts.</summary>
    public static UdpClient HoldGamePort()
    {
        for (int port = 47630; port < 47650; port++)
        {
            try { return new UdpClient(new IPEndPoint(IPAddress.Any, port)); }
            catch (SocketException) { }
        }
        return new UdpClient(new IPEndPoint(IPAddress.Any, 0));
    }

    public static int PortOf(UdpClient held) => ((IPEndPoint)held.Client.LocalEndPoint!).Port;

    public static ulong NewId() => (ulong)Random.Shared.NextInt64(1, long.MaxValue);

    public void Dispose() { _closed.Cancel(); _udp.Dispose(); }
}

/// <summary>Offers a game to nearby devices and collects the people who join. Events can come from any thread.</summary>
public sealed class HostLobby : IDisposable
{
    private sealed record Guest(ulong Id, string Name, IPEndPoint Address, int Port) { public DateTime Heard = DateTime.UtcNow; }
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(5);

    private readonly LobbySocket _socket = new();
    private readonly Timer _timer;
    private readonly List<Guest> _guests = [];
    private readonly HashSet<ulong> _told = [];
    private Beacon _beacon;
    private CoopStart? _start;
    private bool _closed;

    public HostLobby(Beacon beacon)
    {
        _beacon = beacon with { Id = LobbySocket.NewId(), Players = 1 };
        _socket.Received += OnReceived;
        _socket.Listen();
        _timer = new Timer(_ => Tick(), null, 0, 500);
    }

    public event Action? Changed;
    public Beacon Beacon { get { lock (_guests) return _beacon; } }
    public IReadOnlyList<string> Guests { get { lock (_guests) return [.. _guests.Select(g => g.Name)]; } }

    /// <summary>Tells everyone to start. Returns what this device's own game needs, once all of them have heard, or null if nobody is left.</summary>
    public async Task<CoopStart?> StartAsync(CoopOptions options)
    {
        int port;
        using (var held = LobbySocket.HoldGamePort()) port = LobbySocket.PortOf(held);
        lock (_guests)
        {
            if (_guests.Count == 0) return null;
            string token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            _start = new CoopStart(0, [_beacon.HostName, .. _guests.Select(g => g.Name)], token, port, options,
                Guests: [.. _guests.Select((g, i) => new CoopGuest(i + 1, g.Address.Address.ToString(), g.Port))]);
        }
        for (int i = 0; i < 20 && !Everyone(); i++) { Tick(); await Task.Delay(100).ConfigureAwait(false); }
        bool Everyone() { lock (_guests) return _guests.All(g => _told.Contains(g.Id)); }
        return _start;
    }

    private void Tick()
    {
        bool changed;
        lock (_guests)
        {
            if (_closed) return;
            changed = _start is null && _guests.RemoveAll(g => DateTime.UtcNow - g.Heard > Silence) > 0;
            Count();
            if (_start is null) _socket.Shout(new("here", _beacon.Id, Beacon: _beacon.ToBytes()));
            else for (int i = 0; i < _guests.Count; i++)
                _socket.Send(new("start", _beacon.Id, Start: _start with { Player = i + 1, Port = _guests[i].Port, HostPort = _start.Port, Guests = null }), _guests[i].Address);
        }
        if (changed) Changed?.Invoke();
    }

    private void Count() => _beacon = _beacon with { Players = (byte)(1 + _guests.Count) };

    private void OnReceived(LobbyMessage message, IPEndPoint from)
    {
        bool changed = false;
        lock (_guests)
        {
            if (_closed) return;
            switch (message.Kind)
            {
                case "look" when _start is null: _socket.Send(new("here", _beacon.Id, Beacon: _beacon.ToBytes()), from); return;
                case "join" when message.Id == _beacon.Id && message.Port is > 0 and < 65536:
                    if (_guests.Find(g => g.Id == message.From) is { } known) { known.Heard = DateTime.UtcNow; _socket.Send(new("welcome", _beacon.Id), from); return; }
                    if (_start is not null || _guests.Count + 1 >= _beacon.MaxPlayers) { _socket.Send(new("full", _beacon.Id), from); return; }
                    string name = Beacon.Cut(message.Name, 24);
                    _guests.Add(new(message.From, name.Length == 0 ? "Someone" : name, from, message.Port));
                    Count();
                    _socket.Send(new("welcome", _beacon.Id), from);
                    changed = true;
                    break;
                case "started" when message.Id == _beacon.Id: _told.Add(message.From); return;
                case "leave" when message.Id == _beacon.Id && _start is null: changed = _guests.RemoveAll(g => g.Id == message.From) > 0; Count(); break;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (_guests)
        {
            if (_closed) return;
            _closed = true;
            if (_start is null) _socket.Shout(new("gone", _beacon.Id));
        }
        _timer.Dispose();
        _socket.Dispose();
    }
}

public enum JoinState { Looking, Joining, Waiting, Full, Lost }

/// <summary>A game someone nearby is offering.</summary>
/// <param name="Address">Null when it can only be reached by connecting over Wi-Fi Direct first.</param>
public sealed record NearbyGame(Beacon Beacon, IPEndPoint? Address, string? WifiId);

/// <summary>Finds the games offered nearby and joins one. Events can come from any thread.</summary>
public sealed class GameFinder : IDisposable
{
    private sealed class Found { public required Beacon Beacon; public IPEndPoint? Address; public DateTime Heard; public string? WifiId; }
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(4);

    private readonly LobbySocket _socket = new();
    private readonly Timer _timer;
    private readonly Dictionary<ulong, Found> _found = [];
    private readonly ulong _me = LobbySocket.NewId();
    private readonly string _name;
    private readonly UdpClient _held = LobbySocket.HoldGamePort();
    private readonly int _port;
    private ulong _joining;
    private DateTime _answered;
    private bool _closed;

    public GameFinder(string name)
    {
        _name = name;
        _port = LobbySocket.PortOf(_held);
        _socket.Received += OnReceived;
        _socket.Listen();
        _timer = new Timer(_ => Tick(), null, 0, 500);
    }

    public event Action? Changed;
    /// <summary>The host has started the game.</summary>
    public event Action<CoopStart>? Started;
    public JoinState State { get; private set; } = JoinState.Looking;
    public IReadOnlyList<NearbyGame> Games
    {
        get { lock (_found) return [.. _found.Values.Select(f => new NearbyGame(f.Beacon, f.Address, f.WifiId)).OrderBy(g => g.Beacon.HostName).ThenBy(g => g.Beacon.Id)]; }
    }

    public void Join(ulong id)
    {
        lock (_found) { _joining = id; State = JoinState.Joining; _answered = DateTime.UtcNow; }
        Tick();
        Changed?.Invoke();
    }

    public void Leave()
    {
        lock (_found) { SayGoodbye(); _joining = 0; State = JoinState.Looking; }
        Changed?.Invoke();
    }

    /// <summary>Wi-Fi Direct heard an announcement, or can no longer hear it if the beacon is null.</summary>
    public void WifiHeard(string wifiId, Beacon? beacon)
    {
        lock (_found)
        {
            foreach (var old in _found.Values.Where(f => f.WifiId == wifiId && f.Beacon.Id != beacon?.Id)) old.WifiId = null;
            if (beacon is not null)
            {
                if (_found.TryGetValue(beacon.Id, out var known)) known.WifiId = wifiId;
                else _found[beacon.Id] = new() { Beacon = beacon, WifiId = wifiId };
            }
        }
        Forget();
        Changed?.Invoke();
    }

    /// <summary>Wi-Fi Direct connected this device to the host, which can now be reached like any other.</summary>
    public void WifiConnected(ulong id, IPAddress host)
    {
        lock (_found) if (_found.TryGetValue(id, out var game)) { game.Address = new IPEndPoint(host, LobbySocket.Ports[0]); game.Heard = DateTime.UtcNow.AddSeconds(20); }
    }

    private bool Forget()
    {
        lock (_found)
        {
            bool changed = false;
            foreach (var game in _found.Values) if (game.Address is not null && DateTime.UtcNow - game.Heard > Silence) { game.Address = null; changed = true; }
            foreach (ulong id in _found.Where(f => f.Value is { Address: null, WifiId: null }).Select(f => f.Key).ToList()) { _found.Remove(id); changed = true; }
            return changed;
        }
    }

    private void Tick()
    {
        bool changed;
        lock (_found)
        {
            if (_closed) return;
            changed = Forget();
            if (_joining == 0) _socket.Shout(new("look", 0));
            else
            {
                if (_found.TryGetValue(_joining, out var game) && game.Address is { } address)
                    // Which of its ports the host's library got isn't known until it has answered once.
                    foreach (int port in LobbySocket.Ports.Append(address.Port).Distinct()) _socket.Send(new("join", _joining, _name, _me, _port), new IPEndPoint(address.Address, port));
                if (State is JoinState.Joining or JoinState.Waiting && DateTime.UtcNow - _answered > TimeSpan.FromSeconds(State == JoinState.Joining ? 20 : 6)) { State = JoinState.Lost; _joining = 0; changed = true; }
            }
        }
        if (changed) Changed?.Invoke();
    }

    private void OnReceived(LobbyMessage message, IPEndPoint from)
    {
        bool changed = false;
        CoopStart? start = null;
        lock (_found)
        {
            if (_closed) return;
            switch (message.Kind)
            {
                case "here" when message.Beacon is not null && Beacon.Parse(message.Beacon) is { } beacon && beacon.Id == message.Id:
                    if (!_found.TryGetValue(beacon.Id, out var game)) { _found[beacon.Id] = game = new() { Beacon = beacon }; changed = true; }
                    changed |= game.Beacon != beacon || game.Address is null;
                    (game.Beacon, game.Heard) = (beacon, DateTime.UtcNow);
                    game.Address ??= from; // it may be heard on several networks; stay with the first
                    break;
                case "gone" when _found.Remove(message.Id):
                    if (_joining == message.Id) { _joining = 0; State = JoinState.Lost; }
                    changed = true;
                    break;
                case "welcome" when message.Id == _joining && _joining != 0:
                    changed = State != JoinState.Waiting;
                    (State, _answered) = (JoinState.Waiting, DateTime.UtcNow);
                    if (_found.TryGetValue(_joining, out var mine)) (mine.Address, mine.Heard) = (from, DateTime.UtcNow);
                    break;
                case "full" when message.Id == _joining && _joining != 0: (_joining, State, changed) = (0, JoinState.Full, true); break;
                case "start" when message.Id == _joining && _joining != 0 && message.Start is { Player: > 0, Names: not null, Token: not null, Options: not null } told:
                    // The game goes to the address this arrived from, whatever the host believes its own address to be.
                    start = told with { Host = from.Address.ToString(), Names = [.. told.Names.Select(n => Beacon.Clean(n ?? ""))], Port = _port };
                    for (int i = 0; i < 3; i++) _socket.Send(new("started", _joining, From: _me), from);
                    _joining = 0;
                    break;
            }
        }
        if (changed) Changed?.Invoke();
        if (start is null) return;
        _held.Dispose();
        Started?.Invoke(start);
    }

    private void SayGoodbye() { if (_joining != 0 && _found.TryGetValue(_joining, out var game) && game.Address is { } address) _socket.Send(new("leave", _joining, From: _me), address); }

    public void Dispose()
    {
        lock (_found) { if (_closed) return; SayGoodbye(); _closed = true; }
        _held.Dispose();
        _timer.Dispose();
        _socket.Dispose();
    }
}
