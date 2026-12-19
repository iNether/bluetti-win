// SPDX-License-Identifier: GPL-2.0-or-later
// Home Assistant over MQTT: the client and the bridge against a small fake broker on
// a free port of this machine, and the discovery messages.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bluetti.Core.Brands;
using Bluetti.Core.LocalApi;
using Bluetti.Core.Mqtt;
using Xunit;

namespace Bluetti.Core.Tests;

/// <summary>Takes MQTT 3.1.1 connections and remembers what came in.</summary>
sealed class FakeBroker : IAsyncDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _stop = new();
    readonly List<NetworkStream> _clients = [];
    public readonly ConcurrentQueue<(string Topic, string Payload, bool Retain)> Published = new();
    public readonly ConcurrentQueue<string> Subscribed = new();
    public byte ConnackCode;
    public string? ClientId, User, Password, WillTopic, WillPayload;
    public bool WillRetained;
    public int Disconnects;

    public FakeBroker()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var c = await _listener.AcceptTcpClientAsync(_stop.Token);
                var s = c.GetStream();
                lock (_clients) _clients.Add(s);
                _ = ServeAsync(s);
            }
        }
        catch (Exception) { }
    }

    async Task ServeAsync(NetworkStream s)
    {
        try
        {
            var one = new byte[1];
            while (true)
            {
                await s.ReadExactlyAsync(one, _stop.Token);
                var header = one[0];
                int length = 0, mul = 1;
                do
                {
                    await s.ReadExactlyAsync(one, _stop.Token);
                    length += (one[0] & 0x7F) * mul;
                    mul *= 128;
                } while ((one[0] & 0x80) != 0);
                var body = new byte[length];
                await s.ReadExactlyAsync(body, _stop.Token);
                switch (header >> 4)
                {
                    case 1: Connect(body); await s.WriteAsync(new byte[] { 0x20, 2, 0, ConnackCode }); break;
                    case 3:
                    {
                        var n = body[0] << 8 | body[1];
                        Published.Enqueue((Encoding.UTF8.GetString(body, 2, n), Encoding.UTF8.GetString(body, 2 + n, body.Length - 2 - n), (header & 1) == 1));
                        break;
                    }
                    case 8:
                    {
                        var at = 2;
                        while (at < body.Length)
                        {
                            var n = body[at] << 8 | body[at + 1];
                            Subscribed.Enqueue(Encoding.UTF8.GetString(body, at + 2, n));
                            at += 2 + n + 1;
                        }
                        await s.WriteAsync(new byte[] { 0x90, 3, body[0], body[1], 1 });
                        break;
                    }
                    case 12: await s.WriteAsync(new byte[] { 0xD0, 0 }); break;
                    case 14: Interlocked.Increment(ref Disconnects); return;
                }
            }
        }
        catch (Exception) { }
    }

    void Connect(byte[] b)
    {
        var at = 0;
        string Str()
        {
            var n = b[at] << 8 | b[at + 1];
            var s = Encoding.UTF8.GetString(b, at + 2, n);
            at += 2 + n;
            return s;
        }
        Assert.Equal("MQTT", Str());
        Assert.Equal(4, b[at++]);
        var flags = b[at++];
        at += 2;
        ClientId = Str();
        if ((flags & 0x04) != 0)
        {
            WillRetained = (flags & 0x20) != 0;
            WillTopic = Str();
            WillPayload = Str();
        }
        if ((flags & 0x80) != 0) User = Str();
        if ((flags & 0x40) != 0) Password = Str();
    }

    /// <summary>Sends a message to every client, as if someone published it.</summary>
    public async Task SendAsync(string topic, string payload, int qos = 0, bool retain = false)
    {
        var t = Encoding.UTF8.GetBytes(topic);
        var p = Encoding.UTF8.GetBytes(payload);
        var body = new List<byte> { (byte)(t.Length >> 8), (byte)t.Length };
        body.AddRange(t);
        if (qos > 0) body.AddRange(new byte[] { 0, 7 });
        body.AddRange(p);
        var packet = new List<byte> { (byte)(0x30 | qos << 1 | (retain ? 1 : 0)), (byte)body.Count };
        packet.AddRange(body);
        NetworkStream[] clients;
        lock (_clients) clients = [.. _clients];
        foreach (var c in clients) await c.WriteAsync(packet.ToArray());
    }

    /// <summary>Drops every client without a word, like a broker that restarts.</summary>
    public void DropClients()
    {
        lock (_clients)
        {
            foreach (var c in _clients) c.Socket.Close();
            _clients.Clear();
        }
    }

    public async Task<(string Topic, string Payload, bool Retain)> WaitForAsync(Func<(string Topic, string Payload, bool Retain), bool> match)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < until)
        {
            foreach (var m in Published) if (match(m)) return m;
            await Task.Delay(20);
        }
        throw new TimeoutException("nothing matched");
    }

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        DropClients();
        return ValueTask.CompletedTask;
    }
}

