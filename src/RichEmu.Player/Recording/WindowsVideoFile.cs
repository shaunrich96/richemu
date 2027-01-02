using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RichEmu.Player.Recording;

/// <summary>An MP4 file written by Windows' own Media Foundation (H.264 and AAC), on the graphics card where it has an encoder.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsVideoFile : IVideoFile
{
    private const uint ApiVersion = 0x00020070;
    private nint _writer;
    private uint _video, _sound;

    public WindowsVideoFile(string path, int width, int height, double framesPerSecond)
    {
        try { Check(MFStartup(ApiVersion, 1)); }
        catch (DllNotFoundException) { throw NoEncoder(); }
        try
        {
            // An encoder on the graphics card can be missing, busy or refuse this size. Windows' own always works.
            try { Open(path, width, height, framesPerSecond, hardware: true); }
            catch (COMException) { Close(); Open(path, width, height, framesPerSecond, hardware: false); }
        }
        catch (Exception e)
        {
            Close();
            _ = MFShutdown();
            if (e is COMException { HResult: TypeNotFound or TransformNotFound or NotRegistered }) throw NoEncoder();
            throw;
        }
    }

    private static RecordingException NoEncoder() => new("Windows has no video encoder here. Windows N editions need the free Media Feature Pack from Settings > Optional features.");

    private void Open(string path, int width, int height, double framesPerSecond, bool hardware)
    {
        nint options = 0, pictureOut = 0, pictureIn = 0, soundOut = 0, soundIn = 0;
        try
        {
            Check(MFCreateAttributes(&options, 2));
            Set(options, EnableHardware, hardware ? 1u : 0);
            Set(options, ContainerType, Mp4);
            nint writer;
            fixed (char* name = path) Check(MFCreateSinkWriterFromURL(name, 0, options, &writer));
            _writer = writer;

            uint rate = (uint)Math.Round(framesPerSecond * 1000);
            void Picture(nint type, Guid format)
            {
                Set(type, MajorType, VideoType);
                Set(type, Subtype, format);
                Set(type, FrameSize, (ulong)width << 32 | (uint)height);
                Set(type, FrameRate, (ulong)rate << 32 | 1000);
                Set(type, PixelShape, 1UL << 32 | 1);
                Set(type, Interlacing, 2u); // none
                Set(type, ColorMatrix, 1u); Set(type, ColorPrimaries, 2u); Set(type, ColorCurve, 5u); Set(type, ColorRange, 2u); // BT.709, 16 to 235
            }
            Check(MFCreateMediaType(&pictureOut));
            Picture(pictureOut, H264);
            Set(pictureOut, Bitrate, (uint)Math.Clamp(width * height * framesPerSecond * 0.11, 2e6, 2e7));
            Set(pictureOut, Profile, 100u); // high
            Set(pictureOut, KeyPictures, (uint)Math.Round(framesPerSecond * 2)); // so that skipping through the video is quick
            uint stream;
            Check(((delegate* unmanaged<nint, nint, uint*, int>)Method(_writer, 3))(_writer, pictureOut, &stream));
            _video = stream;
            Check(MFCreateMediaType(&pictureIn));
            Picture(pictureIn, Nv12Format);
            Check(((delegate* unmanaged<nint, uint, nint, nint, int>)Method(_writer, 4))(_writer, _video, pictureIn, 0));

            void Sound(nint type, Guid format, uint bytesPerSecond)
            {
                Set(type, MajorType, AudioType);
                Set(type, Subtype, format);
                Set(type, BitsPerSample, 16u);
                Set(type, SamplesPerSecond, (uint)VideoRecorder.SampleRate);
                Set(type, Channels, 2u);
                Set(type, SoundBytesPerSecond, bytesPerSecond);
            }
            Check(MFCreateMediaType(&soundOut));
            Sound(soundOut, Aac, 24000);
            Check(((delegate* unmanaged<nint, nint, uint*, int>)Method(_writer, 3))(_writer, soundOut, &stream));
            _sound = stream;
            Check(MFCreateMediaType(&soundIn));
            Sound(soundIn, Pcm, VideoRecorder.SampleRate * 4);
            Set(soundIn, BlockAlignment, 4u);
            Set(soundIn, Independent, 1u);
            Check(((delegate* unmanaged<nint, uint, nint, nint, int>)Method(_writer, 4))(_writer, _sound, soundIn, 0));
            Check(((delegate* unmanaged<nint, int>)Method(_writer, 5))(_writer)); // BeginWriting
        }
        finally { Release(options); Release(pictureOut); Release(pictureIn); Release(soundOut); Release(soundIn); }
    }

    public void AddPicture(ReadOnlySpan<byte> nv12, long time, long duration) => Write(_video, nv12, time, duration);
    public void AddSound(ReadOnlySpan<short> stereo, long time, long duration) => Write(_sound, MemoryMarshal.AsBytes(stereo), time, duration);

    private void Write(uint stream, ReadOnlySpan<byte> data, long time, long duration)
    {
        nint buffer = 0, sample = 0;
        try
        {
            Check(MFCreateMemoryBuffer((uint)data.Length, &buffer));
            byte* target;
            Check(((delegate* unmanaged<nint, byte**, uint*, uint*, int>)Method(buffer, 3))(buffer, &target, null, null)); // Lock
            data.CopyTo(new Span<byte>(target, data.Length));
            Check(((delegate* unmanaged<nint, int>)Method(buffer, 4))(buffer)); // Unlock
            Check(((delegate* unmanaged<nint, uint, int>)Method(buffer, 6))(buffer, (uint)data.Length)); // SetCurrentLength
            Check(MFCreateSample(&sample));
            Check(((delegate* unmanaged<nint, nint, int>)Method(sample, 42))(sample, buffer)); // AddBuffer
            Check(((delegate* unmanaged<nint, long, int>)Method(sample, 36))(sample, time));
            Check(((delegate* unmanaged<nint, long, int>)Method(sample, 38))(sample, duration));
            Check(((delegate* unmanaged<nint, uint, nint, int>)Method(_writer, 6))(_writer, stream, sample)); // WriteSample
        }
        finally { Release(sample); Release(buffer); }
    }

    public void Finish() => Check(((delegate* unmanaged<nint, int>)Method(_writer, 11))(_writer));

    public void Dispose()
    {
        if (_writer == 0) return;
        Close();
        _ = MFShutdown();
    }

    private void Close() { Release(_writer); _writer = 0; }

    // ---- calling Media Foundation. The numbers are places in each object's table of methods, as in mfobjects.h and mfreadwrite.h.

    private static void* Method(nint instance, int index) => (*(void***)instance)[index];
    private static void Release(nint instance) { if (instance != 0) ((delegate* unmanaged<nint, uint>)Method(instance, 2))(instance); }
    private static void Set(nint attributes, Guid key, uint value) => Check(((delegate* unmanaged<nint, Guid*, uint, int>)Method(attributes, 21))(attributes, &key, value));
    private static void Set(nint attributes, Guid key, ulong value) => Check(((delegate* unmanaged<nint, Guid*, ulong, int>)Method(attributes, 22))(attributes, &key, value));
    private static void Set(nint attributes, Guid key, Guid value) => Check(((delegate* unmanaged<nint, Guid*, Guid*, int>)Method(attributes, 24))(attributes, &key, &value));
    private static void Check(int result) { if (result < 0) throw new COMException($"Windows reported error 0x{result:X8}.", result); }

    private const int TypeNotFound = unchecked((int)0xC00D5212), TransformNotFound = unchecked((int)0xC00D36D5), NotRegistered = unchecked((int)0x80040154);

    private static readonly Guid
        EnableHardware = new("a634a91c-822b-41b9-a494-4de4643612b0"), ContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), Mp4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a"),
        MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        VideoType = new("73646976-0000-0010-8000-00aa00389b71"), AudioType = new("73647561-0000-0010-8000-00aa00389b71"),
        H264 = new("34363248-0000-0010-8000-00aa00389b71"), Nv12Format = new("3231564e-0000-0010-8000-00aa00389b71"),
        Aac = new("00001610-0000-0010-8000-00aa00389b71"), Pcm = new("00000001-0000-0010-8000-00aa00389b71"),
        FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), PixelShape = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),
        Interlacing = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), Bitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
        KeyPictures = new("c16eb52b-73a1-476f-8d62-839d6a020652"),
        ColorMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327"), ColorPrimaries = new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"),
        ColorCurve = new("5fb0fce9-be5c-4935-a811-ec838f8eed93"), ColorRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11"),
        Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"), SoundBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),
        BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d"), BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"), Independent = new("c9173739-5e56-461c-b713-46fb995cb95f");

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(nint* attributes, uint size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(nint* type);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint size, nint* buffer);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(nint* sample);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSinkWriterFromURL(char* path, nint stream, nint attributes, nint* writer);
}
