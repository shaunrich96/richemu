namespace RichEmu.Tests.Engines;

public class DumpRoms
{
    /// <summary>Set RICHEMU_DUMP_ROMS to a folder to get the test programs as files for native/smoke.c.</summary>
    [Fact]
    public void Writes_test_programs_when_asked()
    {
        if (Environment.GetEnvironmentVariable("RICHEMU_DUMP_ROMS") is not { } folder) return;
        foreach (var system in new[] { Core.SystemId.Nes, Core.SystemId.Snes, Core.SystemId.Genesis, Core.SystemId.N64 })
        {
            var rom = TestRom.For(system);
            File.WriteAllBytes(Path.Combine(folder, system + rom.Extension), rom.Data);
        }
        File.WriteAllBytes(Path.Combine(folder, "LightGun.nes"), LightGunRom.Build(20, 12, showHits: true));
        File.WriteAllBytes(Path.Combine(folder, "Psp.elf"), PspTestProgram.Build());
    }
}
