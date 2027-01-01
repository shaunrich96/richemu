using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using RichEmu.Coop;
using RichEmu.Core;
using Windows.Devices.Enumeration;
using Windows.Devices.WiFiDirect;

namespace RichEmu.WifiDirect;

/// <summary>Wi-Fi Direct through Windows. Connections last until this is disposed, so keep it while the game runs.</summary>
public sealed class WindowsDirectWifi : IDirectWifi
{
    private const string ElementsProperty = "System.Devices.WiFiDirect.InformationElements";
    // Marks our announcements among those of printers, televisions and so on. The "locally administered" bit is set, as nobody has registered it.
    private static readonly byte[] Oui = [0x52, 0x45, 0x4D];
    private const byte OuiType = 0x55;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(60);

    private readonly WiFiDirectAdvertisementPublisher _publisher = new();
    private readonly ConcurrentDictionary<string, DeviceInformation> _devices = new();
    private readonly ConcurrentBag<WiFiDirectDevice> _connected = [];
    private WiFiDirectConnectionListener? _listener;
    private DeviceWatcher? _watcher;
    private bool _closed;

    public string? Problem { get; private set; }
    public event Action? Changed;

    public void Announce(byte[] beacon, Func<string, Task<bool>> allow)
    {
        var ours = new WiFiDirectInformationElement { Oui = Oui.AsBuffer(), OuiType = OuiType, Value = beacon.AsBuffer() };
        _publisher.Advertisement.InformationElements.Add(ours);
        _publisher.Advertisement.ListenStateDiscoverability = WiFiDirectAdvertisementListenStateDiscoverability.Intensive;
        // The host owns the connection, which lets several guests join it.
        _publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;
        Start(() =>
        {
            _listener = new WiFiDirectConnectionListener();
            var context = SynchronizationContext.Current;
            _listener.ConnectionRequested += (_, e) =>
            {
                var request = e.GetConnectionRequest();
                if (context is null) Answer(request, allow); else context.Post(_ => Answer(request, allow), null);
            };
        });
    }

    private async void Answer(WiFiDirectConnectionRequest request, Func<string, Task<bool>> allow)
    {
        using (request)
        {
            try
            {
                var info = request.DeviceInformation;
                if (_closed || !await allow(Name(info))) return;
                await Connect(info);
            }
            catch (Exception) { } // the guest sees that it didn't work and can try again
        }
    }

    public void Look(Action<string, byte[]?> heard)
    {
        // Windows only finds other devices while this one can be found too.
        _publisher.Advertisement.ListenStateDiscoverability = WiFiDirectAdvertisementListenStateDiscoverability.Normal;
        Start(() =>
        {
            _watcher = DeviceInformation.CreateWatcher(WiFiDirectDevice.GetDeviceSelector(WiFiDirectDeviceSelectorType.AssociationEndpoint), [ElementsProperty]);
            void Report(DeviceInformation device) { if (!_closed) heard(device.Id, Beacon(device)); }
            _watcher.Added += (_, device) => { _devices[device.Id] = device; Report(device); };
            _watcher.Updated += (_, update) => { if (_devices.TryGetValue(update.Id, out var device)) { device.Update(update); Report(device); } };
            _watcher.Removed += (_, update) => { if (_devices.TryRemove(update.Id, out DeviceInformation? gone) && !_closed) heard(gone.Id, null); };
            _watcher.Start();
        });
    }

    private static byte[]? Beacon(DeviceInformation device)
    {
        try { return WiFiDirectInformationElement.CreateFromDeviceInformation(device).FirstOrDefault(e => e.OuiType == OuiType && e.Oui.ToArray().AsSpan().SequenceEqual(Oui))?.Value.ToArray(); }
        catch (Exception) { return null; } // a device that announces nothing
    }

    private void Start(Action more)
    {
        _publisher.StatusChanged += (_, e) =>
        {
            if (_closed) return;
            Problem = e.Status != WiFiDirectAdvertisementPublisherStatus.Aborted ? null : e.Error switch
            {
                WiFiDirectError.RadioNotAvailable => "Wi-Fi is turned off, or this device has none.",
                WiFiDirectError.ResourceInUse => "Something else is using this device's Wi-Fi.",
                _ => "This device's Wi-Fi can't connect to others directly.",
            };
            Changed?.Invoke();
        };
        try { more(); _publisher.Start(); }
        catch (Exception e)
        {
            Problem = "This device's Wi-Fi can't connect to others directly.";
            if (Environment.GetEnvironmentVariable("RICHEMU_LOG") is not null) Console.Error.WriteLine(e);
        }
    }

    public async Task<IPAddress> ConnectAsync(string device)
    {
        if (!_devices.TryGetValue(device, out var info)) throw new EmulationException("That device can no longer be found.");
        try { return await Connect(info); }
        catch (EmulationException) { throw; }
        catch (Exception) { throw new EmulationException($"The Wi-Fi connection to {Name(info)} didn't work. Move closer and try again, or put both devices on the same network."); }
    }

    private async Task<IPAddress> Connect(DeviceInformation info)
    {
        var limit = new CancellationTokenSource(ConnectTimeout);
        // Asking ourselves keeps Windows from showing a pairing window of its own, which a controller can't operate.
        if (!info.Pairing.IsPaired)
        {
            var pairing = info.Pairing.Custom;
            void Agree(DeviceInformationCustomPairing _, DevicePairingRequestedEventArgs e) => e.Accept();
            pairing.PairingRequested += Agree;
            try
            {
                var settings = new WiFiDirectConnectionParameters { GroupOwnerIntent = (short)(_listener is null ? 1 : 15) };
                settings.PreferenceOrderedConfigurationMethods.Add(WiFiDirectConfigurationMethod.PushButton);
                var result = await pairing.PairAsync(DevicePairingKinds.ConfirmOnly, DevicePairingProtectionLevel.Default, settings).AsTask(limit.Token);
                if (result.Status is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired))
                    throw new EmulationException($"{Name(info)} didn't accept the Wi-Fi connection.");
            }
            finally { pairing.PairingRequested -= Agree; }
        }
        var device = await WiFiDirectDevice.FromIdAsync(info.Id).AsTask(limit.Token);
        if (_closed) { device.Dispose(); throw new OperationCanceledException(); }
        _connected.Add(device);
        return IPAddress.Parse(device.GetConnectionEndpointPairs()[0].RemoteHostName.CanonicalName);
    }

    private static string Name(DeviceInformation device) => string.IsNullOrWhiteSpace(device.Name) ? "the other device" : device.Name;

    public void Dispose()
    {
        _closed = true;
        try { if (_watcher?.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) _watcher.Stop(); } catch (Exception) { }
        try { if (_publisher.Status == WiFiDirectAdvertisementPublisherStatus.Started) _publisher.Stop(); } catch (Exception) { }
        foreach (var device in _connected) device.Dispose();
    }
}
