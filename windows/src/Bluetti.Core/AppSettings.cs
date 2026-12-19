// SPDX-License-Identifier: GPL-2.0-or-later
// The app's settings, saved as JSON in %LOCALAPPDATA%\PowerMonitor\settings.json.
// Shared by bluetti-probe and, later, the tray app.

using System.Text.Json;
using Bluetti.Core.Inverters;

namespace Bluetti.Core;

/// <summary>Bluetooth or Wi-Fi to a Bluetti station, or another brand's inverter on the network or a cable.</summary>
public enum Connection { Bluetooth, Wifi, Inverter }

/// <summary>Where the battery text goes on the taskbar, besides the tray icon.</summary>
public enum TaskbarText { Off, Left, Right }

public sealed record AppSettings
{
    // Properties have setters, not init: with init, the JSON source generator gives a
    // field missing from the file 0 or false instead of the default below.
    public Connection Connection { get; set; } = Connection.Bluetooth;

    /// <summary>The app's language, one of <see cref="Loc.Languages"/>; empty for Windows' display language.</summary>
    public string Language { get; set; } = "";

    /// <summary>The station's Bluetooth address, saved once found, so later connects need no scan.</summary>
    public ulong? BluetoothAddress { get; set; }
    public string? BluetoothName { get; set; }

    /// <summary>Another brand's station, as the scan recognised it; null for a Bluetti station.</summary>
    public Brands.DetectedStation? Station { get; set; }

    /// <summary>Secrets other brands ask for (EcoFlow user ID, DJI pair key, Jackery key), by kind.</summary>
    public Dictionary<string, string> Secrets { get; set; } = [];