public class MqttClientTests
{
    [Fact]
    public async Task ConnectsWithItsWillAndPublishes()
    {
        await using var broker = new FakeBroker();
        await using var client = await MqttClient.ConnectAsync(new MqttConnectOptions("127.0.0.1", broker.Port, false, "PowerMonitor-ab12",
            "home", "secret", ("powermonitor/ab12/availability", "offline")), CancellationToken.None);
        Assert.True(client.IsConnected);
        Assert.Equal("PowerMonitor-ab12", broker.ClientId);
        Assert.Equal("home", broker.User);
        Assert.Equal("secret", broker.Password);
        Assert.Equal("powermonitor/ab12/availability", broker.WillTopic);
        Assert.Equal("offline", broker.WillPayload);
        Assert.True(broker.WillRetained);

        var big = new string('x', 300); // a remaining length of two bytes
        await client.PublishAsync("a/b", big, retain: true);
        var got = await broker.WaitForAsync(m => m.Topic == "a/b");
        Assert.Equal(big, got.Payload);
        Assert.True(got.Retain);
    }

    [Fact]
    public async Task ReceivesWhatItSubscribedTo()
    {
        await using var broker = new FakeBroker();
        await using var client = await MqttClient.ConnectAsync(new MqttConnectOptions("127.0.0.1", broker.Port, false, "c"), CancellationToken.None);
        var received = new TaskCompletionSource<(string, string)>();
        client.Received += (t, p, _) => received.TrySetResult((t, Encoding.UTF8.GetString(p)));
        await client.SubscribeAsync(["homeassistant/status"]);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!broker.Subscribed.Contains("homeassistant/status") && DateTime.UtcNow < until) await Task.Delay(20);
        await broker.SendAsync("homeassistant/status", "online", qos: 1);
        Assert.Equal(("homeassistant/status", "online"), await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(4, "user name or password")]
    [InlineData(5, "may not connect")]
    [InlineData(9, "code 9")]
    public async Task RefusalsSayWhy(byte code, string expected)
    {
        await using var broker = new FakeBroker { ConnackCode = code };
        var e = await Assert.ThrowsAsync<MqttException>(() =>
            MqttClient.ConnectAsync(new MqttConnectOptions("127.0.0.1", broker.Port, false, "c"), CancellationToken.None));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public async Task NoBrokerSaysSo()
    {
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        var e = await Assert.ThrowsAsync<MqttException>(() =>
            MqttClient.ConnectAsync(new MqttConnectOptions("127.0.0.1", port, false, "c"), CancellationToken.None));
        Assert.Contains("127.0.0.1", e.Message);
    }

    [Fact]
    public void ThePasswordStaysOutOfTheText()
    {
        Assert.DoesNotContain("secret", new MqttConnectOptions("h", 1883, false, "c", "u", "secret").ToString());
        Assert.DoesNotContain("secret", new MqttSettings("h", 1883, false, "u", "secret", "id").ToString());
    }

    [Fact]
    public async Task SayingGoodbyeSkipsTheWill()
    {
        await using var broker = new FakeBroker();
        var client = await MqttClient.ConnectAsync(new MqttConnectOptions("127.0.0.1", broker.Port, false, "c"), CancellationToken.None);
        await client.DisposeAsync();
        var until = DateTime.UtcNow.AddSeconds(5);
        while (broker.Disconnects == 0 && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Equal(1, broker.Disconnects);
    }
}

public class HomeAssistantTests
{
    [Fact]
    public void DeviceIdsAreStableAndHideTheSerial()
    {
        var a = HomeAssistant.DeviceId("BLUETTI", "AC500", "2300000000001");
        Assert.Equal(a, HomeAssistant.DeviceId("BLUETTI", "AC500", "2300000000001"));
        Assert.NotEqual(a, HomeAssistant.DeviceId("BLUETTI", "AC500", "2300000000002"));
        Assert.Matches("^pm_[0-9a-f]{12}$", a);
        Assert.DoesNotContain("2300000000001", a);
    }

    [Fact]
    public void ConfigDescribesASensor()
    {
        var e = HomeAssistant.StationEntities.Single(x => x.Key == "battery");
        var j = JsonDocument.Parse(HomeAssistant.Config(e, "pm_x", "powermonitor/pm_x/state",
            ["powermonitor/i/availability", "powermonitor/pm_x/connected"], ("Garage", "BLUETTI", "AC500"))).RootElement;
        Assert.Equal("pm_x_battery", j.GetProperty("unique_id").GetString());
        Assert.Equal("battery", j.GetProperty("device_class").GetString());
        Assert.Equal("%", j.GetProperty("unit_of_measurement").GetString());
        Assert.Equal("measurement", j.GetProperty("state_class").GetString());
        Assert.Equal("{{ value_json.battery.percent }}", j.GetProperty("value_template").GetString());
        Assert.Equal(2, j.GetProperty("availability").GetArrayLength());
        Assert.Equal("all", j.GetProperty("availability_mode").GetString());
        Assert.Equal("Garage", j.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal("pm_x", j.GetProperty("device").GetProperty("identifiers")[0].GetString());
        Assert.Equal("homeassistant/sensor/pm_x/battery/config", HomeAssistant.ConfigTopic(e, "pm_x"));
    }

    [Fact]
    public void EveryEntityReadsAPlaceInTheStatus()
    {
        var reading = new Reading
        {
            Model = "SUN-5K", Soc = 50, AcIn = 1, DcIn = 2, AcOut = 3, DcOut = 4, BatteryWatts = 5, BatteryVolts = 51, BatteryAmps = 0.1,
            GridWatts = 6, GridVoltage = 230, AcOn = true, DcOn = false, ReportedCapacityWh = 5000,
        };
        using var doc = JsonDocument.Parse(ApiJson.Status(new ApiState(reading, null, null, true, null, new Eta.ToFull(10), DateTimeOffset.Now)));
        foreach (var e in HomeAssistant.StationEntities) Assert.True(HomeAssistant.Has(doc.RootElement, e), e.Key);
        Assert.Equal(HomeAssistant.StationEntities.Count, HomeAssistant.StationEntities.Select(e => e.Key).Distinct().Count());
    }
}

public class MqttBridgeTests
{
    sealed class Data : IApiData
    {
        public Reading? Reading = new() { Model = "AC180", Soc = 70, AcIn = 0, AcOut = 100, DcIn = 200, AcOn = true, DcOn = false,
            CanSwitch = new HashSet<Output> { Output.Ac, Output.Dc } };
        public OutageNow? Outages;
        public readonly ConcurrentQueue<(Output, bool, string)> Switches = new();
        public bool RemoteControl => true;
        public Task<SwitchResult> SwitchAsync(Output output, bool on, string source, CancellationToken ct)
        {
            Switches.Enqueue((output, on, source));
            return Task.FromResult(new SwitchResult("ok", on, true, ""));
        }
        public ApiState State() => new(Reading, new StationInfo("AC180", "2300000000001"), "Kitchen", true, null, null, DateTimeOffset.Now);
        public IReadOnlyList<HistoryPoint> History(double seconds) => [];
        public bool Gathering => false;
        public OutageNow? Outage() => Outages;
    }

    static string Id => HomeAssistant.DeviceId(Brand.Bluetti.DisplayName(), "AC180", "2300000000001");

    [Fact]
    public async Task AnnouncesWhatTheStationSendsAndItsState()
    {
        await using var broker = new FakeBroker();
        var data = new Data();
        var bridge = MqttBridge.Start(data, new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12"));
        try
        {
            var state = await broker.WaitForAsync(m => m.Topic == HomeAssistant.StateTopic(Id));
            Assert.True(state.Retain);
            Assert.Equal(70, JsonDocument.Parse(state.Payload).RootElement.GetProperty("battery").GetProperty("percent").GetDouble());
            Assert.Contains(broker.Published, m => m.Topic == "powermonitor/ab12/availability" && m.Payload == "online" && m.Retain);
            // Sent right after the state, so it may still be on its way.
            await broker.WaitForAsync(m => m.Topic == HomeAssistant.ConnectedTopic(Id) && m.Payload == "online");
            Assert.Contains(broker.Published, m => m.Topic == $"homeassistant/sensor/{Id}/battery/config" && m.Retain);
            Assert.Contains(broker.Published, m => m.Topic == $"homeassistant/sensor/{Id}/dc_input/config");
            // The AC180 sends no grid voltage here, so there's no sensor for it.
            Assert.DoesNotContain(broker.Published, m => m.Topic.Contains("/grid_voltage/"));
            Assert.Contains("homeassistant/status", broker.Subscribed);
            Assert.True(bridge.Connected);
            Assert.Null(bridge.Problem);
            Assert.Equal("PowerMonitor-ab12", broker.ClientId);
            Assert.Equal("powermonitor/ab12/availability", broker.WillTopic);

            data.Reading = data.Reading! with { Soc = 71, GridVoltage = 230 };
            bridge.Publish();
            await broker.WaitForAsync(m => m.Topic == HomeAssistant.StateTopic(Id) && m.Payload.Contains("\"percent\":71"));
            await broker.WaitForAsync(m => m.Topic == $"homeassistant/sensor/{Id}/grid_voltage/config");
        }
        finally
        {
            await bridge.DisposeAsync();
        }
        // Said before the goodbye; the broker may still be reading it.
        await broker.WaitForAsync(m => m.Topic == "powermonitor/ab12/availability" && m.Payload == "offline");
    }

    [Fact]
    public async Task OutagesGetTheirOwnDevice()
    {
        await using var broker = new FakeBroker();
        var start = new DateTimeOffset(2026, 12, 19, 18, 0, 0, TimeSpan.FromHours(2));
        var data = new Data { Reading = null, Outages = new OutageNow("3.2", false, start, start.AddHours(4)) };
        await using var bridge = MqttBridge.Start(data, new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12"));
        var state = await broker.WaitForAsync(m => m.Topic == "powermonitor/pm_ab12_outages/state");
        var j = JsonDocument.Parse(state.Payload).RootElement;
        Assert.False(j.GetProperty("off").GetBoolean());
        Assert.Equal(start, j.GetProperty("nextStart").GetDateTimeOffset());
        Assert.Contains(broker.Published, m => m.Topic == "homeassistant/binary_sensor/pm_ab12_outages/outage_now/config");
        Assert.Contains(broker.Published, m => m.Topic == "homeassistant/sensor/pm_ab12_outages/next_outage/config"
                                              && m.Payload.Contains("\"device_class\":\"timestamp\""));
    }

    [Fact]
    public async Task AWrongPasswordIsShownAndTheUserAndPasswordAreSent()
    {
        await using var broker = new FakeBroker { ConnackCode = 4 };
        await using var bridge = MqttBridge.Start(new Data(), new MqttSettings("127.0.0.1", broker.Port, false, "home", "wrong", "ab12"));
        var until = DateTime.UtcNow.AddSeconds(10);
        while (bridge.Problem is null && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Contains("user name or password", bridge.Problem);
        Assert.False(bridge.Connected);
        Assert.Equal("home", broker.User);
        Assert.Equal("wrong", broker.Password);
    }

    [Fact]
    public async Task HomeAssistantStartingGetsTheSensorsAgain()
    {
        await using var broker = new FakeBroker();
        await using var bridge = MqttBridge.Start(new Data(), new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12"));
        await broker.WaitForAsync(m => m.Topic == HomeAssistant.StateTopic(Id));
        var configs = broker.Published.Count(m => m.Topic.EndsWith("/battery/config"));
        await broker.SendAsync("homeassistant/status", "online");
        var until = DateTime.UtcNow.AddSeconds(10);
        while (broker.Published.Count(m => m.Topic.EndsWith("/battery/config")) == configs && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Equal(configs + 1, broker.Published.Count(m => m.Topic.EndsWith("/battery/config")));
    }

    [Fact]
    public async Task WithRemoteControlTheOutputsAreSwitches()
    {
        await using var broker = new FakeBroker();
        var data = new Data();
        await using var bridge = MqttBridge.Start(data, new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12", Control: true));
        var config = await broker.WaitForAsync(m => m.Topic == $"homeassistant/switch/{Id}/ac_output/config");
        var j = JsonDocument.Parse(config.Payload).RootElement;
        Assert.Equal($"powermonitor/{Id}/ac/set", j.GetProperty("command_topic").GetString());
        Assert.Equal("ON", j.GetProperty("payload_on").GetString());
        // The sensor kind goes away: an empty retained config.
        Assert.Contains(broker.Published, m => m.Topic == $"homeassistant/binary_sensor/{Id}/ac_output/config" && m.Payload == "" && m.Retain);
        Assert.Contains("powermonitor/+/ac/set", broker.Subscribed);

        await broker.SendAsync($"powermonitor/{Id}/ac/set", "OFF");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (data.Switches.IsEmpty && DateTime.UtcNow < until) await Task.Delay(20);
        Assert.Equal((Output.Ac, false, "Home Assistant (MQTT)"), Assert.Single(data.Switches));
    }

    [Fact]
    public async Task KeptAndStrangeCommandsSwitchNothing()
    {
        await using var broker = new FakeBroker();
        var data = new Data();
        await using var bridge = MqttBridge.Start(data, new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12", Control: true));
        await broker.WaitForAsync(m => m.Topic == HomeAssistant.StateTopic(Id));
        await broker.SendAsync($"powermonitor/{Id}/ac/set", "OFF", retain: true); // left on the broker from before
        await broker.SendAsync($"powermonitor/{Id}/ac/set", "maybe");
        await broker.SendAsync("powermonitor/pm_000000000000/ac/set", "OFF"); // another device
        await Task.Delay(500);
        Assert.Empty(data.Switches);
    }

    [Fact]
    public async Task WithoutRemoteControlTheOutputsOnlyShow()
    {
        await using var broker = new FakeBroker();
        var data = new Data();
        await using var bridge = MqttBridge.Start(data, new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12"));
        await broker.WaitForAsync(m => m.Topic == $"homeassistant/binary_sensor/{Id}/ac_output/config" && m.Payload.Length > 0);
        Assert.Contains(broker.Published, m => m.Topic == $"homeassistant/switch/{Id}/ac_output/config" && m.Payload == "");
        Assert.DoesNotContain("powermonitor/+/ac/set", broker.Subscribed);
        await broker.SendAsync($"powermonitor/{Id}/ac/set", "OFF");
        await Task.Delay(300);
        Assert.Empty(data.Switches);
    }

    [Fact]
    public async Task ABrokerThatGoesAwayIsConnectedToAgain()
    {
        await using var broker = new FakeBroker();
        await using var bridge = MqttBridge.Start(new Data(), new MqttSettings("127.0.0.1", broker.Port, false, null, null, "ab12"));
        await broker.WaitForAsync(m => m.Topic == HomeAssistant.StateTopic(Id));
        var onlines = broker.Published.Count(m => m.Payload == "online" && m.Topic.EndsWith("/availability"));
        broker.DropClients();
        var until = DateTime.UtcNow.AddSeconds(20);
        while (broker.Published.Count(m => m.Payload == "online" && m.Topic.EndsWith("/availability")) == onlines && DateTime.UtcNow < until)
            await Task.Delay(50);
        Assert.True(broker.Published.Count(m => m.Payload == "online" && m.Topic.EndsWith("/availability")) > onlines);
    }
}

public class ProtectedTextTests
{
    [Fact]
    public void APasswordComesBackOnlyForThisUser()
    {
        if (!OperatingSystem.IsWindows()) return; // DPAPI is Windows's; CI runs this on Windows.
        var stored = ProtectedText.Protect("pässword");
        Assert.DoesNotContain("pässword", stored);
        Assert.Equal("pässword", ProtectedText.Unprotect(stored));
        Assert.Null(ProtectedText.Unprotect("bm90IG91cnM=")); // base64, but not DPAPI's
        Assert.Null(ProtectedText.Unprotect("not base64!"));
        Assert.Null(ProtectedText.Unprotect(null));
    }
}
