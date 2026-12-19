// SPDX-License-Identifier: GPL-2.0-or-later
// Runs the station monitor for the app: picks the source from settings, keeps
// the history file, remembers a scanned station, and reports every change on
// the UI thread. Runs the local API and Home Assistant over MQTT, and switches the
// outputs for the window and, with Allow remote control on, for both of them.

using Bluetti.Ble;
using Bluetti.Core;
using Bluetti.Core.Brands;
using Bluetti.Core.Inverters;
using Bluetti.Core.LocalApi;
using Bluetti.Core.Mqtt;
using Microsoft.UI.Dispatching;

namespace PowerMonitor;

sealed class MonitorHost : IAsyncDisposable, IApiData
{
    readonly DispatcherQueue _ui;
    readonly History _history;
    readonly GridWatch _grid = new();
    AppSettings _settings;
    StationMonitor? _monitor;
    LocalApiServer? _api;
    ApiOptions? _apiOptions;
    MqttBridge? _mqtt;
    MqttSettings? _mqttSettings;
    DateTimeOffset _savedAt = DateTimeOffset.Now;
    // Readings came in since the last save; nothing is written while the station is away.
    bool _unsaved;
    // Output power over the last hour, in memory only, for the outage forecast.
    readonly RecentOutput _recent = new();

    public MonitorHost(DispatcherQueue ui)
    {
        _ui = ui;
        _settings = AppSettings.Load();
        ConnectionLog.Enabled = _settings.DebugLog;
        // With Gather Data (Local) off nothing is read from or written to history.csv.
        _history = _settings.GatherData ? History.Load(Files.HistoryPath, DateTimeOffset.Now, KeepSeconds(_settings)) : new History();
        Outages = new OutageService(ui);
        Outages.Changed += () =>
        {
            Changed?.Invoke();
            _mqtt?.Publish();
        };
        // The saved address is in another queue now: follow it, and say so under the schedule.
        Outages.QueueFound += queue =>
        {
            var from = _settings.OutageQueue;
            _settings = _settings with { OutageQueue = queue };
            TrySave(() => _settings.Save());
            Outages.NoteMove(from, queue);
            Outages.Apply(_settings);
        };
        Outages.Apply(_settings);
    }

    /// <summary>The planned outage schedule (Ukrainian build).</summary>
    public OutageService Outages { get; }

    /// <summary>Something shown changed: a reading, a connection or an error. Raised on the UI thread.</summary>
    public event Action? Changed;

    public AppSettings Settings => _settings;

    /// <summary>The name the user gave the station in Settings, else its model (the Bluetooth name holds the serial number).</summary>
    public string? StationName => Station is { } s ? _settings.NameFor(s.Serial) ?? s.Model ?? s.Name : null;
    public Reading? Latest => _monitor?.Latest;

