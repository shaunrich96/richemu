using System.Net;
using LiteNetLib;
using LiteNetLib.Utils;

namespace RichEmu.Coop;

/// <summary>Carries messages between the devices in one game. The host is joined to every guest; guests only to the host.</summary>
public interface ICoopLink : IDisposable
{
    event Action<int>? Joined;
    event Action<int, byte[]>? Received;
    /// <summary>A player is gone. True if they left on purpose.</summary>
    event Action<int, bool>? Left;
    /// <summary>Fast messages can get lost or arrive out of order; the others always arrive, in order.</summary>
    void Send(int player, byte[] message, bool fast);
    /// <summary>Raises the events for whatever has happened since the last call.</summary>
    void Poll();
}

/// <summary>The real link, over UDP.</summary>
public sealed class CoopLink : ICoopLink
{
    public const int LargestFastMessage = 1100;
    private static readonly byte[] Goodbye = [1];

    private readonly EventBasedNetListener _events = new();
    private readonly NetManager _net;
    private readonly CoopStart _start;
    private readonly Dictionary<int, NetPeer> _peers = [];
    private DateTime _nextKnock;

    public event Action<int>? Joined;
    public event Action<int, byte[]>? Received;
    public event Action<int, bool>? Left;

    public CoopLink(CoopStart start)
    {
        _start = start;
        _net = new NetManager(_events)
        {
            AutoRecycle = true, IPv6Enabled = false, UpdateTime = 5, DisconnectTimeout = 10_000,
            ReconnectDelay = 500, MaxConnectAttempts = 90, // the other device may take a while to load the game
        };
        _events.ConnectionRequestEvent += Admit;
        _events.PeerConnectedEvent += peer =>
        {
            int player = _start.IsHost ? (int)peer.Tag : 0;
            _peers[player] = peer;
            Joined?.Invoke(player);
        };
        _events.PeerDisconnectedEvent += (peer, why) =>
        {
            int player = _start.IsHost ? peer.Tag as int? ?? -1 : 0;
            if (player < 0 || _start.IsHost && !_peers.Remove(player)) return;
            Left?.Invoke(player, why.Reason == DisconnectReason.RemoteConnectionClose);
        };
        _events.NetworkReceiveEvent += (peer, reader, _, _) =>
        {
            int player = _start.IsHost ? peer.Tag as int? ?? -1 : 0;
            if (player >= 0) Received?.Invoke(player, reader.GetRemainingBytes());
        };
        if (!_net.Start(start.Port)) throw new Core.EmulationException("The connection to the other device could not be opened. Start the game together again.");
        if (start.IsHost) return;
        var hello = new NetDataWriter();
        hello.Put(start.Token);
        hello.Put(start.Player);
        _net.Connect(new IPEndPoint(IPAddress.Parse(start.Host), start.HostPort), hello);
    }

    private void Admit(ConnectionRequest request)
    {
        if (!_start.IsHost || !request.Data.TryGetString(out string token) || token != _start.Token || !request.Data.TryGetInt(out int player)
            || _start.Guests?.Any(g => g.Player == player) != true || _peers.ContainsKey(player)) { request.Reject(); return; }
        request.Accept().Tag = player;
    }

    public void Send(int player, byte[] message, bool fast)
    {
        if (_peers.TryGetValue(player, out var peer)) peer.Send(message, fast ? DeliveryMethod.Unreliable : DeliveryMethod.ReliableOrdered);
    }

    public void Poll()
    {
        // Windows' firewall lets a device answer whoever it has just sent something to, so the host sends first.
        // That way a guest gets in even if nobody has told Windows to allow RichEMU.
        if (_start.Guests is { } guests && DateTime.UtcNow >= _nextKnock)
        {
            _nextKnock = DateTime.UtcNow.AddMilliseconds(250);
            foreach (var guest in guests)
                if (!_peers.ContainsKey(guest.Player)) _net.SendUnconnectedMessage([0], new IPEndPoint(IPAddress.Parse(guest.Address), guest.Port));
        }
        _net.PollEvents();
    }

    public void Dispose()
    {
        _net.DisconnectAll(Goodbye, 0, Goodbye.Length);
        _net.Stop(true);
    }
}
