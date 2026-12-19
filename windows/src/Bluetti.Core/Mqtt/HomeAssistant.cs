// SPDX-License-Identifier: GPL-2.0-or-later
// Home Assistant over MQTT: the discovery messages that make the station a device with
// sensors in Home Assistant, and the state they read. New in the Windows port.
// The state is the local API's status JSON, so both speak the same language.
// Entity names are in English, as Home Assistant's own are; they can be renamed there.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bluetti.Core.LocalApi;

namespace Bluetti.Core.Mqtt;

/// <summary>One Home Assistant entity read from the status JSON.</summary>
/// <param name="Path">Where its value is in the status JSON; it's announced once that value isn't null.</param>
public sealed record HaEntity(string Key, string Component, string Name, string[] Path, string Template,
    string? DeviceClass = null, string? Unit = null, string? StateClass = null, string? Category = null, string? Icon = null);

public static class HomeAssistant
{
    public const string DiscoveryPrefix = "homeassistant";
    public const string BaseTopic = "powermonitor";
    /// <summary>Home Assistant says "online" here when it starts, to hear the devices again.</summary>
    public const string StatusTopic = DiscoveryPrefix + "/status";
    public const string Online = "online";
    public const string Offline = "offline";

    static HaEntity Power(string key, string name, string[] path) =>
        new(key, "sensor", name, path, Value(path), "power", "W", "measurement");

    static string Value(string[] path) => "{{ value_json." + string.Join('.', path) + " }}";

    /// <summary>"None" is Home Assistant's word for unknown.</summary>
    static string OnOff(string[] path)
    {
        var v = "value_json." + string.Join('.', path);
        return "{% if " + v + " is none %}None{% elif " + v + " %}ON{% else %}OFF{% endif %}";
    }

    static string Estimate(string kind) =>
        "{{ value_json.battery.estimateMinutes if value_json.battery.estimate == '" + kind + "' else None }}";

    public static readonly IReadOnlyList<HaEntity> StationEntities =
    [
        new("battery", "sensor", "Battery", ["battery", "percent"], Value(["battery", "percent"]), "battery", "%", "measurement"),
        Power("battery_power", "Battery power", ["battery", "watts"]),
        new("battery_voltage", "sensor", "Battery voltage", ["battery", "volts"], Value(["battery", "volts"]), "voltage", "V", "measurement"),
        new("battery_current", "sensor", "Battery current", ["battery", "amps"], Value(["battery", "amps"]), "current", "A", "measurement"),
        new("battery_capacity", "sensor", "Battery capacity", ["battery", "capacityWh"], Value(["battery", "capacityWh"]),
            "energy_storage", "Wh", "measurement", "diagnostic"),
        new("time_to_full", "sensor", "Time to full", ["battery", "estimate"], Estimate("toFull"), "duration", "min"),
        new("time_to_empty", "sensor", "Time to empty", ["battery", "estimate"], Estimate("toEmpty"), "duration", "min"),
        Power("ac_input", "AC input", ["input", "acWatts"]),
        Power("dc_input", "DC input", ["input", "dcWatts"]),
        Power("total_input", "Total input", ["input", "totalWatts"]),
        Power("ac_output_power", "AC output power", ["output", "acWatts"]),
        Power("dc_output_power", "DC output power", ["output", "dcWatts"]),
        Power("total_output", "Total output", ["output", "totalWatts"]),
        Power("grid_power", "Grid power", ["grid", "watts"]),
        new("grid_voltage", "sensor", "Grid voltage", ["grid", "volts"], Value(["grid", "volts"]), "voltage", "V", "measurement"),
        new("ac_output", "binary_sensor", "AC output", ["outputs", "ac", "on"], OnOff(["outputs", "ac", "on"]), "power"),
        new("dc_output", "binary_sensor", "DC output", ["outputs", "dc", "on"], OnOff(["outputs", "dc", "on"]), "power"),
    ];

    /// <summary>With Allow remote control on, these take the place of the AC and DC output sensors.</summary>
    public static readonly IReadOnlyList<HaEntity> SwitchEntities =
    [
        new("ac_output", "switch", "AC output", ["outputs", "ac", "on"], OnOff(["outputs", "ac", "on"]), "outlet"),
        new("dc_output", "switch", "DC output", ["outputs", "dc", "on"], OnOff(["outputs", "dc", "on"]), "outlet"),
    ];

