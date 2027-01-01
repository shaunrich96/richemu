using System.Buffers.Binary;
using System.Text;

namespace RichEmu.Tests.Engines;

/// <summary>A tiny PSP program of our own: counts frames at 0x08900000, cycles the screen color, and turns red while Cross is held.</summary>
public static class PspTestProgram
{
    public const uint CounterAddress = 0x900000; // RetroAchievements counts from 0x08000000
    private const uint Base = 0x08804000;
    private const int CodeAt = 0x200, Zero = 0, V0 = 2, A0 = 4, A1 = 5, A2 = 6, A3 = 7, T0 = 8, T1 = 9, T2 = 10, S0 = 16, S1 = 17, Ra = 31;

    public static byte[] Build()
    {
        // Layout inside the one segment: module info, import tables, then code.
        var image = new byte[0x800];
        void U32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at), value);
        (string Library, uint[] Functions)[] imports = [("sceDisplay", [0x0E20F177, 0x289D82FE, 0x984C27E7]), ("sceCtrl", [0x3A622550])];

        Encoding.ASCII.GetBytes("RichTest").CopyTo(image, 4);
        int table = 0x40, names = 0x80, ids = 0xC0, stubs = 0x100;
        U32(0x24, Base + 0x40); U32(0x28, Base + 0x40);                         // no exports
        U32(0x2C, Base + (uint)table); U32(0x30, Base + (uint)(table + imports.Length * 20));
        var calls = new List<uint>();
        foreach (var (library, functions) in imports)
        {
            Encoding.ASCII.GetBytes(library).CopyTo(image, names);
            U32(table, Base + (uint)names);
            U32(table + 4, 0x40010000);
            U32(table + 8, (uint)(5 | functions.Length << 16));
            U32(table + 12, Base + (uint)ids);
            U32(table + 16, Base + (uint)stubs);
            foreach (uint id in functions) { U32(ids, id); ids += 4; U32(stubs, 0x03E00008); calls.Add(Base + (uint)stubs); stubs += 8; }
            table += 20; names += 16;
        }

        var code = new List<uint>();
        uint I(int op, int rs, int rt, int imm) => (uint)(op << 26 | rs << 21 | rt << 16 | imm & 0xFFFF);
        void Li(int reg, uint value) { code.Add(I(15, 0, reg, (int)(value >> 16))); code.Add(I(13, reg, reg, (int)value)); }
        void Call(int function, params uint[] arguments)
        {
            for (int i = 0; i < arguments.Length; i++) Li(A0 + i, arguments[i]);
            code.Add(3u << 26 | calls[function] >> 2 & 0x3FFFFFF); code.Add(0);
        }
        Call(0, 0, 480, 272);                                                  // sceDisplaySetMode
        Li(S0, 0x08900000); code.Add(I(43, S0, Zero, 0));
        int loop = code.Count;
        code.Add(I(35, S0, V0, 0)); code.Add(I(9, V0, V0, 1)); code.Add(I(43, S0, V0, 0)); // counter++
        Call(3, 0x08900010, 1);                                                // sceCtrlPeekBufferPositive
        code.Add(I(35, S0, V0, 0)); code.Add(I(12, V0, T0, 0x0C)); code.Add((uint)(T0 << 16 | T0 << 11 | 12 << 6)); // green from the counter
        Li(T1, 0xFFFF0000); code.Add((uint)(T0 << 21 | T1 << 16 | T0 << 11 | 0x25)); // opaque blue (red is the low byte)
        code.Add(I(35, S0, T2, 0x14)); code.Add(I(12, T2, T2, 0x4000));        // Cross
        code.Add(I(4, T2, Zero, 3)); code.Add(0);
        Li(T0, 0xFF0000FF);                                                    // red
        Li(T1, 0x44000000); Li(T2, 0x44000000 + 512 * 272 * 4);
        code.Add(I(43, T1, T0, 0)); code.Add(I(9, T1, T1, 4)); code.Add(I(5, T1, T2, -3)); code.Add(0); // fill the screen
        Call(1, 0x44000000, 512, 3, 1);                                        // sceDisplaySetFrameBuf
        Call(2);                                                               // sceDisplayWaitVblankStart
        code.Add(I(4, Zero, Zero, loop - (code.Count + 1))); code.Add(0);
        for (int i = 0; i < code.Count; i++) U32(CodeAt + i * 4, code[i]);

        const int offset = 0x80;
        var elf = new byte[offset + image.Length];
        void E32(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(elf.AsSpan(at), value);
        byte[] id0 = [0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 1, 1];
        id0.CopyTo(elf, 0);
        E32(16, 2 | 8 << 16); E32(20, 1); E32(24, Base + CodeAt); E32(28, 52); E32(36, 0x10A23001); E32(40, 52 | 32 << 16); E32(44, 1 | 40 << 16);
        E32(52, 1); E32(56, offset); E32(60, Base); E32(64, offset); E32(68, (uint)image.Length); E32(72, (uint)image.Length); E32(76, 7); E32(80, 16);
        image.CopyTo(elf, offset);
        return elf;
    }
}
