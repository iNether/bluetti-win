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

    /// <summary>Ukrainian build: follow the planned outage schedule of a region's sub-queue.</summary>
    public bool OutagesOn { get; set; }
    /// <summary>The region, an <see cref="OutageSources.Regions"/> id.</summary>
    public string OutageRegion { get; set; } = OutageSources.DefaultRegion;
    /// <summary>The sub-queue, "1.1" to "6.2" (some operators have more).</summary>
    public string OutageQueue { get; set; } = "1.1";
    /// <summary>
    /// Keep the address picked in Find by address, to look its queue up again once a day
    /// and follow the operator when it moves the house to another queue. Off by default:
    /// then no address is saved, only the region and queue.
    /// </summary>
    public bool KeepOutageAddress { get; set; }
    /// <summary>That address, step by step as the operator's service named it; only while <see cref="KeepOutageAddress"/> is on.</summary>
    public SavedAddress? OutageAddress { get; set; }
    /// <summary>
    /// Read the power station. Off, with planned outages on, the app shows only the
    /// outage timer (outage-only mode): no station is looked for or connected to.
    /// </summary>
    public bool StationOn { get; set; } = true;
    /// <summary>A lightning bolt on the taskbar: in front of the outage timer, or in outage-only mode in place of the battery.</summary>
    public bool OutageIcon { get; set; } = true;
    /// <summary>The bolt in the two colours below (with no bolt, the timer); off, the taskbar's text colour.
    /// Off by default (the user's choice); a value already saved stays.</summary>
    public bool OutageColours { get; set; }
    /// <summary>With the station on: the outage timer in the bolt's colour too. Off by default (the user's choice), so only the bolt has it.</summary>
    public bool OutageTimerColour { get; set; }
    /// <summary>The crossed-out bolt, while the timer counts down to the next outage.</summary>
    public string OutageSoonColour { get; set; } = OutageColour.SoonDefault;
    /// <summary>The plain bolt, while the timer counts down to the power coming back.</summary>
    public string OutageBackColour { get; set; } = OutageColour.BackDefault;
    /// <summary>The schedule's power-on colour, "#RRGGBB"; null for the theme's green.</summary>
    public string? ScheduleOnColour { get; set; }
    /// <summary>The schedule's outage colour; null for the secondary text colour.</summary>
    public string? ScheduleOffColour { get; set; }
    /// <summary>The schedule's possible-outage colour; null for orange.</summary>
    public string? ScheduleMaybeColour { get; set; }
    /// <summary>The three schedule colours together.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ScheduleColours ScheduleColours => new(ScheduleOnColour, ScheduleOffColour, ScheduleMaybeColour);
    /// <summary>Outage-only mode is on: planned outages on and the station off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OutageOnly => OutagesOn && !StationOn;

    /// <summary>How the window draws the outage schedule: a 24-hour ring or strips for today and tomorrow.</summary>
    public ScheduleStyle ScheduleStyle { get; set; } = ScheduleStyle.Strips;
    /// <summary>The outage card shows only today's bar, so the window stays small.</summary>
    public bool ScheduleCollapsed { get; set; }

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
            // An address is kept only while the switch for it is on.
            if (s is not null && !s.KeepOutageAddress && s.OutageAddress is not null) s = s with { OutageAddress = null };
            if (s is not null && OutageSources.Region(s.OutageRegion) is null) s = s with { OutageRegion = OutageSources.DefaultRegion };
            if (s is not null && string.IsNullOrWhiteSpace(s.OutageQueue)) s = s with { OutageQueue = "1.1" };
            // A colour that can't be read goes back to its default.
            if (s is not null && OutageColour.Parse(s.OutageSoonColour) is null) s = s with { OutageSoonColour = OutageColour.SoonDefault };
            if (s is not null && OutageColour.Parse(s.OutageBackColour) is null) s = s with { OutageBackColour = OutageColour.BackDefault };
            if (s is not null && s.ScheduleOnColour is not null && OutageColour.Parse(s.ScheduleOnColour) is null) s = s with { ScheduleOnColour = null };
            if (s is not null && s.ScheduleOffColour is not null && OutageColour.Parse(s.ScheduleOffColour) is null) s = s with { ScheduleOffColour = null };
            if (s is not null && s.ScheduleMaybeColour is not null && OutageColour.Parse(s.ScheduleMaybeColour) is null) s = s with { ScheduleMaybeColour = null };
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

/// <summary>An address found by Find by address: its region and the place picked at each step.</summary>
public sealed record SavedAddress(string Region, List<LookupItem> Items)
{
    /// <summary>"Kyiv, Khreshchatyk, 1": the steps' names.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Text => string.Join(", ", Items.Select(i => i.Name));
}