    public string? Secret(Brands.SecretKind kind) =>
        Secrets.TryGetValue(kind.ToString(), out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    public AppSettings WithSecret(Brands.SecretKind kind, string? value)
    {
        var secrets = new Dictionary<string, string>(Secrets);
        if (string.IsNullOrWhiteSpace(value)) secrets.Remove(kind.ToString());
        else secrets[kind.ToString()] = value.Trim();
        return this with { Secrets = secrets };
    }

    /// <summary>The station's IP address or host name for Wi-Fi (Modbus TCP).</summary>
    public string? WifiHost { get; set; }
    public int WifiPort { get; set; } = ModbusTcpClient.DefaultPort;

    /// <summary>Another brand's inverter on the network or a cable (experimental, read only).</summary>
    public Inverters.InverterKind InverterKind { get; set; } = Inverters.InverterKind.DeyeAuto;
    /// <summary>The inverter's or its logger's IP address or host name; for one on a cable, its COM port.</summary>
    public string? InverterHost { get; set; }
    /// <summary>The TCP port; for an inverter on a cable, the baud rate.</summary>
    public int InverterPort { get; set; } = Inverters.SolarmanFrame.DefaultPort;
    /// <summary>The Solarman logger's serial number, printed on the stick; requests must carry it.</summary>
    public uint? LoggerSerial { get; set; }

    /// <summary>Where the inverter is, or null if Settings lacks what connecting needs.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Inverters.InverterAddress? Inverter =>
        InverterKind.Link() == Inverters.InverterLink.UsbHid ? new(InverterKind, Inverters.InverterKinds.UsbHost, InverterPort)
        : string.IsNullOrWhiteSpace(InverterHost) || (InverterKind.NeedsLoggerSerial() && LoggerSerial is not > 0) ? null
        : new(InverterKind, InverterHost, InverterPort, LoggerSerial ?? 0);

    /// <summary>Seconds between readings. Bluetooth default 3, as in the Mac app; Wi-Fi never faster than 15.</summary>
    public double Interval { get; set; } = 3;
    public bool KeepConnected { get; set; } = true;

    /// <summary>The taskbar text strip: off, on the left (where the weather goes), or next to the tray icons.</summary>
    public TaskbarText TaskbarText { get; set; } = TaskbarText.Off;

    /// <summary>While the station charges from the grid, the taskbar text shows the grid voltage instead of power out.</summary>
    public bool TaskbarGridVoltage { get; set; } = true;

    /// <summary>A battery icon left of the taskbar text, filled to the charge.</summary>
    public bool TaskbarBatteryIcon { get; set; } = true;

    /// <summary>Grid voltage outside this range shows yellow or red.</summary>
    public GridRange GridRange { get; set; } = new();

    /// <summary>The window was detached from the taskbar: a free window that stays open where it was put.</summary>
    public bool WindowDetached { get; set; }
    /// <summary>"Gather Data (Local)": keeps power and battery readings on this PC and shows the
    /// history chart. Off: nothing is recorded or written, and the window has no chart.</summary>
    public bool GatherData { get; set; } = true;
    /// <summary>"Debug log": connection.log and taskbar.log in the data folder, for reporting a problem. Off: neither is written.</summary>
    public bool DebugLog { get; set; }
    /// <summary>"Show chart", under Gather Data: off hides the chart in the window, and readings are still kept.</summary>
    public bool ShowChart { get; set; } = true;
    /// <summary>The window has the history chart: data is gathered and the chart isn't hidden.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ChartShown => GatherData && ShowChart;
    /// <summary>Minutes between saves of the history file (<see cref="SaveChoices"/>); it's saved on quit too.</summary>
    public int HistorySaveMinutes { get; set; } = 30;
    public static readonly int[] SaveChoices = [5, 15, 30, 60, 120];
    /// <summary>The history chart's span in seconds: 15 minutes, an hour or a day (<see cref="ChartScale.Ranges"/>).</summary>
    public double ChartRange { get; set; } = 3600;

    /// <summary>How much history to keep in memory for the chart, in minutes (<see cref="KeepChoices"/>).</summary>
    public int HistoryKeepMinutes { get; set; } = 1440;
    public static readonly int[] KeepChoices = [15, 60, 1440];

    /// <summary>
    /// "Fit graph": null for Automatic, where the chart's top is the station's capacity (the
    /// packs it has, as for the time left), or watts the chart's top is fixed at (Custom).
    /// </summary>
    public double? ChartTopWatts { get; set; }

    /// <summary>
    /// The inverter's efficiency in percent, for the time until empty. 90 by default: BLUETTI's
    /// AC500 FAQ gives 90% for its inverter in its runtime formula.
    /// </summary>
    public int InverterEfficiency { get; set; } = DefaultEfficiency;
    public const int DefaultEfficiency = 90, MinEfficiency = 50, MaxEfficiency = 100;

    /// <summary>
    /// The local API: an HTTP server in the app that other apps and scripts read
    /// (<see cref="LocalApi.LocalApiServer"/>). Off by default.
    /// </summary>
    public bool LocalApi { get; set; }
    public int LocalApiPort { get; set; } = Bluetti.Core.LocalApi.LocalApiServer.DefaultPort;
    /// <summary>Also answer on the home network, not only on this PC; every request then needs the token.</summary>
    public bool LocalApiLan { get; set; }
    /// <summary>The API's token, made the first time the API is turned on; shown in Settings.</summary>
    public string? LocalApiToken { get; set; }

    /// <summary>The API's options, or null while it is off or has no token yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Bluetti.Core.LocalApi.ApiOptions? LocalApiOptions =>
        LocalApi && !string.IsNullOrEmpty(LocalApiToken) ? new(LocalApiPort, LocalApiLan, LocalApiToken) : null;

    /// <summary>
    /// Allow remote control: apps with the API's token and Home Assistant may switch the AC
    /// and DC outputs. Off by default; every switch is written to control.log.
    /// </summary>
    public bool RemoteControl { get; set; }

    /// <summary>Home Assistant over MQTT (<see cref="Mqtt.MqttBridge"/>). Off by default.</summary>
    public bool Mqtt { get; set; }
    public string MqttHost { get; set; } = "";
    public int MqttPort { get; set; } = Bluetti.Core.Mqtt.MqttBridge.DefaultPort;
    public bool MqttTls { get; set; }
    public string? MqttUser { get; set; }
    /// <summary>The broker password, encrypted for the Windows user (<see cref="ProtectedText"/>); never in plain text.</summary>
    public string? MqttPasswordProtected { get; set; }
    /// <summary>This app's random id on the broker, made the first time MQTT is turned on.</summary>
    public string? MqttId { get; set; }

    /// <summary>True while MQTT is on and has a broker and an id.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MqttReady => Mqtt && !string.IsNullOrWhiteSpace(MqttHost) && !string.IsNullOrEmpty(MqttId);

    /// <summary>The chart's span, no longer than the history kept.</summary>
    public double ChartRangeKept => Math.Min(ChartRange, HistoryKeepMinutes * 60.0);

    /// <summary>Where the detached window was put, top-left in physical pixels; null before it was moved.</summary>
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }

