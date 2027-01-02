using RichEmu.Core.Input;
using SDL;
using static SDL.SDL3;

namespace RichEmu.Player;

public sealed unsafe class ConnectedPad(SDL_JoystickID id, SDL_Gamepad* handle, string guid, string name, int player)
{
    public SDL_JoystickID Id { get; } = id;
    public SDL_Gamepad* Handle { get; } = handle;
    public string Guid { get; } = guid;
    public string Name { get; } = name;
    public int Player { get; } = player;
    public RawPad Raw { get; } = new();
}

/// <summary>Keeps track of plugged-in controllers and reads them through SDL.</summary>
public sealed unsafe class PadManager : IDisposable
{
    private static readonly SDL_GamepadButton[] Buttons = [.. Enum.GetValues<PadButton>().Select(b => (SDL_GamepadButton)(int)b)];
    private readonly List<ConnectedPad> _pads = [];
    public IReadOnlyList<ConnectedPad> Pads => _pads;
    public RawPad Keyboard { get; } = new();

    public event Action<ConnectedPad>? Connected;
    public event Action<ConnectedPad>? Disconnected;

    public void Handle(in SDL_Event e)
    {
        switch (e.Type)
        {
            case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED: Add(e.gdevice.which); break;
            case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED: Remove(e.gdevice.which); break;
            case SDL_EventType.SDL_EVENT_KEY_DOWN or SDL_EventType.SDL_EVENT_KEY_UP:
                if (e.key.scancode == SDL_Scancode.SDL_SCANCODE_AC_BACK) break; // Android's Back is for the menu, and has no up of its own
                if (SDL_GetScancodeName(e.key.scancode) is { Length: > 0 } key) Keyboard.SetKey(key, e.key.down);
                break;
        }
    }

    public void Read()
    {
        foreach (var pad in _pads)
        {
            for (int i = 0; i < Buttons.Length; i++) pad.Raw.Set((PadButton)i, SDL_GetGamepadButton(pad.Handle, Buttons[i]));
            for (int i = 0; i < 6; i++) pad.Raw.Set((PadAxis)i, SDL_GetGamepadAxis(pad.Handle, (SDL_GamepadAxis)i) / 32767f);
        }
    }

    public void Rumble(int player, ushort strong, ushort weak, float strength)
    {
        foreach (var pad in _pads.Where(p => p.Player == player)) SDL_RumbleGamepad(pad.Handle, (ushort)(strong * strength), (ushort)(weak * strength), 200);
    }

    public void Dispose() { foreach (var pad in _pads) SDL_CloseGamepad(pad.Handle); _pads.Clear(); }

    private void Add(SDL_JoystickID id)
    {
        if (_pads.Any(p => p.Id == id)) return;
        int player = Enumerable.Range(0, InputMapper.Players).FirstOrDefault(n => _pads.All(p => p.Player != n), -1);
        if (player < 0) return;
        var handle = SDL_OpenGamepad(id);
        if (handle == null) return;
        var text = stackalloc byte[33];
        SDL_GUIDToString(SDL_GetGamepadGUIDForID(id), text, 33);
        var pad = new ConnectedPad(id, handle, new string((sbyte*)text), SDL_GetGamepadNameForID(id) ?? "Controller", player);
        _pads.Add(pad);
        Connected?.Invoke(pad);
    }

    private void Remove(SDL_JoystickID id)
    {
        if (_pads.Find(p => p.Id == id) is not { } pad) return;
        _pads.Remove(pad);
        SDL_CloseGamepad(pad.Handle);
        Disconnected?.Invoke(pad);
    }
}
