using System.Net;
using RichEmu.Coop;
using RichEmu.Core;

namespace RichEmu.Tests.Coop;

/// <summary>These use this computer's real network ports, so they run one at a time.</summary>
[Collection("lobby")]
public class LobbyTests
{
    private static readonly CoopOptions Options = new(4, true, false);
    private static Beacon Offer(string title = "Test game", SystemId system = SystemId.Nes) => new(0, "Host", title, system, 1, 2, 1, (byte)CoopGames.Players(system));

    private static async Task Until(Func<bool> done)
    {
        for (int i = 0; i < 400 && !done(); i++) await Task.Delay(25);
        Assert.True(done());
    }

    private static NearbyGame? Find(GameFinder finder, HostLobby host) => finder.Games.FirstOrDefault(g => g.Beacon.Id == host.Beacon.Id);

    [Fact]
    public async Task A_nearby_game_is_found_joined_and_started()
    {
        using var host = new HostLobby(Offer());
        using var guest = new GameFinder("Guest");
        CoopStart? told = null;
        guest.Started += s => told = s;
        await Until(() => Find(guest, host) is not null);
        Assert.Equal(("Host", "Test game"), (Find(guest, host)!.Beacon.HostName, Find(guest, host)!.Beacon.Title));

        guest.Join(host.Beacon.Id);
        await Until(() => host.Guests.Count == 1 && guest.State == JoinState.Waiting);
        Assert.Equal(["Guest"], host.Guests);

        var start = await host.StartAsync(Options);
        await Until(() => told is not null);
        Assert.Equal((0, 1), (start!.Player, told!.Player));
        Assert.Equal((start.Token, start.Port, Options), (told.Token, told.HostPort, told.Options));
        Assert.Equal(["Host", "Guest"], told.Names);
        Assert.Equal(told.Port, start.Guests!.Single().Port);
        Assert.NotEqual(start.Port, told.Port);
    }

    [Fact]
    public async Task A_full_game_turns_people_away_and_a_place_opens_when_someone_leaves()
    {
        using var host = new HostLobby(Offer());
        using var first = new GameFinder("First");
        using var second = new GameFinder("Second");
        await Until(() => Find(first, host) is not null && Find(second, host) is not null);
        first.Join(host.Beacon.Id);
        await Until(() => first.State == JoinState.Waiting);
        second.Join(host.Beacon.Id);
        await Until(() => second.State == JoinState.Full);
        first.Leave();
        await Until(() => host.Guests.Count == 0);
        second.Join(host.Beacon.Id);
        await Until(() => second.State == JoinState.Waiting);
        Assert.Equal(["Second"], host.Guests);
    }

    [Fact]
    public async Task A_game_disappears_when_its_host_closes_it()
    {
        using var guest = new GameFinder("Guest");
        var host = new HostLobby(Offer());
        await Until(() => Find(guest, host) is not null);
        guest.Join(host.Beacon.Id);
        await Until(() => guest.State == JoinState.Waiting);
        host.Dispose();
        await Until(() => guest.State == JoinState.Lost && Find(guest, host) is null);
        Assert.Null(await new HostLobby(Offer()).StartAsync(Options)); // nobody to start with
    }

    [Fact]
    public async Task A_game_heard_over_Wifi_is_joined_once_connected()
    {
        using var host = new HostLobby(Offer());
        using var guest = new GameFinder("Guest");
        var far = Offer("Far away") with { Id = 77 };
        guest.WifiHeard("radio-1", far);
        Assert.Contains(guest.Games, g => g is { Beacon.Id: 77, Address: null, WifiId: "radio-1" });
        guest.WifiHeard("radio-1", null);
        Assert.DoesNotContain(guest.Games, g => g.Beacon.Id == 77);

        guest.WifiHeard("radio-2", host.Beacon);
        guest.WifiConnected(host.Beacon.Id, IPAddress.Loopback);
        guest.Join(host.Beacon.Id);
        await Until(() => guest.State == JoinState.Waiting);
    }

    [Fact]
    public void A_beacon_fits_in_a_Wifi_announcement()
    {
        var beacon = new Beacon(ulong.MaxValue, new string('名', 60), new string('é', 300), SystemId.N64, 5, 6, 3, 4);
        byte[] bytes = beacon.ToBytes();
        Assert.True(bytes.Length < 200);
        var back = Beacon.Parse(bytes)!;
        Assert.Equal((beacon.Id, beacon.System, 5ul, 6ul, 3, 4), (back.Id, back.System, back.Game, back.Engine, back.Players, back.MaxPlayers));
        Assert.Equal(new string('名', 8), back.HostName);
        for (int i = 0; i < bytes.Length; i++) Assert.Null(Beacon.Parse(bytes[..i]));
        Assert.Equal("ab", Beacon.Parse((beacon with { HostName = "a\u0007\nb" }).ToBytes())!.HostName);
    }

    [Theory, InlineData("192.168.1.20", "255.255.255.0", "192.168.1.255"), InlineData("10.0.5.6", "255.255.252.0", "10.0.7.255")]
    public void Every_network_has_its_own_shout_address(string own, string mask, string expected) =>
        Assert.Equal(expected, LobbySocket.Broadcast(IPAddress.Parse(own), IPAddress.Parse(mask)).ToString());
}

[CollectionDefinition("lobby", DisableParallelization = true)]
public class LobbyCollection;