    /// <summary>
    /// Battery packs attached to an AC300 or AC500, by the station's serial number: found
    /// by the pack scan over Bluetooth or set by the user, so a Wi-Fi connection,
    /// which cannot scan packs, keeps it.
    /// </summary>
    public Dictionary<string, int> Packs { get; set; } = [];

    public int? PacksFor(string? serial) =>
        serial is not null && Packs.TryGetValue(serial, out var n) && n is >= 1 and <= 6 ? n : null;

    public AppSettings WithPacks(string serial, int packs) =>
        this with { Packs = new Dictionary<string, int>(Packs) { [serial] = packs } };

    /// <summary>
    /// Names the user gave stations, by serial number, so one name holds over Bluetooth
    /// and Wi-Fi alike. Kept on this PC; nothing is written to the station.
    /// </summary>
    public Dictionary<string, string> Names { get; set; } = [];

    public string? NameFor(string? serial) =>
        serial is not null && Names is not null && Names.TryGetValue(serial, out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : null;

    /// <summary>Names the station; an empty name goes back to the station's own.</summary>
    public AppSettings WithName(string serial, string? name)
    {
        var names = new Dictionary<string, string>(Names ?? []);
        if (string.IsNullOrWhiteSpace(name)) names.Remove(serial);
        else names[serial] = name.Trim();
        return this with { Names = names };
    }

    public string ToJson() => JsonSerializer.Serialize(this, CoreJson.Default.AppSettings);

    public static AppSettings? FromJson(string json)
    {
        try
        {
            var s = JsonSerializer.Deserialize(json, CoreJson.Default.AppSettings);
            // A missing, null or nonsensical range goes back to the defaults.
            if (s is not null && (s.GridRange is null || s.GridRange.Check() is not null)) s = s with { GridRange = new() };
            // A chart span the window doesn't offer goes back to an hour.
            if (s is not null && !ChartScale.Ranges.Contains(s.ChartRange)) s = s with { ChartRange = 3600 };
            // A save interval Settings doesn't offer goes back to half an hour.
            if (s is not null && !SaveChoices.Contains(s.HistorySaveMinutes)) s = s with { HistorySaveMinutes = 30 };
            if (s is not null && !KeepChoices.Contains(s.HistoryKeepMinutes)) s = s with { HistoryKeepMinutes = 1440 };
            if (s is not null && s.Secrets is null) s = s with { Secrets = [] };
            if (s is not null && s.ChartTopWatts is not (>= ChartScale.MinTop and <= ChartScale.MaxTop)) s = s with { ChartTopWatts = null };
            if (s is not null && s.InverterEfficiency is not (>= MinEfficiency and <= MaxEfficiency)) s = s with { InverterEfficiency = DefaultEfficiency };
            if (s is not null && s.MqttPort is not (>= 1 and <= 65535)) s = s with { MqttPort = Bluetti.Core.Mqtt.MqttBridge.DefaultPort };
            if (s is not null && s.LocalApiPort is not (>= Bluetti.Core.LocalApi.LocalApiServer.MinPort and <= 65535)) s = s with { LocalApiPort = Bluetti.Core.LocalApi.LocalApiServer.DefaultPort };
            return s;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The saved settings, or the defaults if there are none (or they cannot be read).</summary>
    public static AppSettings Load(string? path = null)
    {
        path ??= Files.SettingsPath;
        try
        {
            if (File.Exists(path) && FromJson(File.ReadAllText(path)) is { } s) return s;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save(string? path = null) => Files.WriteAtomic(path ?? Files.SettingsPath, ToJson());
}
