using System.Buffers.Binary;
using System.Text;
using RichEmu.Core;

namespace RichEmu.Tests.Engines;

/// <summary>
/// Tiny programs of our own, one per cartridge system. Every frame each one adds 1 to a counter in memory
/// and in its battery save and cycles the screen color; holding one button turns the screen red.
/// </summary>
public sealed record TestRom(SystemId System, string Extension, byte[] Data, EmuButton RedButton,
    uint CounterAddress, double MinAspect, bool Audible)
{
    /// <summary>How many frames pass before the program runs: a disc takes a while to load.</summary>
    public int Loading => System == SystemId.Saturn ? 40 : 0;

    public static TestRom For(SystemId system) => system switch
    {
        SystemId.Nes => new(system, ".nes", NesTestRom.Build(), EmuButton.A, 0x10, 1.1, true),
        SystemId.Snes => new(system, ".sfc", Snes(), EmuButton.A, 0x10, 1.1, false),
        SystemId.Genesis => new(system, ".md", Genesis(), EmuButton.B, 0x10, 1.1, true),
        SystemId.N64 => new(system, ".z64", N64(), EmuButton.A, 0x1000, 1.1, false),
        SystemId.GameBoy => new(system, ".gb", GameBoy(color: false), EmuButton.A, 0xC010, 1.1, true),
        SystemId.GameBoyColor => new(system, ".gbc", GameBoy(color: true), EmuButton.A, 0xC010, 1.1, true),
        SystemId.Gba => new(system, ".gba", Program("Gba.gba"), EmuButton.A, 0x10, 1.1, true),
        SystemId.Ds => new(system, ".nds", Program("Ds.nds"), EmuButton.A, 0x10, 0.6, true),
        SystemId.Ps1 => new(system, ".bin", Program("Ps1.bin"), EmuButton.A, 0x1F0010, 1.1, true),
        SystemId.Saturn => new(system, ".iso", Program("Saturn.iso"), EmuButton.A, 0x150013, 1.1, true),
        SystemId.Dreamcast => new(system, ".chd", Program("Dreamcast.chd"), EmuButton.A, 0x200010, 1.1, true),
        SystemId.GameCube => new(system, ".iso", Program("GameCube.iso"), EmuButton.A, 0x200013, 1.1, true),
        _ => throw new ArgumentOutOfRangeException(nameof(system)),
    };

    /// <summary>A program built from tests/programs.</summary>
    public static byte[] Program(string name)
    {
        using var file = typeof(TestRom).Assembly.GetManifestResourceStream(name)!;
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static byte[] GameBoy(bool color)
    {
        byte[] code =
        [
            0xF3, 0x3E, 0x0A, 0xEA, 0x00, 0x00,                    // interrupts off, battery RAM on
            0x3E, 0x80, 0xE0, 0x26, 0x3E, 0x77, 0xE0, 0x24, 0x3E, 0xFF, 0xE0, 0x25,
            0x3E, 0x80, 0xE0, 0x11, 0x3E, 0xF0, 0xE0, 0x12, 0x3E, 0x00, 0xE0, 0x13, 0x3E, 0x87, 0xE0, 0x14, // tone
            0xAF, 0xEA, 0x10, 0xC0,                                // counter = 0
            0x3E, 0x91, 0xE0, 0x40,                                // screen on
            // loop:
            0xF0, 0x44, 0xFE, 0x90, 0x20, 0xFA,                    // wait for vblank
            0x21, 0x10, 0xC0, 0x34, 0x7E, 0xEA, 0x00, 0xA0, 0x47,  // counter++, copy to battery RAM and B
            0x3E, 0x10, 0xE0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0xCB, 0x47, 0x28, 0x11, // A held? -> held
            0x78, 0x0F, 0x0F, 0xE6, 0x03, 0xC6, 0x7C, 0x5F, 0x16, 0x00, // color: blue with a little green
            0x78, 0x0F, 0x0F, 0xE6, 0x01, 0x18, 0x06,              // shade: one of the two lightest (the jump skips held)
            0x11, 0x00, 0x1F, 0x3E, 0x03, 0x00,                    // held: red, or the darkest shade
            0xE0, 0x47, 0x3E, 0x80, 0xE0, 0x68, 0x7A, 0xE0, 0x69, 0x7B, 0xE0, 0x69, // (registers the other model ignores)
            0xF0, 0x44, 0xFE, 0x90, 0x28, 0xFA, 0x18, 0x00,        // wait for vblank to pass (patched below) JR loop
        ];
        const int loop = 46;
        code[^1] = (byte)(loop - code.Length);

        var rom = new byte[0x8000];
        byte[] start = [0x00, 0xC3, 0x50, 0x01, 0xCE, 0xED, 0x66, 0x66]; // jump to the program; the first bytes of the mark every game carries
        start.CopyTo(rom, 0x100);
        Encoding.ASCII.GetBytes("RICHEMU").CopyTo(rom, 0x134);
        rom[0x143] = color ? (byte)0xC0 : (byte)0;
        (rom[0x147], rom[0x149]) = (0x1B, 0x02);                   // battery, 8 KB save
        int check = 0;
        for (int i = 0x134; i < 0x14D; i++) check = check - rom[i] - 1;
        rom[0x14D] = (byte)check;
        code.CopyTo(rom, 0x150);
        return rom;
    }

    private static byte[] Snes()
    {
        byte[] code =
        [
            0x78, 0x18, 0xFB, 0xE2, 0x30,                          // SEI, native mode, 8-bit registers
            0xA9, 0x8F, 0x8D, 0x00, 0x21,                          // screen off
            0x9C, 0x05, 0x21, 0x9C, 0x06, 0x21, 0x9C, 0x2C, 0x21, 0x9C, 0x2D, 0x21,
            0x9C, 0x30, 0x21, 0x9C, 0x31, 0x21, 0x9C, 0x33, 0x21,
            0xA9, 0x01, 0x8D, 0x00, 0x42,                          // read controllers automatically
            0xA9, 0x0F, 0x8D, 0x00, 0x21,                          // screen on
            // loop:
            0xAD, 0x12, 0x42, 0x30, 0xFB,                          // wait for the end, then the start, of vblank
            0xAD, 0x12, 0x42, 0x10, 0xFB,
            0xA2, 0xFF, 0xCA, 0xD0, 0xFD,                          // short delay
            0xAD, 0x12, 0x42, 0x29, 0x01, 0xD0, 0xF9,              // wait for the controller read
            0xE6, 0x10, 0xA5, 0x10, 0x8F, 0x00, 0x00, 0x70,        // counter++, copy to battery RAM
            0x9C, 0x21, 0x21,                                      // color 0
            0xAD, 0x18, 0x42, 0x30, 0x15,                          // A held? -> red
            0xA5, 0x10, 0x4A, 0x4A, 0x29, 0x03, 0x0A, 0x0A, 0x0A, 0x0A, 0x0A,
            0x8D, 0x22, 0x21, 0xA9, 0x7C, 0x8D, 0x22, 0x21,        // blue with a little green
            0x80, 0xCB,                                            // (patched below) BRA loop
            0xA9, 0x1F, 0x8D, 0x22, 0x21, 0x9C, 0x22, 0x21,        // red:
            0x80, 0x00,                                            // (patched below) BRA loop
        ];
        const int loop = 41;
        int second = code.Length - 2, first = code.Length - 12;
        code[first + 1] = (byte)(loop - (first + 2));
        code[second + 1] = (byte)(loop - (second + 2));

        var rom = new byte[0x8000];
        code.CopyTo(rom, 0);
        Encoding.ASCII.GetBytes("RICHEMU TEST         ").CopyTo(rom, 0x7FC0);
        byte[] header = [0x20, 0x02, 0x05, 0x03, 0x01, 0x33, 0x00];  // LoROM, battery, 32 KB, 8 KB save, USA
        header.CopyTo(rom, 0x7FD5);
        for (int vector = 0x7FE4; vector < 0x8000; vector += 2) (rom[vector], rom[vector + 1]) = (0x00, 0x80);
        (rom[0x7FDC], rom[0x7FDD], rom[0x7FDE], rom[0x7FDF]) = (0xFF, 0xFF, 0, 0);
        int sum = rom.Sum(b => b) & 0xFFFF;
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x7FDE), (ushort)sum);
        BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x7FDC), (ushort)~sum);
        return rom;
    }

    private static byte[] Genesis()
    {
        ushort[] code =
        [
            0x46FC, 0x2700,                                        // interrupts off
            0x41F9, 0x00C0, 0x0004, 0x43F9, 0x00C0, 0x0000,        // a0 = video control, a1 = video data
            0x30BC, 0x8004, 0x30BC, 0x8144, 0x30BC, 0x8700, 0x30BC, 0x8F02,
            0x13FC, 0x0040, 0x00A1, 0x0009, 0x13FC, 0x0040, 0x00A1, 0x0003,
            0x13FC, 0x008E, 0x00C0, 0x0011, 0x13FC, 0x000F, 0x00C0, 0x0011, 0x13FC, 0x0090, 0x00C0, 0x0011, // tone
            // loop:
            0x3010, 0x0800, 0x0003, 0x66F8,                        // wait for the end, then the start, of vblank
            0x3010, 0x0800, 0x0003, 0x67F8,
            0x5279, 0x00FF, 0x0010, 0x3239, 0x00FF, 0x0010,        // counter++
            0x13FC, 0x0001, 0x00A1, 0x30F1, 0x13C1, 0x0020, 0x0001, // copy to battery RAM
            0x1439, 0x00A1, 0x0003, 0x0802, 0x0004, 0x670E,        // B held? -> red
            0xE449, 0x0241, 0x0003, 0xEB49, 0x0041, 0x0800, 0x6004, // blue with a little green
            0x323C, 0x000E,                                        // red:
            0x20BC, 0xC000, 0x0000, 0x3281,                        // write color 0
            0x6000, 0x0000,                                        // (patched below) BRA loop
        ];
        const int loop = 28;
        code[^1] = (ushort)(short)((loop - (code.Length - 1)) * 2);
        return GenesisCartridge(code);
    }

    /// <summary>Reads the first controller the way 6-button games do and stores the eight bytes it got at 0x20, once per frame.</summary>
    public static byte[] GenesisSixButtons() => GenesisCartridge(
    [
        0x46FC, 0x2700, 0x41F9, 0x00C0, 0x0004, 0x30BC, 0x8004, 0x30BC, 0x8144, // interrupts off, a0 = video control, screen on
        0x13FC, 0x0040, 0x00A1, 0x0009, 0x45F9, 0x00A1, 0x0003, 0x14BC, 0x0040, // the select line is ours, a2 = controller
        // loop:
        0x3010, 0x0800, 0x0003, 0x66F8,                        // wait for the end, then the start, of vblank
        0x3010, 0x0800, 0x0003, 0x67F8,
        0x5279, 0x00FF, 0x0010, 0x47F9, 0x00FF, 0x0020, 0x7603, // counter++, a3 = results, four rounds
        0x14BC, 0x0040, 0x4E71, 0x4E71, 0x16D2,                // select on, read
        0x14BC, 0x0000, 0x4E71, 0x4E71, 0x16D2, 0x51CB, 0xFFEA, // select off, read, next round
        0x14BC, 0x0040, 0x6000, 0xFFC4,                        // select on, back to loop
    ]);

    private static byte[] GenesisCartridge(ushort[] code)
    {
        var rom = new byte[0x20000];
        BinaryPrimitives.WriteUInt32BigEndian(rom, 0x00FFFE00);
        for (int vector = 4; vector < 0x100; vector += 4) BinaryPrimitives.WriteUInt32BigEndian(rom.AsSpan(vector), 0x200);
        rom.AsSpan(0x100, 0x100).Fill((byte)' ');
        Encoding.ASCII.GetBytes("SEGA MEGA DRIVE ").CopyTo(rom, 0x100);
        Encoding.ASCII.GetBytes("RICHEMU TEST").CopyTo(rom, 0x150);
        Encoding.ASCII.GetBytes("JUE").CopyTo(rom, 0x1F0);
        byte[] battery = [(byte)'R', (byte)'A', 0xF8, 0x20, 0x00, 0x20, 0x00, 0x01, 0x00, 0x20, 0x3F, 0xFF];
        battery.CopyTo(rom, 0x1B0);
        for (int i = 0; i < code.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(rom.AsSpan(0x200 + i * 2), code[i]);
        return rom;
    }

    private static byte[] N64()
    {
        const int zero = 0, v0 = 2, t0 = 8, t1 = 9, t2 = 10, t3 = 11, t4 = 12, s0 = 16;
        var code = new List<uint>();
        uint I(int op, int rs, int rt, int imm) => (uint)(op << 26 | rs << 21 | rt << 16 | imm & 0xFFFF);
        void Li(int reg, uint value) { code.Add(I(15, 0, reg, (int)(value >> 16))); code.Add(I(13, reg, reg, (int)value)); }
        void Sw(int reg, int offset, int at) => code.Add(I(43, at, reg, offset));
        void Lw(int reg, int offset, int at) => code.Add(I(35, at, reg, offset));
        void Nop() => code.Add(0);
        void Poke(uint address, uint value) { Li(t0, address); Li(t1, value); Sw(t1, 0, t0); }
        void WaitClear(uint address, int mask)
        {
            Li(t0, address);
            Lw(t1, 0, t0); code.Add(I(12, t1, t1, mask)); code.Add(I(5, t1, zero, -3)); Nop();
        }

        // Runs straight from the boot area of the cartridge.
        Poke(0xBFC007FC, 8);                                       // tell the security chip the boot finished
        uint[] video = [0x320E & ~0x3u | 2, 0x100000, 320, 2, 0, 0x03E52239, 525, 0xC15, 0x0C150C15, 0x006C02EC, 0x002501FF, 0x000E0204, 0x200, 0x400];
        for (int i = 0; i < video.Length; i++) if (i != 4) Poke(0xA4400000 + (uint)i * 4, video[i]);
        uint[] joypad = [0xFF010401, 0xFFFFFFFF, 0xFE000000];      // "read controller 1"
        uint[] draw =
        [
            0xFF10013F, 0x00100000, 0xED000000, 0x005003C0,        // 16-bit 320-wide picture at 0x100000, full scissor
            0xEFB00000, 0x00000000, 0xF7000000, 0x00000000,        // fill mode, color (written each frame)
            0xF64FC3BC, 0x00000000, 0xE9000000, 0x00000000,        // fill the screen, finish
        ];
        for (int i = 0; i < draw.Length; i++) Poke(0xA0002000 + (uint)i * 4, draw[i]);
        Poke(0xA0001000, 0);
        uint[] cartridgeTiming = [0x05, 0x0C, 0x0D, 0x02];
        for (int i = 0; i < 4; i++) Poke(0xA4600024 + (uint)i * 4, cartridgeTiming[i]);

        int loop = code.Count;
        foreach (int branch in new[] { 4, 5 })                     // wait for line 0x1E0 to come round again
        {
            Li(t0, 0xA4400010); Lw(t1, 0, t0); code.Add(I(12, t1, t1, 0x3FE)); code.Add(I(11, t1, t1, 0x1E0));
            code.Add(I(branch, t1, zero, -4)); Nop();
        }
        Li(s0, 0xA0001000); Lw(v0, 0, s0); code.Add(I(9, v0, v0, 1)); Sw(v0, 0, s0);

        Poke(0xA4600000, 0x1000); Poke(0xA4600004, 0x08000000); Poke(0xA4600008, 7); // copy the counter to battery RAM
        WaitClear(0xA4600010, 3);

        for (int i = 0; i < 16; i++) Poke(0xA0003000 + (uint)i * 4, i < joypad.Length ? joypad[i] : i == 15 ? 1u : 0);
        Poke(0xA4800000, 0x3000); Poke(0xA4800010, 0x1FC007C0); WaitClear(0xA4800018, 3);
        Poke(0xA4800000, 0x3000); Poke(0xA4800004, 0x1FC007C0); WaitClear(0xA4800018, 3);

        code.Add(I(12, v0, t2, 0x0C)); code.Add((uint)(t2 << 16 | t2 << 11 | 5 << 6)); // green = counter bits
        Li(t3, 0x003F003F); code.Add((uint)(t2 << 16 | t4 << 11 | 16 << 6));           // blue, both halves
        code.Add((uint)(t2 << 21 | t4 << 16 | t2 << 11 | 0x25)); code.Add((uint)(t2 << 21 | t3 << 16 | t2 << 11 | 0x25));
        Li(t0, 0xA0003004); Lw(t1, 0, t0); code.Add((uint)(1 << 16 | 1 << 11 | 0));    // buttons are the top half
        code.Add(I(1, t1, 1, 3)); Nop();                           // A is the sign bit; not held -> skip
        Li(t2, 0xF801F801);                                        // red
        Li(t0, 0xA000201C); Sw(t2, 0, t0);
        Poke(0xA410000C, 0x1);                                     // commands come from main memory
        Poke(0xA4100000, 0x2000); Poke(0xA4100004, 0x2000 + (uint)draw.Length * 4);
        code.Add(I(4, zero, zero, loop - (code.Count + 1))); Nop();

        if (code.Count * 4 > 0xFC0) throw new InvalidOperationException("N64 test program is too long");
        var rom = new byte[0x100000];
        uint[] header = [0x80371240, 0x0000000F, 0x80001000, 0x00001444];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteUInt32BigEndian(rom.AsSpan(i * 4), header[i]);
        Encoding.ASCII.GetBytes("RICHEMU TEST        ").CopyTo(rom, 0x20);
        byte[] id = [(byte)'N', (byte)'E', (byte)'D', (byte)'E', 0x30]; // homebrew header: battery RAM
        id.CopyTo(rom, 0x3B);
        for (int i = 0; i < code.Count; i++) BinaryPrimitives.WriteUInt32BigEndian(rom.AsSpan(0x40 + i * 4), code[i]);
        return rom;
    }
}
