// SPDX-License-Identifier: GPL-2.0-or-later
// The local API's planned outages, in the outages build: the schedule of the queue set
// in Settings, as the app has it, so another app needn't download it again.

using System.Text;
using System.Text.Json;

namespace Bluetti.Core.LocalApi;

public static class OutageJson
{
    /// <param name="Queue">The sub-queue in Settings, such as "3.2".</param>
    /// <param name="Updated">When the schedule last came in, null if never.</param>
    /// <param name="Problem">Why the last download failed, null if it didn't.</param>
    /// <param name="Notice">The operator's emergency notice, as published.</param>
    public static string Schedule(OutageRegion region, string queue, IReadOnlyList<DaySchedule> days, IReadOnlyList<OffPeriod> periods,
        DateTimeOffset? updated, string? problem, string? notice, DateTimeOffset now)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("schema", ApiJson.Schema);
            w.WriteString("time", now);
            w.WriteStartObject("region");
            w.WriteString("id", region.Id);
            w.WriteString("operator", region.OperatorName);
            w.WriteEndObject();
            w.WriteString("queue", queue);
            if (updated is { } u) w.WriteString("updated", u);
            else w.WriteNull("updated");
            Text(w, "problem", problem);
            Text(w, "notice", notice);

            // Outages that haven't ended yet, the one going on first.
            w.WriteStartArray("outages");
            foreach (var p in periods.Where(p => p.LatestEnd > now).OrderBy(p => p.Start))
            {
                w.WriteStartObject();
                w.WriteString("start", p.Start);
                w.WriteString("end", p.PlannedEnd);
                w.WriteString("latestEnd", p.LatestEnd);
                w.WriteBoolean("now", p.Start <= now && now < p.LatestEnd);
                w.WriteBoolean("maybe", p.End <= p.Start);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // The published days, half hour by half hour, for this queue.
            w.WriteStartArray("days");
            foreach (var day in days.OrderBy(d => d.Day))
            {
                Slot[]? slots = day.Queues.Count == 0 ? Enumerable.Repeat(Slot.On, 48).ToArray()
                    : day.Queues.TryGetValue(queue, out var s) && s.Length == 48 ? s : null;
                w.WriteStartObject();
                w.WriteString("date", day.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                if (slots is null) w.WriteNull("halfHours");
                else
                {
                    w.WriteStartArray("halfHours");
                    foreach (var slot in slots) w.WriteStringValue(slot switch { Slot.Off => "off", Slot.Maybe => "maybe", _ => "on" });
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    static void Text(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }
}