    /// <summary>The chart's points for the last <paramref name="range"/> seconds, oldest first.</summary>
    public List<HistoryPoint> HistoryPoints(double range)
    {
        lock (_history) return _history.Points(range, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
    }
    public Eta? Estimate => _monitor?.Estimate;
    public PowerAverage? Average => _monitor?.Average;
    public StationInfo? Station { get; private set; }
    public string? Problem { get; private set; }
    public bool Connected { get; private set; }
    public string SourceText { get; private set; } = "";
    public DateTimeOffset? LastReading { get; private set; }
    /// <summary>When the current connection attempt started; null once a reading has arrived.</summary>
    public DateTimeOffset? ConnectingSince { get; private set; }

    /// <summary>Why the local API isn't running though it's on (the port is taken), or null.</summary>
    public string? ApiProblem { get; private set; }

    /// <summary>Home Assistant over MQTT: connected to the broker now.</summary>
    public bool MqttConnected => _mqtt?.Connected == true;

    /// <summary>Why MQTT isn't connected though it's on, or null.</summary>
    public string? MqttProblem => _mqtt is null ? _mqttSetupProblem : _mqtt.Problem;
    string? _mqttSetupProblem;

    /// <summary>The Settings window saved new settings and the monitor started over with them.</summary>
    public event Action? SettingsApplied;

    public void Start()
    {
        StartApi();
        StartMqtt();
        // Outage-only mode: no Bluetooth, no Wi-Fi; the schedule alone.
        if (_settings.OutageOnly)
        {
            ConnectingSince = null;
            SourceText = "";
            ConnectionLog.Write("The station is off in Settings: showing planned outages only.");
            Post();
            return;
        }
        ConnectingSince = DateTimeOffset.Now;
        ConnectionLog.Write($"Starting over {_settings.Connection}.");
        IStationSource source;
        if (_settings.Connection == Connection.Wifi)
        {
            if (string.IsNullOrWhiteSpace(_settings.WifiHost))
            {
                Problem = Loc.T("No Wi-Fi address set");
                Post();
                return;
            }
            source = new ModbusTcpSource(_settings.WifiHost, _settings.WifiPort);
            SourceText = $"Wi-Fi, {_settings.WifiHost}";
        }
        else if (_settings.Connection == Connection.Inverter)
        {
            if (_settings.Inverter is not { } inverter)
            {
                Problem = Loc.T("No inverter address or logger serial number set");
                Post();
                return;
            }
            source = new InverterSource(inverter, ConnectionLog.Write);
            SourceText = $"{inverter.Kind.Brand().DisplayName()}, {inverter.Host}";
        }
        else
        {
            // Each step of connecting goes to connection.log, for when it fails.
            var ble = new BleSource(_settings.BluetoothAddress, _settings.BluetoothName, log: ConnectionLog.Write,
                station: _settings.Station, secret: kind => _settings.Secret(kind))
            {
                PollSeconds = _settings.Interval,
            };
            ble.StationFound += f =>
            {
                _settings = _settings with { BluetoothAddress = f.Address, BluetoothName = f.Name, Station = f.Other };
                TrySave(() => _settings.Save());
            };
            source = ble;
            SourceText = "Bluetooth";
        }

        _monitor = new StationMonitor(source, new MonitorOptions
        {
            Interval = _settings.Connection switch
            {
                Connection.Wifi => Math.Max(_settings.Interval, ModbusTcpSource.PollFloor.TotalSeconds),
                Connection.Inverter => Math.Max(_settings.Interval, InverterSource.PollFloor.TotalSeconds),
                _ => _settings.Interval,
            },
            KeepConnected = _settings.KeepConnected,
            PacksFor = _settings.PacksFor,
            InverterEfficiency = _settings.InverterEfficiency / 100.0,
        });
        _monitor.Connected += station =>
        {
            ConnectionLog.Write($"Connected to the {station.Model}.");
            if (Station is { } old && (old.Model, old.Serial) != (station.Model, station.Serial))
            {
                _ui.TryEnqueue(_grid.Reset);
                lock (_recent) _recent.Clear();
            }
            Station = station;
            Connected = true;
            lock (_history) _unsaved |= _history.SetDevice($"{station.Model}/{station.Serial}");
            Post();
            PublishOut();
        };
        _monitor.ReadingReceived += r =>
        {
            Connected = true;
            Problem = null;
            LastReading = r.Updated;
            ConnectingSince = null;
            // On the UI thread, where the outage texts read it.
            _ui.TryEnqueue(() => _grid.Update(r, Outages.Periods));
            lock (_recent) _recent.Add(r.Updated.ToUnixTimeMilliseconds() / 1000.0, r.TotalOut);
            // Locked: the window reads the history for its chart on the UI thread.
            if (_settings.GatherData)
                lock (_history)
                {
                    _unsaved |= _history.Add(r);
                    // A checkpoint every so often (Settings, half an hour by default), and on quit.
                    if (DateTimeOffset.Now - _savedAt > TimeSpan.FromMinutes(_settings.HistorySaveMinutes)) SaveHistory();
                }
            Post();
            PublishOut();
        };
        _monitor.Failed += message =>
        {
            ConnectionLog.Write($"Failed: {message}");
            Connected = false;
            Problem = message;
            Post();
            PublishOut();
        };
        _monitor.Start();
        Post();
    }

    /// <summary>Switches between Bluetooth, Wi-Fi and the inverter, saves the choice and starts over.</summary>
    public async Task UseAsync(Connection connection)
    {
        if (connection == _settings.Connection) return;
        await StopMonitorAsync();
        _settings = AppSettings.Load() with { Connection = connection };
        TrySave(() => _settings.Save());
        Station = null;
        Problem = null;
        Connected = false;
        LastReading = null;
        Start();
    }

    /// <summary>Saves a setting that needs no restart, like where the detached window is.</summary>
    public void Remember(Func<AppSettings, AppSettings> change)
    {
        _settings = change(_settings);
        TrySave(() => _settings.Save());
    }

    static double KeepSeconds(AppSettings s) => s.HistoryKeepMinutes * 60.0;

    /// <summary>Saves settings from the Settings window and starts over with them.</summary>
    public async Task ApplyAsync(AppSettings settings)
    {
        await StopMonitorAsync();
        ConnectionLog.Enabled = settings.DebugLog;
        if (settings.GatherData != _settings.GatherData)
            lock (_history)
            {
                // Off: save what was gathered, then keep nothing in memory. On: pick up the saved history.
                if (!settings.GatherData)
                {
                    SaveHistory(final: true);
                    _history.Clear();
                }
                else _history.Replace(History.Load(Files.HistoryPath, DateTimeOffset.Now, KeepSeconds(settings)));
            }
        if (settings.HistoryKeepMinutes != _settings.HistoryKeepMinutes)
            lock (_history)
            {
                // A shorter limit drops what's older straight away.
                _history.Keep = KeepSeconds(settings);
                _history.Trim(DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
            }
        _settings = settings;
        TrySave(() => _settings.Save());
        Station = null;
        Problem = null;
        Connected = false;
        LastReading = null;
        Outages.Apply(settings);
        Start();
        SettingsApplied?.Invoke();
    }

    async Task StopMonitorAsync()
    {
        if (_monitor is null) return;
        var m = _monitor;
        _monitor = null;
        ConnectionLog.Write("Stopping.");
        await m.StopAsync();
        await m.DisposeAsync();
    }

    /// <summary>An output is being switched; the window's switches wait meanwhile.</summary>
    public bool Switching { get; private set; }

    /// <summary>
    /// Switches the AC or DC output, when the user flips its switch in the window.
    /// True once the station reports the new state. Ask before turning one off.
    /// </summary>
    /// <summary>Switches an output and writes it to control.log. Call on the UI thread.</summary>
    /// <param name="source">Who asked, for the log: the window unless another app or Home Assistant did.</param>
    public async Task<bool> SetOutputAsync(Output output, bool on, string source = "Power Monitor window")
    {
        var monitor = _monitor ?? throw new InvalidOperationException(Loc.T("Not connected to the station."));
        Switching = true;
        Changed?.Invoke();
        try
        {
            var confirmed = await monitor.SetOutputAsync(output, on);
            ControlLog.Write(source, output, on, new SwitchResult("ok", Latest?.IsOn(output), confirmed, ""));
            return confirmed;
        }
        catch (Exception e)
        {
            ControlLog.Write(source, output, on, SwitchResult.Refused("failed", StationMonitor.ShortMessage(e)));
            throw;
        }
        finally
        {
            Switching = false;
            Changed?.Invoke();
            PublishOut();
        }
    }

    /// <summary>Reads now instead of waiting for the next poll, and downloads the outage schedule again.</summary>
    public void Refresh()
    {
        _monitor?.Refresh();
        Outages.Refresh();
    }

    /// <summary>
    /// The latest reading, if it's recent enough to go by: the grid may have come back
    /// since an older one.
    /// </summary>
    public Reading? Fresh
    {
        get
        {
            if (!Connected || Latest is not { } r) return null;
            var limit = TimeSpan.FromSeconds(Math.Max(120, 4 * _settings.Interval));
            return DateTimeOffset.Now - r.Updated < limit ? r : null;
        }
    }

    /// <summary>What the outage texts need; null while the schedule is off in Settings.</summary>
    public OutageInput? OutageNow()
    {
        if (!Outages.On) return null;
        var now = DateTimeOffset.Now;
        if (_settings.OutageOnly)
            return new OutageInput(Outages.Queue, Outages.Days, Outages.Periods, Outages.Error, Outages.Emergency, null, null, now,
                StationOff: true);
        var fresh = Fresh;
        return new OutageInput(Outages.Queue, Outages.Days, Outages.Periods, Outages.Error, Outages.Emergency, fresh,
            fresh is null ? null : _grid.OffSince, now,
            // The load changes a lot (a kettle, a fridge starting). During an outage the
            // last 10 minutes show what is running now; hours ahead of one, the last hour
            // says more than a recent spike.
            off => { lock (_recent) return _recent.Average(now.AddMinutes(off ? -10 : -60).ToUnixTimeMilliseconds() / 1000.0); });
    }

    /// <summary>
    /// The battery time if the grid went off now, at the last 5 seconds' average output
    /// (the latest reading when none came in that time); null where <see cref="OutageText.IfGridOffNow"/> says.
    /// </summary>
    public GridOffProjection? IfGridOffNow(OutageInput input)
    {
        double? load;
        lock (_recent) load = _recent.Last(5, DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0);
        return OutageText.IfGridOffNow(input, load);
    }

    bool IApiData.RemoteControl => _settings.RemoteControl;

    /// <summary>A switch asked for by another app or Home Assistant, from their threads; runs on the UI thread like the window's.</summary>
    async Task<SwitchResult> IApiData.SwitchAsync(Output output, bool on, string source, CancellationToken ct)
    {
        SwitchResult result;
        if (!_settings.RemoteControl)
            result = SwitchResult.Refused("remote_control_off", "Remote control is off in Power Monitor's Settings.");
        else if (!Connected || Latest is not { } reading || _monitor is null)
            result = SwitchResult.Refused("not_connected", "Power Monitor isn't connected to the station.");
        else if (!reading.CanSwitch.Contains(output))
            result = SwitchResult.Refused("not_switchable", "This station can't switch that output from Power Monitor.");
        else if (Switching)
            result = SwitchResult.Refused("busy", "An output is being switched; try again in a few seconds.");
        else
        {
            var done = new TaskCompletionSource<SwitchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_ui.TryEnqueue(async () =>
                {
                    try
                    {
                        // Logged inside, like the window's switches.
                        var confirmed = await SetOutputAsync(output, on, source);
                        done.TrySetResult(new SwitchResult("ok", Latest?.IsOn(output), confirmed,
                            confirmed ? "Switched." : "Sent, but the station didn't confirm it."));
                    }
                    catch (Exception e)
                    {
                        done.TrySetResult(SwitchResult.Refused("failed", StationMonitor.ShortMessage(e)));
                    }
                }))
                return SwitchResult.Refused("failed", "Power Monitor is closing.");
            return await done.Task.WaitAsync(ct);
        }
        ControlLog.Write(source, output, on, result);
        return result;
    }

    /// <summary>
    /// Starts, restarts or stops the local API to match the settings. A server that is already
    /// running with the same options keeps running, so its event streams stay open.
    /// </summary>
    void StartApi()
    {
        var options = _settings.LocalApiOptions;
        if (options == _apiOptions && (_api is not null || options is null)) return;
        StopApi();
        _apiOptions = options;
        ApiProblem = null;
        if (options is null) return;
        try
        {
            _api = LocalApiServer.Start(this, options, ConnectionLog.Write);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            ConnectionLog.Write($"Local API: {e.Message}");
            ApiProblem = Loc.F("Port {0} is in use by another app; pick another port.", options.Port);
        }
    }

    void StopApi()
    {
        if (_api is not { } api) return;
        _api = null;
        // Stopping only closes sockets; it doesn't wait on the station.
        api.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>A new reading or state for the local API and Home Assistant.</summary>
    void PublishOut()
    {
        _api?.Publish();
        _mqtt?.Publish();
    }

    /// <summary>Starts, restarts or stops Home Assistant over MQTT to match the settings.</summary>
    void StartMqtt()
    {
        MqttSettings? wanted = null;
        _mqttSetupProblem = null;
        if (_settings.MqttReady)
        {
            string? password = null;
            if (!string.IsNullOrEmpty(_settings.MqttUser) && _settings.MqttPasswordProtected is { } stored)
            {
                password = ProtectedText.Unprotect(stored);
                if (password is null) _mqttSetupProblem = Loc.T("The saved MQTT password can't be read on this PC; enter it again in Settings.");
            }
            wanted = new MqttSettings(_settings.MqttHost.Trim(), _settings.MqttPort, _settings.MqttTls,
                string.IsNullOrEmpty(_settings.MqttUser) ? null : _settings.MqttUser, password, _settings.MqttId!, _settings.RemoteControl);
        }
        if (wanted == _mqttSettings && (_mqtt is not null || wanted is null)) return;
        if (_mqtt is { } old)
        {
            _mqtt = null;
            old.StatusChanged -= Post;
            // Says offline to the broker in the background; nothing waits on it.
            _ = old.DisposeAsync().AsTask();
        }
        _mqttSettings = wanted;
        if (wanted is null) return;
        _mqtt = MqttBridge.Start(this, wanted, ConnectionLog.Write);
        _mqtt.StatusChanged += Post;
    }

    ApiState IApiData.State() => new(Latest, Station, StationName, Connected, Problem, Estimate, DateTimeOffset.Now, _settings.RemoteControl);

    IReadOnlyList<HistoryPoint> IApiData.History(double seconds) => _settings.GatherData ? HistoryPoints(seconds) : [];

    bool IApiData.Gathering => _settings.GatherData;

    /// <summary>The outage now and next for Home Assistant, while the schedule is on in Settings.</summary>
    OutageNow? IApiData.Outage()
    {
        var o = Outages;
        if (!o.On) return null;
        var now = DateTimeOffset.Now;
        var periods = o.Periods;
        var current = periods.FirstOrDefault(p => p.Start <= now && now < p.PlannedEnd);
        var next = periods.Where(p => p.Start > now).OrderBy(p => p.Start).FirstOrDefault();
        return new OutageNow(o.Queue, current is not null, next?.Start, (current ?? next)?.PlannedEnd);
    }

    /// <summary>The schedule while it's on in Settings. Read from the server's threads, so it takes a snapshot.</summary>
    string? IApiData.OutagesJson()
    {
        var o = Outages;
        if (!o.On) return null;
        return OutageJson.Schedule(o.Region, o.Queue, o.Days, o.Periods, o.Updated, o.Error, o.Emergency, DateTimeOffset.Now);
    }

    /// <summary>After sleep: the Bluetooth link and the TCP socket are both dead.</summary>
    public void Reconnect()
    {
        if (_monitor is null) return;
        if (!Connected) ConnectingSince ??= DateTimeOffset.Now;
        _monitor.Reconnect();
    }

    void Post() => _ui.TryEnqueue(() => Changed?.Invoke());

    /// <summary>
    /// Adds what was gathered since the last write to history.csv. <paramref name="final"/>
    /// (on quit): the minute under way too. Call with the history locked.
    /// </summary>
    void SaveHistory(bool final = false)
    {
        _savedAt = DateTimeOffset.Now;
        if (!_settings.GatherData || !(_unsaved || final && _history.HasUnsaved)) return;
        _unsaved = false;
        TrySave(() => _history.Save(Files.HistoryPath, final));
    }

    /// <summary>Windows is signing out or shutting down: write the history now, as on quit.</summary>
    public void SaveNow()
    {
        lock (_history) SaveHistory(final: true);
    }

    static void TrySave(Action save)
    {
        try { save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        StopApi();
        if (_mqtt is { } mqtt)
        {
            _mqtt = null;
            await mqtt.DisposeAsync();
        }
        await StopMonitorAsync();
        Outages.Dispose();
        SaveNow();
    }
}
