using RichEmu.Core;
using RichEmu.Core.Storage;
using RichEmu.Tests.Engines;

namespace RichEmu.Tests.Storage;

public sealed class SaveSyncTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly string _cloud;
    private readonly Computer _a, _b;

    public SaveSyncTests()
    {
        _cloud = Directory.CreateDirectory(Path.Combine(_folder.Path, "cloud")).FullName;
        (_a, _b) = (new(_folder.Path, "a", _cloud), new(_folder.Path, "b", _cloud));
    }
    public void Dispose() => _folder.Dispose();

    /// <summary>One of the person's computers.</summary>
    private sealed class Computer(string root, string name, string cloud)
    {
        public AppPaths Paths { get; } = new(Path.Combine(root, name));
        public SaveStore Saves => new(Paths.Saves);
        public SaveSync Sync => new(Paths, cloud);
        public SyncReport Run() => Sync.Run();
        public void Play(byte progress, string game = "zelda") => Saves.Write(game, [progress]);
        public byte[] Save => Saves.Read("zelda");
        public SaveUnit Unit(string key = "battery/zelda") => SaveUnit.FromKey(Paths, key)!;
        public string Write(string path, string text)
        {
            path = Path.Combine(Paths.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }
        public string? Text(string path) => File.Exists(Path.Combine(Paths.Root, path)) ? File.ReadAllText(Path.Combine(Paths.Root, path)) : null;
    }

    private byte[][] Backups(string key = "battery/zelda") => [.. Directory.GetFiles(Path.Combine(_cloud, key), "*.zip").Order().Select(Content)];
    private static byte[] Content(string backup)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(backup);
        using var from = zip.Entries.First(e => e.FullName.StartsWith("files/")).Open();
        var memory = new MemoryStream();
        from.CopyTo(memory);
        return memory.ToArray();
    }

    [Fact]
    public void Progress_goes_back_and_forth_between_two_computers()
    {
        for (byte i = 1; i < 9; i += 2)
        {
            _a.Play(i);
            Assert.Equal(1, _a.Run().Sent);
            Assert.Equal(1, _b.Run().Received);
            Assert.Equal([i], _b.Save);
            _b.Play((byte)(i + 1));
            Assert.Equal(1, _b.Run().Sent);
            Assert.Equal(1, _a.Run().Received);
            Assert.Equal([(byte)(i + 1)], _a.Save);
        }
        var quiet = _a.Run();
        Assert.Equal((0, 0, 0, 0), (quiet.Sent, quiet.Received, quiet.Conflicts.Count, quiet.Problems.Count));
        Assert.Equal(8, Backups().Length);
    }

    [Fact]
    public void Several_steps_ahead_are_caught_up_with_at_once()
    {
        _a.Play(1); _a.Run(); _b.Run();
        for (byte i = 2; i < 30; i++) { _a.Play(i); _a.Run(); }
        Assert.Equal(SaveSync.Kept, Backups().Length); // the one that b has was cleared away
        Assert.Equal(1, _b.Run().Received);
        Assert.Equal([29], _b.Save);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_both_changed_nothing_is_replaced_until_someone_chooses(bool chooseOther)
    {
        _a.Play(1); _a.Run(); _b.Run();
        _a.Play(2); _b.Play(3);
        Assert.Empty(_a.Run().Conflicts);
        var conflict = Assert.Single(_b.Run().Conflicts);
        Assert.Equal(2, conflict.Choices.Count);
        Assert.Equal([3], _b.Save);
        Assert.Single(_a.Run().Conflicts);
        Assert.Equal([2], _a.Save);
        Assert.Equal(new byte[] { 1, 2, 3 }, Backups().Select(b => b[0]).Order());

        // Both can still be played; each goes on from its own.
        _b.Play(4); _b.Run();
        conflict = Assert.Single(_b.Run().Conflicts);
        Assert.Equal([4], _b.Save);
        var chosen = chooseOther ? conflict.Choices.Single(c => c != conflict.Here) : conflict.Here!;
        Assert.True(_b.Sync.Use(conflict.Unit, chosen));
        byte expected = (byte)(chooseOther ? 2 : 4);
        Assert.Equal([expected], _b.Save);
        foreach (var computer in new[] { _a, _b, _a })
        {
            Assert.Empty(computer.Run().Conflicts);
            Assert.Equal([expected], computer.Save);
        }
        Assert.Superset(new HashSet<byte> { 1, 2, 3, 4 }, Backups().Select(b => b[0]).ToHashSet());
    }

    [Fact]
    public void Saves_from_before_syncing_began_are_kept_from_both_computers()
    {
        _a.Play(1); _b.Play(2);
        _a.Run();
        var conflict = Assert.Single(_b.Run().Conflicts);
        Assert.Equal((1, 2), (_a.Save[0], _b.Save[0]));
        Assert.Equal(2, conflict.Choices.Count);
    }

    [Fact]
    public void The_same_save_on_both_computers_is_no_conflict()
    {
        _a.Play(7); _b.Play(7);
        _a.Run();
        Assert.Empty(_b.Run().Conflicts);
        _b.Play(8); _b.Run();
        Assert.Equal(1, _a.Run().Received);
        Assert.Equal([8], _a.Save);
    }

    [Fact]
    public void The_same_save_backed_up_by_both_at_once_is_no_conflict()
    {
        // Neither has the other's backup yet.
        string other = Directory.CreateDirectory(Path.Combine(_folder.Path, "late")).FullName;
        _a.Play(7); _b.Play(7);
        _a.Run();
        new SaveSync(_b.Paths, other).Run();
        foreach (string file in Directory.GetFiles(Path.Combine(other, "battery", "zelda"))) File.Copy(file, Path.Combine(_cloud, "battery", "zelda", Path.GetFileName(file)));
        _a.Play(8);
        Assert.Empty(_a.Run().Conflicts);
        Assert.Empty(_b.Run().Conflicts);
        Assert.Equal([8], _b.Save);
    }

    [Fact]
    public void Backups_arriving_in_any_order_lose_nothing()
    {
        _a.Play(1); _a.Run(); _b.Run();
        string place = Path.Combine(_cloud, "battery", "zelda"), away = Directory.CreateDirectory(Path.Combine(_folder.Path, "away")).FullName;
        _a.Play(2); _a.Run(); _a.Play(3); _a.Run();
        // The one in between is not here yet.
        string middle = Directory.GetFiles(place).Order().ElementAt(1);
        File.Move(middle, Path.Combine(away, Path.GetFileName(middle)));
        _b.Run();
        Assert.Contains(_b.Save[0], new byte[] { 1, 3 });
        File.Move(Path.Combine(away, Path.GetFileName(middle)), middle);
        Assert.Empty(_b.Run().Conflicts);
        Assert.Equal([3], _b.Save);
        Assert.Equal(3, Backups().Length);
    }

    [Fact]
    public void A_damaged_or_half_arrived_backup_is_not_used()
    {
        _a.Play(1); _a.Run(); _b.Run();
        _a.Play(2); _a.Run();
        string newest = Directory.GetFiles(Path.Combine(_cloud, "battery", "zelda")).Order().Last();
        byte[] whole = File.ReadAllBytes(newest);
        File.WriteAllBytes(newest, whole[..(whole.Length / 2)]);
        Assert.Equal(["battery/zelda"], _b.Run().Problems);
        Assert.Equal([1], _b.Save);
        File.WriteAllBytes(newest, whole);
        Assert.Empty(_b.Run().Problems);
        Assert.Equal([2], _b.Save);
    }

    [Fact]
    public void Nothing_is_replaced_while_a_game_runs()
    {
        _a.Play(1); _a.Run(); _b.Run();
        _a.Play(2); _a.Run();
        using (SaveLock.ForGame(_b.Paths, TimeSpan.Zero))
        using (var second = SaveLock.ForGame(_b.Paths, TimeSpan.Zero))
        {
            Assert.NotNull(second);
            Assert.Equal(SyncOutcome.Busy, _b.Run().Outcome);
            Assert.Equal([1], _b.Save);
        }
        Assert.Equal(1, _b.Run().Received);
    }

    [Fact]
    public void A_save_deleted_here_stays_everywhere_else_and_can_be_brought_back()
    {
        _a.Play(1); _a.Run(); _b.Run();
        File.Delete(_a.Saves.SavePath("zelda"));
        Assert.Equal(0, _a.Run().Received);
        Assert.Empty(_a.Save);
        _b.Run();
        Assert.Equal([1], _b.Save);
        Assert.True(_a.Sync.Use(_a.Unit(), _a.Sync.Versions(_a.Unit())[0]));
        Assert.Equal([1], _a.Save);
    }

    [Fact]
    public void A_new_computer_gets_everything()
    {
        _a.Play(1); _a.Play(5, "mario");
        _a.Saves.WriteState("mario", 3, [1, 2, 3], [4]);
        _a.Run();
        Assert.Equal(3, _b.Run().Received);
        Assert.Equal([5], _b.Saves.Read("mario"));
        Assert.Equal([1, 2, 3], _b.Saves.ReadState("mario", 3));
        // The time shown for a save state is when it was made, not when it arrived.
        Assert.Equal(_a.Saves.States("mario")[3]!.Saved, _b.Saves.States("mario")[3]!.Saved);
    }

    [Fact]
    public void An_earlier_save_can_be_brought_back_and_then_goes_everywhere()
    {
        for (byte i = 1; i < 5; i++) { _a.Play(i); _a.Run(); }
        _b.Run();
        _a.Play(9); // not backed up yet
        var second = _a.Sync.Versions(_a.Unit())[^2];
        Assert.True(_a.Sync.Use(_a.Unit(), second));
        Assert.Equal([2], _a.Save);
        Assert.Contains(Backups(), b => b[0] == 9);
        _b.Run(); _a.Run();
        Assert.Equal((2, 2), (_a.Save[0], _b.Save[0]));
    }

    [Fact]
    public void Emptied_or_missing_folders_never_empty_this_computer()
    {
        _a.Play(1); _a.Run();
        Directory.Delete(_cloud, recursive: true);
        Assert.Equal(SyncOutcome.FolderMissing, _a.Run().Outcome);
        Assert.False(Directory.Exists(_cloud));
        Directory.CreateDirectory(_cloud);
        Assert.Equal(1, _a.Run().Sent);
        Assert.Equal([1], _a.Save);
    }

    [Fact]
    public void Changing_to_another_folder_does_not_mistake_its_saves_for_newer_ones()
    {
        string old = Directory.CreateDirectory(Path.Combine(_folder.Path, "old")).FullName;
        var elsewhere = new SaveSync(_b.Paths, old);
        for (byte i = 10; i < 15; i++) { _b.Play(i); elsewhere.Run(); }
        _a.Play(1); _a.Run();
        Assert.Single(new SaveSync(_a.Paths, old).Run().Conflicts);
        Assert.Equal([1], _a.Save);
    }

    [Fact]
    public void Replacing_that_was_cut_short_is_finished()
    {
        string dir = "psp/PSP/SAVEDATA/ULUS10041DATA00";
        _a.Write($"{dir}/DATA.BIN", "one"); _a.Write($"{dir}/PARAM.SFO", "one"); _a.Write($"{dir}/OLD.BIN", "one");
        _a.Run(); _b.Run();
        _a.Write($"{dir}/DATA.BIN", "two"); _a.Write($"{dir}/PARAM.SFO", "two"); File.Delete(Path.Combine(_a.Paths.Root, dir, "OLD.BIN"));
        _a.Run();
        // The second file can't be replaced: a folder is in the way, as an open file would be on Windows.
        string blocked = Path.Combine(_b.Paths.Root, dir, "PARAM.SFO");
        File.Delete(blocked);
        string state = Path.Combine(_b.Paths.Sync, "saves.json"), before = File.ReadAllText(state);
        File.WriteAllText(blocked, "one");
        File.SetLastWriteTimeUtc(blocked, DateTime.UtcNow.AddHours(-1));
        // Make the same state that a power cut leaves: fetched and begun, first file moved.
        string incoming = Directory.CreateDirectory(Path.Combine(_b.Paths.Sync, "incoming")).FullName;
        var version = _a.Sync.Versions(_a.Unit("psp/ULUS10041DATA00"))[0];
        File.WriteAllText(Path.Combine(incoming, "1"), "two");
        File.WriteAllText(Path.Combine(_b.Paths.Root, dir, "DATA.BIN"), "two");
        File.WriteAllText(Path.Combine(_b.Paths.Sync, "arrival.json"), $$"""{"Folder":"","Key":"psp/ULUS10041DATA00","Base":{"Id":"{{version.Id}}","Step":{{version.Step}},"Content":"{{version.Content}}"},"Files":["DATA.BIN","PARAM.SFO"]}""");

        using (SaveLock.ForGame(_b.Paths, TimeSpan.Zero)) Assert.False(SaveSync.FinishArrival(_b.Paths));
        Assert.True(SaveSync.FinishArrival(_b.Paths));
        Assert.Equal(("two", "two", null), (_b.Text($"{dir}/DATA.BIN"), _b.Text($"{dir}/PARAM.SFO"), _b.Text($"{dir}/OLD.BIN")));
        var report = _b.Run();
        Assert.Equal((0, 0, 0), (report.Sent, report.Received, report.Conflicts.Count));
    }

    [Theory]
    [InlineData("psp/PSP/SAVEDATA/ULUS10041DATA00", "psp/ULUS10041DATA00", SystemId.Psp)]
    [InlineData("engines/ps2/memcards/Card1.ps2/BASLUS-20312", "ps2-card1/BASLUS-20312", SystemId.Ps2)]
    [InlineData("engines/ps3/dev_hdd0/home/00000001/savedata/BLUS30001-1", "ps3/BLUS30001-1", SystemId.Ps3)]
    [InlineData("engines/vita/fs/ux0/user/00/savedata/PCSE00001", "vita/PCSE00001", SystemId.Vita)]
    public void Consoles_that_keep_folders_are_covered(string path, string key, SystemId system)
    {
        _a.Write($"{path}/DATA", "x"); _a.Write($"{path}/sub/MORE", "y");
        _a.Run(); _b.Run();
        Assert.Equal(("x", "y"), (_b.Text($"{path}/DATA"), _b.Text($"{path}/sub/MORE")));
        var unit = Assert.Single(SaveUnit.Local(_b.Paths));
        Assert.Equal(key, unit.Key);
        Assert.True(unit.MayBeUsedBy("any", system));
        Assert.False(unit.MayBeUsedBy("any", SystemId.Nes));
    }

    [Fact]
    public void A_PS2_save_brings_a_formatted_card_but_never_replaces_one()
    {
        const string card = "engines/ps2/memcards/Card1.ps2/";
        string format = "Sony PS2 Memory Card Format 1.2.0.0".PadRight(8192, '\0');
        _a.Write(card + "_pcsx2_superblock", format);
        _a.Write(card + "BASLUS-20312/save", "x"); _a.Write(card + "_pcsx2_deleted_BASLUS-1/save", "x");
        _a.Run(); _b.Run();
        Assert.Equal(format, _b.Text(card + "_pcsx2_superblock"));
        Assert.Null(_b.Text(card + "_pcsx2_deleted_BASLUS-1/save"));
        string mine = format.Replace("1.2.0.0", "1.1.0.0");
        _b.Write(card + "_pcsx2_superblock", mine);
        _a.Write(card + "BASLUS-20312/save", "xy");
        _a.Run(); _b.Run();
        Assert.Equal(("xy", mine), (_b.Text(card + "BASLUS-20312/save"), _b.Text(card + "_pcsx2_superblock")));
    }

    [Fact]
    public void An_Xbox_disk_travels_with_its_states_and_console()
    {
        _a.Write("engines/xbox/xbox-1.qcow2", "disk"); _a.Write("engines/xbox/eeprom.bin", "console a");
        _a.Saves.WriteState("xbox-1", 0, [1], [2]);
        _b.Write("engines/xbox/eeprom.bin", "console b");
        _a.Run();
        Assert.Equal(1, _b.Run().Received);
        Assert.Equal(("disk", "console a", "console b"), (_b.Text("engines/xbox/xbox-1.qcow2"), _b.Text("engines/xbox/xbox-1.eeprom.bin"), _b.Text("engines/xbox/eeprom.bin")));
        Assert.Equal([1], _b.Saves.ReadState("xbox-1", 0));
        Assert.Equal(0, _b.Run().Sent);
        Assert.Equal(["xbox/xbox-1"], SaveUnit.Local(_a.Paths).Select(u => u.Key));
    }

    [Fact]
    public void Discs_that_now_share_a_card_stay_joined_on_the_other_computer()
    {
        _a.Play(1, "ps1-disc1"); _a.Play(2, "ps1-disc2");
        _a.Run(); _b.Run();
        // What joining the cards does.
        _a.Play(3, "ps1-disc1");
        File.Move(_a.Saves.SavePath("ps1-disc2"), Path.Combine(_a.Paths.Saves, "ps1-disc2", "battery-before-sharing.sav"));
        _a.Write("saves/ps1-disc2/shared-card.txt", "ps1-disc1");
        Assert.Equal(2, _a.Run().Sent);
        _b.Run(); _a.Run(); _b.Run();
        Assert.Equal([3], _b.Saves.Read("ps1-disc1"));
        foreach (var computer in new[] { _a, _b })
        {
            Assert.Empty(computer.Saves.Read("ps1-disc2"));
            Assert.Equal("ps1-disc1", SaveUnit.CardOwner(computer.Paths, "ps1-disc2"));
        }
        Assert.Contains(Backups("battery/ps1-disc2"), b => b is [2]);
        Assert.True(_b.Unit("battery/ps1-disc1").MayBeUsedBy("ps1-disc2", SystemId.Ps1));
    }

    [Theory]
    [InlineData("battery/../x")]
    [InlineData("battery/a b")]
    [InlineData("psp/..")]
    [InlineData("psp/a\\b")]
    [InlineData("other/x")]
    [InlineData("state11/x")]
    [InlineData("ps3/.working_x")]
    public void Names_that_lead_elsewhere_are_refused(string key) => Assert.Null(SaveUnit.FromKey(_a.Paths, key));

    [Theory]
    [InlineData("../evil")]
    [InlineData("/etc/evil")]
    [InlineData("a/../../evil")]
    [InlineData("C:\\evil")]
    public void Files_outside_the_save_are_refused(string name) => Assert.Null(_a.Unit("psp/ULUS10041").Target(name));

    [Fact]
    public void Version_names_read_back()
    {
        var version = SaveVersion.Create(12, new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc), "0123456789abcdef", ["aaaaaaaaaaaa", "bbbbbbbbbbbb"]);
        var read = SaveVersion.Parse(version.FileName)!;
        Assert.Equal(version.FileName, read.FileName);
        Assert.Equal(version.Parents, read.Parents);
        Assert.Null(SaveVersion.Parse(version.FileName.Replace(".zip", " (1).zip")));
    }

    /// <summary>Three computers play, compare, get backups late and choose at random. Whatever was played must stay in a backup or in use, and all must agree in the end.</summary>
    [Fact]
    public void Random_use_never_loses_progress()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            string root = Directory.CreateDirectory(Path.Combine(_folder.Path, $"random{seed}")).FullName;
            // Each has its own copy of the folder, as with OneDrive, and files move between them one by one.
            var computers = Enumerable.Range(0, 3).Select(i => new Computer(root, $"pc{i}", Directory.CreateDirectory(Path.Combine(root, $"cloud{i}")).FullName)).ToList();
            string Place(int i) => Path.Combine(root, $"cloud{i}", "battery", "zelda");
            void Carry(bool all)
            {
                for (int from = 0; from < 3; from++) for (int to = 0; to < 3; to++)
                    if (from != to && Directory.Exists(Place(from))) foreach (string file in Directory.GetFiles(Place(from)))
                    {
                        string target = Path.Combine(Place(to), Path.GetFileName(file));
                        if (File.Exists(target) || !all && random.Next(3) == 0) continue;
                        Directory.CreateDirectory(Place(to));
                        File.Copy(file, target);
                    }
            }
            var tips = new Dictionary<int, byte>(); // progress not yet played on from
            byte next = 1;
            for (int turn = 0; turn < 25; turn++)
            {
                int i = random.Next(3);
                switch (random.Next(4))
                {
                    case 0: computers[i].Play(next++); tips[i] = computers[i].Save[0]; break;
                    case 1: Carry(all: false); break;
                    default:
                        byte[] before = computers[i].Save;
                        var report = computers[i].Run();
                        Assert.Empty(report.Problems);
                        if (before.Length > 0) Assert.Contains(Directory.GetFiles(Place(i)).Select(Content), c => c[0] == before[0]);
                        if (report.Conflicts.Count > 0 && random.Next(3) == 0) Assert.True(computers[i].Sync.Use(report.Conflicts[0].Unit, report.Conflicts[0].Choices[random.Next(report.Conflicts[0].Choices.Count)]));
                        break;
                }
            }
            for (int round = 0; round < 4; round++) { foreach (var c in computers) c.Run(); Carry(all: true); }
            var left = computers[0].Run().Conflicts;
            if (left.Count > 0) Assert.True(computers[0].Sync.Use(left[0].Unit, left[0].Choices[0]));
            Carry(all: true);
            foreach (var c in computers) Assert.Empty(c.Run().Conflicts);
            Assert.Single(computers.Select(c => c.Save.FirstOrDefault()).Distinct());
        }
    }
}
