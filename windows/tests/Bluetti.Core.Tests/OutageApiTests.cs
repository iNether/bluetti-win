// SPDX-License-Identifier: GPL-2.0-or-later
// The local API's planned outages (outages build).

using System.Text.Json;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class OutageApiTests
{
    static readonly DateTimeOffset Day = new(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void TheQueueOutagesAndHalfHoursComeOut()
    {
        var slots = Enumerable.Repeat(Slot.On, 48).ToArray();
        for (var i = 16; i < 22; i++) slots[i] = Slot.Off; // 08:00-11:00
        slots[22] = Slot.Maybe;                             // maybe until 11:30
        for (var i = 40; i < 42; i++) slots[i] = Slot.Off; // 20:00-21:00
        var days = new[]
        {
            new DaySchedule(Day, new Dictionary<string, Slot[]> { ["3.2"] = slots, ["1.1"] = Enumerable.Repeat(Slot.Off, 48).ToArray() }),
            new DaySchedule(Day.AddDays(1), new Dictionary<string, Slot[]> { ["1.1"] = slots }), // not published for 3.2
        };
        var periods = Outages.OffPeriods(days, "3.2");
        var now = Day.AddHours(9);
        var j = JsonDocument.Parse(OutageJson.Schedule(OutageSources.Region("kyiv")!, "3.2", days, periods, now.AddMinutes(-5), null,
            "Notice", now)).RootElement;

        Assert.Equal("kyiv", j.GetProperty("region").GetProperty("id").GetString());
        Assert.Equal("3.2", j.GetProperty("queue").GetString());
        Assert.Equal("Notice", j.GetProperty("notice").GetString());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("problem").ValueKind);

        var outages = j.GetProperty("outages");
        Assert.Equal(2, outages.GetArrayLength());
        Assert.True(outages[0].GetProperty("now").GetBoolean());
        Assert.Equal(Day.AddHours(8), outages[0].GetProperty("start").GetDateTimeOffset());
        Assert.Equal(Day.AddHours(11), outages[0].GetProperty("end").GetDateTimeOffset());
        Assert.Equal(Day.AddHours(11.5), outages[0].GetProperty("latestEnd").GetDateTimeOffset());
        Assert.False(outages[1].GetProperty("now").GetBoolean());

        var listed = j.GetProperty("days");
        Assert.Equal("2026-12-18", listed[0].GetProperty("date").GetString());
        Assert.Equal("off", listed[0].GetProperty("halfHours")[16].GetString());
        Assert.Equal("maybe", listed[0].GetProperty("halfHours")[22].GetString());
        Assert.Equal(JsonValueKind.Null, listed[1].GetProperty("halfHours").ValueKind);
    }

    [Fact]
    public void PastOutagesAreLeftOut()
    {
        var slots = Enumerable.Repeat(Slot.On, 48).ToArray();
        slots[2] = Slot.Off;
        var days = new[] { new DaySchedule(Day, new Dictionary<string, Slot[]> { ["1.1"] = slots }) };
        var j = JsonDocument.Parse(OutageJson.Schedule(OutageSources.Region("kyiv")!, "1.1", days, Outages.OffPeriods(days, "1.1"), null,
            "No internet", null, Day.AddHours(12))).RootElement;
        Assert.Equal(0, j.GetProperty("outages").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("updated").ValueKind);
        Assert.Equal("No internet", j.GetProperty("problem").GetString());
    }
}
