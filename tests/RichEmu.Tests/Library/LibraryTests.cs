using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using RichEmu.Core;
using RichEmu.Library;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Library;

public sealed class LibraryTests : IDisposable
{
    private readonly TempFolder _roms = new(), _data = new();
    private readonly LibraryDb _db;
    private string Art => Path.Combine(_data.Path, "art");
    public LibraryTests() => _db = new LibraryDb(Path.Combine(_data.Path, "library.db"));
    public void Dispose() { _db.Dispose(); _roms.Dispose(); _data.Dispose(); }

    private async Task<IReadOnlyList<Game>> Scan()
    {
        await new LibraryScanner(_db, Art).ScanAsync([_roms.Path], null, default);
        return _db.Games();
    }
    private static RomIdentity Identify(TempFolder folder, string name, byte[] data) => RomIdentifier.Identify(folder.File(name, data))!;
    private static byte[] Swap(byte[] data, int mask) => [.. data.Select((_, i) => data[i ^ mask])];

    [Fact]
    public void Bundled_data_knows_famous_games_by_checksum_or_serial()
    {
        Assert.Equal("Super Mario 64 (USA)", GameDatabase.Find(SystemId.N64, ["3CE60709"])?.Name);
        var mario = GameDatabase.Search(SystemId.Nes, "super mario bros 3").First(f => f.Name.Contains("USA"));
        Assert.Equal("Nintendo", mario.Publisher);
        Assert.NotEmpty(mario.Genre);
        Assert.StartsWith("199", mario.Released);
        foreach (var system in Enum.GetValues<SystemId>()) Assert.NotEmpty(GameDatabase.Search(system, "ball"));
    }

    [Theory]
    [InlineData("Legend of Zelda, The - A Link to the Past (USA) (Rev 1)", "The Legend of Zelda: A Link to the Past")]
    [InlineData("Super Mario 64 (USA)", "Super Mario 64")]
    [InlineData("NBA Jam [b1]", "NBA Jam")]
    [InlineData("My_Homebrew  Game", "My Homebrew Game")]
    [InlineData("(USA)", "(USA)")]
    public void Titles_read_naturally(string name, string title) => Assert.Equal(title, GameDatabase.DisplayTitle(name));

    [Fact]
    public void Nes_header_does_not_change_the_game()
    {
        byte[] rom = NesTestRom.Build(), other = [.. rom];
        other[7] = 0x08; // a different header for the same game
        Assert.Equal(Identify(_roms, "a.nes", rom).Id, Identify(_roms, "b.nes", other).Id);
    }

    [Fact]
    public void Snes_copier_header_does_not_change_the_game()
    {
        byte[] rom = TestRom.For(SystemId.Snes).Data;
        Assert.Equal(Identify(_roms, "a.sfc", rom).Id, Identify(_roms, "b.smc", [.. new byte[512], .. rom]).Id);
    }

    [Fact]
    public void N64_byte_orders_are_the_same_game()
    {
        byte[] rom = TestRom.For(SystemId.N64).Data;
        string id = Identify(_roms, "a.z64", rom).Id;
        Assert.Equal(id, Identify(_roms, "b.v64", Swap(rom, 1)).Id);
        Assert.Equal(id, Identify(_roms, "c.n64", Swap(rom, 3)).Id);
    }

    [Fact]
    public void Genesis_interleaved_dump_is_the_same_game()
    {
        byte[] rom = TestRom.For(SystemId.Genesis).Data;
        var smd = new byte[512 + rom.Length];
        for (int i = 0; i < rom.Length; i++)
        {
            int block = i / 16384 * 16384, within = i % 16384;
            smd[512 + block + within / 2 + (within % 2 == 0 ? 8192 : 0)] = rom[i];
        }
        Assert.Equal(Identify(_roms, "a.md", rom).Id, Identify(_roms, "b.smd", smd).Id);
    }

