// SPDX-License-Identifier: GPL-2.0-or-later
// Keeps Home Assistant up to date over MQTT: connects to the broker, announces the
// station's sensors, sends each new reading, and reconnects when the broker goes away.
// Only reads. New in the Windows port.

using System.Text.Json;
using Bluetti.Core.Brands;
using Bluetti.Core.LocalApi;

namespace Bluetti.Core.Mqtt;

/// <param name="Password">Already decrypted; only kept in memory.</param>
/// <param name="Control">Settings' Allow remote control: the outputs show as switches that Home Assistant can flip.</param>
public sealed record MqttSettings(string Host, int Port, bool Tls, string? User, string? Password, string InstallId, bool Control = false)
{
    public override string ToString() => $"{Host}:{Port}{(Tls ? " TLS" : "")}";
}

public sealed class MqttBridge : IAsyncDisposable
{
    public const int DefaultPort = 1883;
    public const int DefaultTlsPort = 8883;
    static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];
    static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(1);

    readonly IApiData _data;
    readonly MqttSettings _settings;
    readonly Action<string>? _log;
    readonly Func<MqttConnectOptions, CancellationToken, Task<MqttClient>> _connect;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _signal = new(0, 1);
    readonly HashSet<string> _announced = [];
    Task? _loop;
    MqttClient? _client;
    volatile bool _reannounce;
    string? _deviceId;

    MqttBridge(IApiData data, MqttSettings settings, Action<string>? log,
        Func<MqttConnectOptions, CancellationToken, Task<MqttClient>>? connect)
    {
        _data = data;
        _settings = settings;
        _log = log;
        _connect = connect ?? ((o, ct) => MqttClient.ConnectAsync(o, ct));
    }

    /// <summary>Why the bridge isn't connected, or null once it is (or before the first try ends).</summary>
    public string? Problem { get; private set; }
    public bool Connected { get; private set; }

    /// <summary>Connected, or a new problem. Raised on the bridge's thread.</summary>
    public event Action? StatusChanged;

    public static MqttBridge Start(IApiData data, MqttSettings settings, Action<string>? log = null,
        Func<MqttConnectOptions, CancellationToken, Task<MqttClient>>? connect = null)
    {
        var bridge = new MqttBridge(data, settings, log, connect);
        bridge._loop = Task.Run(bridge.RunAsync);
        return bridge;
    }

    /// <summary>A new reading or state: sent soon, from the bridge's own thread.</summary>
    public void Publish()
    {
        try { if (_signal.CurrentCount == 0) _signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    async Task RunAsync()
    {
        var attempt = 0;
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var will = HomeAssistant.AvailabilityTopic(_settings.InstallId);
                var client = await _connect(new MqttConnectOptions(_settings.Host, _settings.Port, _settings.Tls,
                    $"PowerMonitor-{_settings.InstallId}", _settings.User, _settings.Password, (will, HomeAssistant.Offline)), ct);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                client.Closed += _ => closed.TrySetResult();
                client.Received += OnReceived;
                _client = client;
                await client.PublishAsync(will, HomeAssistant.Online, retain: true, ct);
                await client.SubscribeAsync(_settings.Control ? [HomeAssistant.StatusTopic, .. HomeAssistant.CommandFilters] : [HomeAssistant.StatusTopic], ct);
                attempt = 0;
                SetStatus(true, null);
                _log?.Invoke($"MQTT: connected to {_settings}.");
                lock (_announced) _announced.Clear();
                while (!ct.IsCancellationRequested && !closed.Task.IsCompleted)
                {
                    await SendAsync(client, ct);
                    await Task.WhenAny(_signal.WaitAsync(Heartbeat, ct), closed.Task);
                }
                if (!ct.IsCancellationRequested) throw new MqttException(Loc.T("The broker closed the connection."));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e) when (e is MqttException or IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
            {
                var message = e is MqttException ? e.Message : Loc.F("Can't reach the broker at {0}.", _settings.Host);
                _log?.Invoke($"MQTT: {message}");
                SetStatus(false, message);
            }
            finally
            {
                if (_client is { } c)
                {
                    _client = null;
                    c.Received -= OnReceived;
                    await c.DisposeAsync();
                }
            }
            try { await Task.Delay(Backoff[Math.Min(attempt++, Backoff.Length - 1)], ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    void SetStatus(bool connected, string? problem)
    {
        if (Connected == connected && Problem == problem) return;
        Connected = connected;
        Problem = problem;
        StatusChanged?.Invoke();
    }

    void OnReceived(string topic, byte[] payload, bool retained)
    {
        var text = System.Text.Encoding.UTF8.GetString(payload).Trim();
        if (topic == HomeAssistant.StatusTopic)
        {
            if (text == HomeAssistant.Online)
            {
                _reannounce = true;
                Publish();
            }
            return;
        }
        // A command kept on the broker from before would switch the station at every
        // reconnect: only commands sent now count.
        if (retained || !_settings.Control || _deviceId is not { } id) return;
        Output? output = topic == HomeAssistant.CommandTopic(id, Output.Ac) ? Output.Ac
            : topic == HomeAssistant.CommandTopic(id, Output.Dc) ? Output.Dc : null;
        bool? on = text.Equals("ON", StringComparison.OrdinalIgnoreCase) ? true
            : text.Equals("OFF", StringComparison.OrdinalIgnoreCase) ? false : null;
        if (output is not { } o || on is not { } value) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _data.SwitchAsync(o, value, "Home Assistant (MQTT)", _stop.Token);
                _log?.Invoke($"MQTT: {(o == Output.Ac ? "AC" : "DC")} {(value ? "on" : "off")} from Home Assistant: {result.Code}.");
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            // The state shows what the station did, whether it switched or not.
            Publish();
        });
    }

    /// <summary>Announces what's new and sends the state.</summary>
    async Task SendAsync(MqttClient client, CancellationToken ct)
    {
        if (_reannounce)
        {
            _reannounce = false;
            lock (_announced) _announced.Clear();
        }
        var install = HomeAssistant.AvailabilityTopic(_settings.InstallId);
        var state = _data.State();
        var station = state.Station;
        var reading = state.Reading;
        if (reading is not null || station is not null)
        {
            var brand = (reading?.Brand ?? Brand.Bluetti).DisplayName();
            var model = reading?.Model ?? station?.Model ?? "?";
            var id = HomeAssistant.DeviceId(brand, model, station?.Serial);
            if (_deviceId is { } old && old != id)
                await client.PublishAsync(HomeAssistant.ConnectedTopic(old), HomeAssistant.Offline, retain: true, ct);
            _deviceId = id;
            var json = ApiJson.Status(state);
            using var doc = JsonDocument.Parse(json);
            var stateTopic = HomeAssistant.StateTopic(id);
            var connected = HomeAssistant.ConnectedTopic(id);
            foreach (var e in HomeAssistant.StationEntities)
            {
                // An output the station can switch is a switch while remote control is on, and a sensor otherwise.
                var output = e.Key == "ac_output" ? Output.Ac : e.Key == "dc_output" ? Output.Dc : (Output?)null;
                var entity = e;
                string? command = null;
                if (output is { } o)
                {
                    var asSwitch = _settings.Control && reading?.CanSwitch.Contains(o) == true;
                    if (asSwitch)
                    {
                        entity = HomeAssistant.SwitchEntities.Single(x => x.Key == e.Key);
                        command = HomeAssistant.CommandTopic(id, o);
                    }
                    // Take the other kind away, once per connection: an empty retained config removes it.
                    var other = asSwitch ? "binary_sensor" : "switch";
                    bool clear;
                    lock (_announced) clear = _announced.Add($"{id}/clear/{other}/{e.Key}");
                    if (clear) await client.PublishAsync(HomeAssistant.ConfigTopic(other, id, e.Key), [], retain: true, ct);
                }
                var key = $"{id}/{entity.Component}/{entity.Key}";
                bool fresh;
                lock (_announced) fresh = !_announced.Contains(key) && HomeAssistant.Has(doc.RootElement, entity);
                if (!fresh) continue;
                await client.PublishAsync(HomeAssistant.ConfigTopic(entity, id),
                    HomeAssistant.Config(entity, id, stateTopic, [install, connected], (state.Name ?? model, brand, model), command), retain: true, ct);
                lock (_announced) _announced.Add(key);
            }
            await client.PublishAsync(stateTopic, json, retain: true, ct);
            await client.PublishAsync(connected, state.Connected ? HomeAssistant.Online : HomeAssistant.Offline, retain: true, ct);
        }

        if (_data.Outage() is { } outage)
        {
            var id = $"pm_{_settings.InstallId}_outages";
            var stateTopic = $"{HomeAssistant.BaseTopic}/{id}/state";
            foreach (var e in HomeAssistant.OutageEntities)
            {
                var key = $"{id}/{e.Key}";
                bool fresh;
                lock (_announced) fresh = _announced.Add(key);
                if (fresh)
                    await client.PublishAsync(HomeAssistant.ConfigTopic(e, id),
                        HomeAssistant.Config(e, id, stateTopic, [install], ("Planned outages", null, null)), retain: true, ct);
            }
            await client.PublishAsync(stateTopic, HomeAssistant.OutageState(outage), retain: true, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        // Say offline ourselves: a clean goodbye doesn't send the will.
        if (_client is { IsConnected: true } c)
        {
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await c.PublishAsync(HomeAssistant.AvailabilityTopic(_settings.InstallId), HomeAssistant.Offline, retain: true, quick.Token);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Sockets.SocketException) { }
        }
        _stop.Cancel();
        if (_loop is not null)
            try { await _loop.ConfigureAwait(false); } catch { }
        _stop.Dispose();
    }
}
