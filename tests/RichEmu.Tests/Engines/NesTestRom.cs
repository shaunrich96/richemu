namespace RichEmu.Tests.Engines;

/// <summary>
/// A tiny NES program of our own. Every frame it counts up at $10 and in battery memory at $6000,
/// cycles the background color, and plays a tone. Holding A turns the screen red.
/// </summary>
public static class NesTestRom
{
    /// <param name="late">How many frames pass before the screen shows that A is held, as in most real games: 0 to 2.</param>
    public static byte[] Build(int late = 0)
    {
        var code = new List<byte>();
        void Emit(params byte[] bytes) => code.AddRange(bytes);
        void Store(byte value, ushort address) => Emit(0xA9, value, 0x8D, (byte)address, (byte)(address >> 8));
        void WaitForVblank() => Emit(0x2C, 0x02, 0x20, 0x10, 0xFB);         // BIT $2002 / BPL back

        Emit(0x78, 0xD8, 0xA2, 0xFF, 0x9A);                                 // SEI CLD LDX #$FF TXS
        Store(0, 0x2000); Store(0, 0x2001);
        WaitForVblank(); WaitForVblank();
        Store(0x01, 0x4015); Store(0xBF, 0x4000); Store(0xFD, 0x4002); Store(0x00, 0x4003);

        int loop = code.Count;
        WaitForVblank();
        Emit(0xE6, 0x10);                                                   // INC $10
        Emit(0xA5, 0x12, 0x85, 0x13, 0xA5, 0x11, 0x85, 0x12);               // what A was one and two frames ago
        Store(1, 0x4016); Store(0, 0x4016);
        Emit(0xAD, 0x16, 0x40, 0x29, 0x01, 0x85, 0x11);                     // LDA $4016 AND #1 STA $11
        Store(0x3F, 0x2006); Store(0x00, 0x2006);
        Emit(0xA5, 0x10, 0x4A, 0x4A, 0x29, 0x03, 0x09, 0x20);               // color = (counter/4 & 3) | $20, never red
        Emit(0xA6, (byte)(0x11 + late), 0xF0, 0x02, 0xA9, 0x16);                           // if A is held, color = red
        Emit(0x8D, 0x07, 0x20);                                             // STA $2007
        Store(0, 0x2006); Store(0, 0x2006);
        Emit(0xA5, 0x10, 0x8D, 0x00, 0x60);                                 // LDA $10 STA $6000
        int target = 0xC000 + loop;
        Emit(0x4C, (byte)target, (byte)(target >> 8));

        var bank = new byte[0x4000];
        code.CopyTo(bank);
        for (int vector = 0x3FFA; vector < 0x4000; vector += 2) (bank[vector], bank[vector + 1]) = (0x00, 0xC0);

        byte[] header = [0x4E, 0x45, 0x53, 0x1A, 2, 1, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0]; // MMC1 with battery
        return [.. header, .. bank, .. bank, .. new byte[0x2000]];
    }
}