    [Theory, InlineData(SystemId.GameBoy), InlineData(SystemId.GameBoyColor), InlineData(SystemId.Gba), InlineData(SystemId.Ds)]
    public void Handheld_games_are_recognized_and_unzipped_for_their_engine(SystemId system)
    {
        var rom = TestRom.For(system);
        string name = "Game" + (rom.Extension == ".gbc" ? ".gb" : rom.Extension); // the contents decide, not the name
        var plain = Identify(_roms, name, rom.Data);
        Assert.Equal(system, plain.System);
        var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true))
        using (var entry = archive.CreateEntry(name).Open()) entry.Write(rom.Data);
        string path = _roms.File("Game.zip", zip.ToArray());
        Assert.Equal(plain.Id, RomIdentifier.Identify(path)!.Id);
        string file = RomIdentifier.ForEngine(path, system, plain.Id, Path.Combine(_roms.Path, "cache"));
        Assert.Equal(rom.Data, File.ReadAllBytes(file));
        var damaged = rom.Data.ToArray();
        foreach (int i in new[] { 0x104, 0xB2, 0x15E }) damaged[i] ^= 0xFF;
        Assert.Null(RomIdentifier.Identify(_roms.File("bad" + rom.Extension, damaged)));
    }

    [Theory, InlineData(SystemId.Ds, "AMCE", "Mario Kart DS"), InlineData(SystemId.Ps1, "SCUS94900", "Crash Bandicoot"),
        InlineData(SystemId.GameCube, "GZLE", "The Legend of Zelda: The Wind Waker"), InlineData(SystemId.Xbox, "MS004", "Halo: Combat Evolved"), InlineData(SystemId.Vita, "PCSE00764", "Persona 4: Dancing All Night"),
        InlineData(SystemId.Ps2, "SCUS97472", "Shadow of the Colossus"), InlineData(SystemId.Ps3, "BLUS30289", "007: Blood Stone")]
    public void Games_are_found_by_serial(SystemId system, string serial, string title)
    {
        var facts = GameDatabase.Find(system, [serial])!;
        Assert.Equal(title, GameDatabase.DisplayTitle(facts.Name));
        Assert.Contains("USA", facts.Region);
    }

    [Fact]
    public void Psp_games_give_their_serial_title_and_icon()
    {
        byte[] iso = PspTestDisc.Iso("ULUS10041", "Test Racer");
        foreach (var rom in new[] { Identify(_roms, "a.iso", iso), Identify(_roms, "a.cso", PspTestDisc.Cso(iso)), Identify(_roms, "a.pbp", PspTestDisc.Pbp("ULUS10041", "Test Racer")) })
        {
            Assert.Equal("psp-ulus10041", rom.Id);
            Assert.Equal("Test Racer", rom.EmbeddedTitle);
            Assert.Equal(PspTestDisc.Icon, rom.EmbeddedIcon);
        }
    }

    [Fact]
    public async Task Ignores_files_that_only_look_like_games()
    {
        _roms.File("README.md", Encoding.UTF8.GetBytes(new string('#', 5000)));
        _roms.File("firmware.bin", new byte[4096]);
        _roms.File("movie.iso", new byte[100_000]);
        _roms.File("truncated.cso", [.. PspTestDisc.Cso(PspTestDisc.Iso("ULUS10041", "x")).Take(60)]);
        _roms.File("empty.nes", []);
        _roms.File("broken.zip", [1, 2, 3]);
        Assert.Empty(await Scan());
    }

    [Fact]
    public async Task Finds_games_in_subfolders_and_zips()
    {
        Directory.CreateDirectory(Path.Combine(_roms.Path, "deep", "er"));
        File.WriteAllBytes(Path.Combine(_roms.Path, "deep", "er", "Plain (USA).nes"), NesTestRom.Build());
        using (var zip = ZipFile.Open(Path.Combine(_roms.Path, "zipped.zip"), ZipArchiveMode.Create))
        {
            zip.CreateEntry("readme.txt").Open().Dispose();
            using var entry = zip.CreateEntry("game.sfc").Open();
            entry.Write(TestRom.For(SystemId.Snes).Data);
        }
        var games = await Scan();
        Assert.Equal([SystemId.Nes, SystemId.Snes], games.Select(g => g.System).Order());
        Assert.Contains(games, g => g.Title == "Plain");
    }

    [Fact]
    public async Task Edits_survive_a_rescan_and_can_be_undone()
    {
        string path = _roms.File("Thing.nes", NesTestRom.Build());
        string id = (await Scan()).Single().Id;
        _db.Edit(id, "title", "My Name For It");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        Assert.Equal("My Name For It", (await Scan()).Single().Title);
        _db.UndoEdits(id);
        Assert.Equal("Thing", _db.Find(id)!.Title);
        Assert.Throws<ArgumentException>(() => _db.Edit(id, "path", "x"));
    }

    [Fact]
    public async Task A_moved_file_keeps_its_history_and_a_deleted_one_is_marked()
    {
        string path = _roms.File("Game.nes", NesTestRom.Build());
        string id = (await Scan()).Single().Id;
        _db.SetFavorite(id, true);
        _db.AddPlayTime(id, TimeSpan.FromMinutes(5));
        string moved = Path.Combine(_roms.Path, "Renamed.nes");
        File.Move(path, moved);
        var game = (await Scan()).Single();
        Assert.Equal((id, moved, true, false), (game.Id, game.Path, game.Favorite, game.Missing));
        Assert.Equal(TimeSpan.FromMinutes(5), game.PlayTime);
        File.Delete(moved);
        Assert.True((await Scan()).Single().Missing);
    }

    [Fact]
    public async Task Never_changes_the_files()
    {
        string path = _roms.File("Game.z64", TestRom.For(SystemId.N64).Data);
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        byte[] before = File.ReadAllBytes(path);
        await Scan();
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(path));
        Assert.Single(Directory.GetFileSystemEntries(_roms.Path));
    }

    [Fact]
    public async Task Games_with_the_same_title_stay_separate()
    {
        byte[] second = NesTestRom.Build();
        second[^1] = 1;
        Directory.CreateDirectory(Path.Combine(_roms.Path, "b"));
        _roms.File("Same.nes", NesTestRom.Build());
        File.WriteAllBytes(Path.Combine(_roms.Path, "b", "Same.nes"), second);
        var games = await Scan();
        Assert.Equal(2, games.Select(g => g.Id).Distinct().Count());
        Assert.All(games, g => Assert.Equal("Same", g.Title));
    }

    private sealed class FakeWeb(Func<string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly ConcurrentQueue<string> Urls = new();
        public int Busiest;
        private int _busy;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            int now = Interlocked.Increment(ref _busy);
            lock (Urls) Busiest = Math.Max(Busiest, now);
            Urls.Enqueue(Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri));
            Assert.StartsWith("RichEMU/", request.Headers.UserAgent.ToString());
            await Task.Delay(5, cancel);
            Interlocked.Decrement(ref _busy);
            return answer(Urls.Last());
        }
    }
    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);
    private static HttpResponseMessage Png() => new(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 0, 0, 0]) };
    private static HttpResponseMessage Wiki(string kind) => new(HttpStatusCode.OK)
        { Content = new StringContent($$"""{"title":"Some Page","description":"{{kind}}","extract":"All about it."}""") };

    private Game Known(string name)
    {
        _db.Save(new RomIdentity(SystemId.Snes, "snes-1", [], null, null), "/x", 1, 1, GameDatabase.DisplayTitle(name), new GameFacts(name, "", "", "", "", "", ""));
        return _db.Find("snes-1")!;
    }

    [Fact]
    public void Artwork_names_escape_symbols_and_fall_back_across_regions()
    {
        string[] names = [.. MetadataService.ArtNames("Q&A: Who? <1/2> (Europe) (Rev 1)")];
        Assert.Equal("Q_A_ Who_ _1_2_ (Europe) (Rev 1)", names[0]);
        Assert.Equal("Q_A_ Who_ _1_2_ (Europe)", names[1]);
        Assert.Contains("Q_A_ Who_ _1_2_ (USA)", names);
    }

    [Fact]
    public async Task Fetches_art_and_description_once_then_works_offline()
    {
        var web = new FakeWeb(url => url.Contains("wikipedia") ? Wiki("1991 video game") : url.EndsWith("(USA).png") ? Png() : NotFound());
        using var service = new MetadataService(Art, "1", web);
        Assert.True(await service.FetchAsync(Known("Game (Europe)"), _db, default));
        Assert.True(File.Exists(service.ArtPath("snes-1", ArtKind.Box)));
        var game = _db.Find("snes-1")!;
        Assert.Equal("All about it.", game.Description);
        Assert.Contains("CC BY-SA", game.DescriptionSource);
        int before = web.Urls.Count;
        Assert.True(await service.FetchAsync(game, _db, default));
        Assert.Equal(before, web.Urls.Count);
    }

    [Fact]
    public async Task Ignores_wikipedia_pages_about_something_else()
    {
        using var service = new MetadataService(Art, "1", new FakeWeb(url => url.Contains("(video") ? NotFound() : Wiki("Type of fruit")));
        Assert.Equal((MetadataService.Answer.Found, "", ""), await service.FindDescriptionAsync("Apple", default));
    }

    [Fact]
    public async Task A_network_failure_is_retried_later_not_remembered()
    {
        using (var broken = new MetadataService(Art, "1", new FakeWeb(_ => throw new HttpRequestException("offline"))))
            Assert.False(await broken.FetchAsync(Known("Game (USA)"), _db, default));
        Assert.Null(new MetadataService(Art, "1").BestArt("snes-1"));
        using var working = new MetadataService(Art, "1", new FakeWeb(url => url.Contains("wikipedia") ? Wiki("video game") : Png()));
        await working.FetchAsync(_db.Find("snes-1")!, _db, default);
        Assert.NotNull(working.BestArt("snes-1"));
    }

    [Fact]
    public async Task Makes_at_most_four_requests_at_a_time()
    {
        var web = new FakeWeb(_ => NotFound());
        using var service = new MetadataService(Art, "1", web);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => service.FindDescriptionAsync("Game " + i, default)));
        Assert.InRange(web.Busiest, 2, 4);
    }

    [Fact]
    public void Correcting_a_game_that_never_had_artwork_is_safe()
    {
        using var service = new MetadataService(Art, "1", new FakeWeb(_ => NotFound()));
        service.Forget("nes-never-seen");
    }

    [Fact]
    public async Task A_busy_site_skips_one_game_without_giving_up_on_the_rest()
    {
        using var service = new MetadataService(Art, "1", new FakeWeb(url => url.Contains("Named_Boxarts") ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : NotFound()));
        Assert.True(await service.FetchAsync(Known("Game (USA)"), _db, default));
        Assert.False(File.Exists(Path.Combine(Art, "snes-1", "Box.none"))); // so it's tried again next time
    }

    [Fact]
    public async Task Damaged_discs_never_stop_a_scan()
    {
        byte[] iso = PspTestDisc.Iso("ULUS10041", "x");
        var random = new Random(5);
        for (int i = 0; i < 60; i++)
        {
            byte[] bad = [.. iso];
            for (int k = 0; k < 40; k++) bad[random.Next(16 * 2048, 21 * 2048)] = (byte)random.Next(256);
            bad[19 * 2048 + random.Next(4)] = 0xFF;
            _roms.File($"bad{i}.iso", i % 2 == 0 ? bad : PspTestDisc.Cso(bad));
        }
        _roms.File("good.nes", NesTestRom.Build());
        Assert.Contains(await Scan(), g => g.System == SystemId.Nes);
    }

    [Fact]
    public void Interleaved_genesis_dumps_are_straightened_for_the_engine()
    {
        byte[] rom = TestRom.For(SystemId.Genesis).Data;
        var smd = new byte[512 + rom.Length];
        for (int i = 0; i < rom.Length; i++) smd[512 + i / 16384 * 16384 + i % 16384 / 2 + (i % 2 == 0 ? 8192 : 0)] = rom[i];
        string path = _roms.File("a.smd", smd);
        string ready = RomIdentifier.ForEngine(path, SystemId.Genesis, "genesis-1", Path.Combine(_data.Path, "cache"));
        Assert.Equal(rom, File.ReadAllBytes(ready));
        Assert.Equal(rom, RomIdentifier.ReadCartridge(path, SystemId.Genesis));
        string plain = _roms.File("b.md", rom);
        Assert.Equal(plain, RomIdentifier.ForEngine(plain, SystemId.Genesis, "genesis-1", _data.Path));
    }

    [Fact]
    public async Task Finds_psp_homebrew_programs()
    {
        _roms.File("My Homebrew.elf", PspTestProgram.Build());
        var game = Assert.Single(await Scan());
        Assert.Equal((SystemId.Psp, "My Homebrew"), (game.System, game.Title));
    }

    [Fact]
    public async Task The_address_of_the_box_art_is_found_once_and_remembered()
    {
        var web = new FakeWeb(url => url.EndsWith("Named_Boxarts/Game (USA).png") ? new HttpResponseMessage { Content = new StringContent("Game (Europe).png") } : url.EndsWith("Named_Boxarts/Game (Europe).png") ? Png() : NotFound());
        using var service = new MetadataService(Art, "1", web);
        var game = Known("Game (USA)");
        string? address = await service.FindBoxAddressAsync(game, default);
        Assert.EndsWith("/Named_Boxarts/Game%20%28Europe%29.png", address);
        int asked = web.Urls.Count;
        Assert.Equal(address, await service.FindBoxAddressAsync(game, default));
        Assert.Equal(asked, web.Urls.Count);
        service.Forget(game.Id); // matched to another game
        Assert.NotNull(await service.FindBoxAddressAsync(game, default));
        Assert.True(web.Urls.Count > asked);
    }

    [Fact]
    public async Task Follows_artwork_that_points_to_another_file_and_uses_the_second_site_when_needed()
    {
        static HttpResponseMessage Text(string t) => new(HttpStatusCode.OK) { Content = new StringContent(t) };
        using (var service = new MetadataService(Art, "1", new FakeWeb(url =>
            url.EndsWith("Named_Boxarts/Game (USA).png") ? Text("Game (Europe).png") : url.EndsWith("Named_Boxarts/Game (Europe).png") ? Png() : NotFound())))
        {
            Assert.True(await service.FetchAsync(Known("Game (USA)"), _db, default));
            Assert.True(File.Exists(service.ArtPath("snes-1", ArtKind.Box)));
            service.Forget("snes-1");
        }
        using var second = new MetadataService(Art, "1", new FakeWeb(url => url.Contains("thumbnails.libretro.com") && url.EndsWith("Named_Boxarts/Game (USA).png") ? Png() : NotFound()));
        Assert.True(await second.FetchAsync(Known("Game (USA)"), _db, default));
        Assert.True(File.Exists(second.ArtPath("snes-1", ArtKind.Box)));
    }
}
