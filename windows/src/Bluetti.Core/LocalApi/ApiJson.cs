// SPDX-License-Identifier: GPL-2.0-or-later
// The local API's JSON: the same shape for every brand, so another app can read a
// Bluetti station, a Deye inverter or a JK battery alike. New in the Windows port.
// A value the device doesn't send is null, never 0. The shape is versioned by
// "schema"; fields are only ever added within a version.

using System.Text;
using System.Text.Json;
using Bluetti.Core.Brands;

namespace Bluetti.Core.LocalApi;

/// <summary>What the app knows now, for one answer.</summary>
/// <param name="Name">The name the user gave the station in Settings, if any.</param>
/// <param name="Estimate">The app's own time to full or empty (averaged), as the window shows it.</param>
/// <param name="RemoteControl">Settings' Allow remote control: other apps and Home Assistant may switch the outputs.</param>
public sealed record ApiState(Reading? Reading, StationInfo? Station, string? Name, bool Connected, string? Problem, Eta? Estimate, DateTimeOffset Now,
    bool RemoteControl = false);

public static class ApiJson
{
    public const int Schema = 1;

    public static string Status(ApiState s) => Write(w =>
    {
        var r = s.Reading;
        w.WriteNumber("schema", Schema);
        w.WriteString("time", s.Now);
        w.WriteBoolean("connected", s.Connected);
        Text(w, "problem", s.Connected ? null : s.Problem);
        if (r is null) w.WriteNull("updated");
        else w.WriteString("updated", r.Updated);

        if (r is null && s.Station is null) w.WriteNull("device");
        else
        {
            w.WriteStartObject("device");
            Text(w, "brand", (r?.Brand ?? Brand.Bluetti).DisplayName());
            Text(w, "model", r?.Model ?? s.Station?.Model);
            Text(w, "name", s.Name);
            Text(w, "kind", r is null ? null : r.IsInverter ? "inverter" : r.IsBattery ? "battery" : "station");
            w.WriteEndObject();
        }

        w.WriteStartObject("battery");
        Number(w, "percent", r?.Soc);
        Number(w, "watts", r is null ? null : r.BatteryWatts ?? (r.AcIn is null || r.AcOut is null ? null : r.Net));
        Number(w, "volts", r?.BatteryVolts);
        Number(w, "amps", r?.BatteryAmps);
        Number(w, "capacityWh", r?.CapacityWhNow);
        var (eta, minutes) = s.Estimate switch
        {
            Eta.ToFull f => ("toFull", (int?)f.Minutes),
            Eta.ToEmpty e => ("toEmpty", e.Minutes),
            Eta.Charged => ("charged", null),
            _ => ((string?)null, (int?)null),
        };
        Text(w, "estimate", eta);
        Number(w, "estimateMinutes", minutes);
        w.WriteEndObject();

        w.WriteStartObject("input");
        Number(w, "acWatts", r?.AcIn);
        Number(w, "dcWatts", r?.DcIn);
        Number(w, "totalWatts", r is null || r.AcIn is null && r.DcIn is null ? null : r.TotalIn);
        w.WriteEndObject();

        w.WriteStartObject("output");
        Number(w, "acWatts", r?.AcOut);
        Number(w, "dcWatts", r?.DcOut);
        Number(w, "totalWatts", r is null || r.AcOut is null && r.DcOut is null ? null : r.TotalOut);
        w.WriteEndObject();

        w.WriteStartObject("grid");
        Number(w, "watts", r?.GridWatts);
        Number(w, "volts", r?.GridVoltage);
        w.WriteEndObject();

        w.WriteStartObject("outputs");
        foreach (var (name, output) in new[] { ("ac", Output.Ac), ("dc", Output.Dc) })
        {
            w.WriteStartObject(name);
            var on = r?.IsOn(output);
            if (on is { } b) w.WriteBoolean("on", b);
            else w.WriteNull("on");
            w.WriteBoolean("switchable", r?.CanSwitch.Contains(output) == true);
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteBoolean("remoteControl", s.RemoteControl);
    });

    /// <summary>The answer to a switch: what was asked, and what the station says now.</summary>
    public static string Switched(Output output, SwitchResult result) => Write(w =>
    {
        w.WriteString("output", output == Output.Ac ? "ac" : "dc");
        w.WriteBoolean("done", result.Done);
        w.WriteBoolean("confirmed", result.Confirmed);
        if (result.On is { } on) w.WriteBoolean("on", on);
        else w.WriteNull("on");
        if (!result.Done) w.WriteString("error", result.Code);
        w.WriteString("message", result.Message);
    });

    /// <summary>The history the app keeps, oldest first: minute averages, and the last hour reading by reading.</summary>
    public static string History(IReadOnlyList<HistoryPoint> points, bool gathering, DateTimeOffset now) => Write(w =>
    {
        w.WriteNumber("schema", Schema);
        w.WriteString("time", now);
        w.WriteBoolean("gathering", gathering);
        w.WriteStartArray("points");
        foreach (var p in points)
        {
            w.WriteStartObject();
            w.WriteString("time", DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(p.T * 1000)).ToOffset(now.Offset));
            Number(w, "inputWatts", p.Input);
            Number(w, "outputWatts", p.Output);
            Number(w, "percent", double.IsNaN(p.Soc) || p.Soc < 0 ? null : p.Soc);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>What the API offers, for a reader that starts at the top.</summary>
    public static string Index(bool outages) => Write(w =>
    {
        w.WriteNumber("schema", Schema);
        w.WriteString("app", "Power Monitor");
        w.WriteStartArray("endpoints");
        w.WriteStringValue("/api/v1/status");
        w.WriteStringValue("/api/v1/history?minutes=60");
        w.WriteStringValue("/api/v1/events");
        if (outages) w.WriteStringValue("/api/v1/outages");
        w.WriteEndArray();
    });

    public static string Error(string code, string message) => Write(w =>
    {
        w.WriteString("error", code);
        w.WriteString("message", message);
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

    static void Text(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }

    /// <summary>A number to two decimals, or null; never NaN or infinity, which JSON has no word for.</summary>
    static void Number(Utf8JsonWriter w, string name, double? value)
    {
        if (value is not { } v || !double.IsFinite(v)) w.WriteNull(name);
        else w.WriteNumber(name, Math.Round(v, 2));
    }
}