    public static readonly IReadOnlyList<HaEntity> OutageEntities =
    [
        new("outage_now", "binary_sensor", "Outage now", ["off"], OnOff(["off"]), Icon: "mdi:transmission-tower-off"),
        new("next_outage", "sensor", "Next outage", ["queue"], Value(["nextStart"]), "timestamp"),
        new("outage_end", "sensor", "Outage ends", ["queue"], Value(["end"]), "timestamp"),
        new("outage_queue", "sensor", "Queue", ["queue"], Value(["queue"]), Category: "diagnostic", Icon: "mdi:format-list-numbered"),
    ];

    /// <summary>
    /// A stable id for a device in Home Assistant, made from the serial number (or the model
    /// when there is none) without giving the serial away.
    /// </summary>
    public static string DeviceId(string brand, string model, string? serial)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"PowerMonitor:{brand}:{serial ?? model}"));
        return "pm_" + Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }

    public static string NewInstallId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    public static string AvailabilityTopic(string installId) => $"{BaseTopic}/{installId}/availability";
    public static string StateTopic(string deviceId) => $"{BaseTopic}/{deviceId}/state";
    public static string ConnectedTopic(string deviceId) => $"{BaseTopic}/{deviceId}/connected";
    public static string ConfigTopic(HaEntity e, string deviceId) => ConfigTopic(e.Component, deviceId, e.Key);
    public static string ConfigTopic(string component, string deviceId, string key) => $"{DiscoveryPrefix}/{component}/{deviceId}/{key}/config";
    /// <summary>Where Home Assistant sends ON or OFF for an output.</summary>
    public static string CommandTopic(string deviceId, Output output) => $"{BaseTopic}/{deviceId}/{(output == Output.Ac ? "ac" : "dc")}/set";
    /// <summary>The command topics of every device, for one subscription.</summary>
    public static readonly string[] CommandFilters = [$"{BaseTopic}/+/ac/set", $"{BaseTopic}/+/dc/set"];

    /// <summary>True when the status has a value (not null) where the entity reads.</summary>
    public static bool Has(JsonElement status, HaEntity e)
    {
        var at = status;
        foreach (var p in e.Path)
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(p, out at)) return false;
        return at.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    }

    /// <param name="availability">Topics that all have to say "online" for the entity to be available.</param>
    /// <param name="commandTopic">For a switch: where Home Assistant sends ON and OFF.</param>
    public static string Config(HaEntity e, string deviceId, string stateTopic, IReadOnlyList<string> availability,
        (string Name, string? Manufacturer, string? Model) device, string? commandTopic = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("name", e.Name);
            w.WriteBoolean("has_entity_name", true);
            w.WriteString("unique_id", $"{deviceId}_{e.Key}");
            w.WriteString("state_topic", stateTopic);
            w.WriteString("value_template", e.Template);
            if (commandTopic is not null)
            {
                w.WriteString("command_topic", commandTopic);
                w.WriteString("payload_on", "ON");
                w.WriteString("payload_off", "OFF");
                w.WriteString("state_on", "ON");
                w.WriteString("state_off", "OFF");
            }
            if (e.DeviceClass is { } dc) w.WriteString("device_class", dc);
            if (e.Unit is { } u) w.WriteString("unit_of_measurement", u);
            if (e.StateClass is { } sc) w.WriteString("state_class", sc);
            if (e.Category is { } c) w.WriteString("entity_category", c);
            if (e.Icon is { } i) w.WriteString("icon", i);
            w.WriteStartArray("availability");
            foreach (var t in availability)
            {
                w.WriteStartObject();
                w.WriteString("topic", t);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteString("availability_mode", "all");
            w.WriteString("payload_available", Online);
            w.WriteString("payload_not_available", Offline);
            w.WriteStartObject("device");
            w.WriteStartArray("identifiers");
            w.WriteStringValue(deviceId);
            w.WriteEndArray();
            w.WriteString("name", device.Name);
            if (device.Manufacturer is { } m) w.WriteString("manufacturer", m);
            if (device.Model is { } model) w.WriteString("model", model);
            w.WriteEndObject();
            w.WriteStartObject("origin");
            w.WriteString("name", "Power Monitor");
            w.WriteString("support_url", "https://github.com/iNether/PowerMonitor-win");
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The outage device's state: is the grid planned off now, and when the next outage starts and this one ends.</summary>
    public static string OutageState(OutageNow o) => Write(w =>
    {
        w.WriteString("queue", o.Queue);
        w.WriteBoolean("off", o.Off);
        if (o.NextStart is { } n) w.WriteString("nextStart", n);
        else w.WriteNull("nextStart");
        if (o.End is { } end) w.WriteString("end", end);
        else w.WriteNull("end");
    });

    static string Write(Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
