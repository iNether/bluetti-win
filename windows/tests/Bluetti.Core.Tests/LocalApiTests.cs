// SPDX-License-Identifier: GPL-2.0-or-later
// The local API: its JSON and its server, on a free port of this machine.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bluetti.Core.Brands;
using Bluetti.Core.LocalApi;
using Xunit;

namespace Bluetti.Core.Tests;

public class LocalApiJsonTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.FromHours(2));

    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void StatusSaysNullForWhatTheStationDoesNotSend()
    {
        var reading = new Reading
        {
            Model = "AC500", Updated = Now, Soc = 55, AcIn = 100, AcOut = 40.456, DcOut = null, DcIn = null,
            AcOn = true, CanSwitch = new HashSet<Output> { Output.Ac, Output.Dc },
        };
        var j = Parse(ApiJson.Status(new ApiState(reading, new StationInfo("AC500", "2300000000001"), "Garage", true, "old problem",
            new Eta.ToEmpty(90), Now)));

        Assert.Equal(ApiJson.Schema, j.GetProperty("schema").GetInt32());
        Assert.True(j.GetProperty("connected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("problem").ValueKind); // only while not connected
        var device = j.GetProperty("device");
        Assert.Equal("BLUETTI", device.GetProperty("brand").GetString(), ignoreCase: true);
        Assert.Equal("AC500", device.GetProperty("model").GetString());
        Assert.Equal("Garage", device.GetProperty("name").GetString());
        Assert.Equal("station", device.GetProperty("kind").GetString());
        Assert.False(device.TryGetProperty("serial", out _)); // the serial stays in the app

        var battery = j.GetProperty("battery");
        Assert.Equal(55, battery.GetProperty("percent").GetDouble());
        Assert.Equal(3072, battery.GetProperty("capacityWh").GetDouble()); // one pack
        Assert.Equal(JsonValueKind.Null, battery.GetProperty("volts").ValueKind);
        Assert.Equal("toEmpty", battery.GetProperty("estimate").GetString());
        Assert.Equal(90, battery.GetProperty("estimateMinutes").GetInt32());

        Assert.Equal(100, j.GetProperty("input").GetProperty("acWatts").GetDouble());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("input").GetProperty("dcWatts").ValueKind);
        Assert.Equal(40.46, j.GetProperty("output").GetProperty("acWatts").GetDouble()); // two decimals
        Assert.Equal(JsonValueKind.Null, j.GetProperty("output").GetProperty("dcWatts").ValueKind);
        Assert.Equal(JsonValueKind.Null, j.GetProperty("grid").GetProperty("volts").ValueKind);

        var ac = j.GetProperty("outputs").GetProperty("ac");
        Assert.True(ac.GetProperty("on").GetBoolean());
        Assert.True(ac.GetProperty("switchable").GetBoolean());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("outputs").GetProperty("dc").GetProperty("on").ValueKind);
    }

    [Fact]
    public void StatusWithoutAReadingSaysWhy()
    {
        var j = Parse(ApiJson.Status(new ApiState(null, null, null, false, "Can't reach the station.", null, Now)));
        Assert.False(j.GetProperty("connected").GetBoolean());
        Assert.Equal("Can't reach the station.", j.GetProperty("problem").GetString());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("device").ValueKind);
        Assert.Equal(JsonValueKind.Null, j.GetProperty("updated").ValueKind);
        Assert.Equal(JsonValueKind.Null, j.GetProperty("battery").GetProperty("percent").ValueKind);
        Assert.Equal(JsonValueKind.Null, j.GetProperty("battery").GetProperty("estimate").ValueKind);
        Assert.False(j.GetProperty("outputs").GetProperty("ac").GetProperty("switchable").GetBoolean());
    }

    [Fact]
    public void InvertersAndBatteriesSayWhatTheyAre()
    {
        var inverter = new Reading { Model = "SUN-5K", Brand = Brand.Deye, IsInverter = true, GridWatts = -250.5, GridVoltage = 231, BatteryWatts = -800 };
        var j = Parse(ApiJson.Status(new ApiState(inverter, null, null, true, null, new Eta.Charged(), Now)));
        Assert.Equal("inverter", j.GetProperty("device").GetProperty("kind").GetString());
        Assert.Equal(-250.5, j.GetProperty("grid").GetProperty("watts").GetDouble());
        Assert.Equal(-800, j.GetProperty("battery").GetProperty("watts").GetDouble());
        Assert.Equal("charged", j.GetProperty("battery").GetProperty("estimate").GetString());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("battery").GetProperty("estimateMinutes").ValueKind);
    }

    [Fact]
    public void HistoryKeepsOrderAndDropsUnknownPercent()
    {
        var t = Now.ToUnixTimeSeconds();
        var j = Parse(ApiJson.History([new HistoryPoint(t - 60, 10, 20, 50), new HistoryPoint(t, 0, 5, double.NaN)], true, Now));
        Assert.True(j.GetProperty("gathering").GetBoolean());
        var points = j.GetProperty("points");
        Assert.Equal(2, points.GetArrayLength());
        Assert.Equal(Now.AddMinutes(-1), points[0].GetProperty("time").GetDateTimeOffset());
        Assert.Equal(50, points[0].GetProperty("percent").GetDouble());
        Assert.Equal(JsonValueKind.Null, points[1].GetProperty("percent").ValueKind);
        Assert.Equal(5, points[1].GetProperty("outputWatts").GetDouble());
    }

    [Fact]
    public void StatusSaysWhetherRemoteControlIsOn()
    {
        Assert.False(Parse(ApiJson.Status(new ApiState(null, null, null, false, null, null, Now))).GetProperty("remoteControl").GetBoolean());
        Assert.True(Parse(ApiJson.Status(new ApiState(null, null, null, false, null, null, Now, RemoteControl: true))).GetProperty("remoteControl").GetBoolean());
    }

    [Fact]
    public void EverySwitchIsLoggedWithWhoAndWhen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"control-{Guid.NewGuid():N}.log");
        try
        {
            var at = new DateTimeOffset(2026, 12, 19, 13, 40, 5, TimeSpan.FromHours(2));
            ControlLog.Write("API from 192.168.1.20", Output.Ac, false, new SwitchResult("ok", false, true, ""), at, path);
            ControlLog.Write("Home Assistant (MQTT)", Output.Dc, true, SwitchResult.Refused("not_connected", "no station"), at, path);
            var lines = File.ReadAllLines(path);
            Assert.Equal("2026-12-19 13:40:05 +02:00 API from 192.168.1.20: AC off, confirmed", lines[0]);
            Assert.Equal("2026-12-19 13:40:05 +02:00 Home Assistant (MQTT): DC on, not_connected (no station)", lines[1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TokensAreLongRandomAndSafeInAnAddress()
    {
        var a = LocalApiServer.NewToken();
        var b = LocalApiServer.NewToken();
        Assert.NotEqual(a, b);
        Assert.Equal(43, a.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
    }

    [Fact]
    public void SettingsKeepTheApiOffUntilItHasAToken()
    {
        Assert.Null(new AppSettings().LocalApiOptions);
        Assert.Null(new AppSettings { LocalApi = true }.LocalApiOptions);
        Assert.Null(new AppSettings { LocalApiToken = "t" }.LocalApiOptions);
        Assert.Equal(new ApiOptions(LocalApiServer.DefaultPort, false, "t"), new AppSettings { LocalApi = true, LocalApiToken = "t" }.LocalApiOptions);
        var odd = new AppSettings { LocalApiPort = 80 }.ToJson();
        Assert.Equal(LocalApiServer.DefaultPort, AppSettings.FromJson(odd)!.LocalApiPort);
    }
}

public sealed class LocalApiServerTests : IAsyncLifetime
{
    sealed class FakeData : IApiData
    {
        public Reading? Reading = new() { Model = "AC180", Soc = 80, AcIn = 0, AcOut = 120, DcIn = 300 };
        public string? Outages;
        public ApiState State() => new(Reading, new StationInfo("AC180", null), null, true, null, null, DateTimeOffset.Now);
        public IReadOnlyList<HistoryPoint> History(double seconds)
        {
            LastSeconds = seconds;
            return [new HistoryPoint(1_800_000_000, 300, 120, 80)];
        }
        public double LastSeconds;
        public bool Gathering => true;
        public string? OutagesJson() => Outages;
        public bool Control;
        public bool RemoteControl => Control;
        public readonly List<(Output Output, bool On, string Source)> Switches = [];
        public Task<SwitchResult> SwitchAsync(Output output, bool on, string source, CancellationToken ct)
        {
            lock (Switches) Switches.Add((output, on, source));
            return Task.FromResult(new SwitchResult("ok", on, true, "Switched."));
        }
    }

    const string Token = "test-token-0123456789";
    readonly FakeData _data = new();
    LocalApiServer _local = null!;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public Task InitializeAsync()
    {
        _local = LocalApiServer.Start(_data, new ApiOptions(0, false, Token));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _local.DisposeAsync();
    }

    string Url(string path, int? port = null) => $"http://127.0.0.1:{port ?? _local.Port}{path}";

    [Fact]
    public async Task StatusIsJson()
    {
        var response = await _http.GetAsync(Url("/api/v1/status"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var j = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(80, j.GetProperty("battery").GetProperty("percent").GetDouble());
        Assert.Equal(300, j.GetProperty("input").GetProperty("dcWatts").GetDouble());
    }

    [Fact]
    public async Task TheIndexListsTheEndpoints()
    {
        var text = await _http.GetStringAsync(Url("/api/v1"));
        Assert.Contains("/api/v1/status", text);
        Assert.DoesNotContain("/api/v1/outages", text);
        _data.Outages = "{\"schema\":1}";
        Assert.Contains("/api/v1/outages", await _http.GetStringAsync(Url("/api/v1")));
        Assert.Equal("{\"schema\":1}", await _http.GetStringAsync(Url("/api/v1/outages")));
    }

    [Theory]
    [InlineData("/api/v1/outages", HttpStatusCode.NotFound)] // not in this build
    [InlineData("/nothing", HttpStatusCode.NotFound)]
    [InlineData("/api/v1/history?minutes=0", HttpStatusCode.BadRequest)]
    [InlineData("/api/v1/history?minutes=1441", HttpStatusCode.BadRequest)]
    public async Task WrongAddressesAreRefused(string path, HttpStatusCode expected)
    {
        var response = await _http.GetAsync(Url(path));
        Assert.Equal(expected, response.StatusCode);
        var j = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.False(string.IsNullOrEmpty(j.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task HistoryAsksForTheMinutesGiven()
    {
        var text = await _http.GetStringAsync(Url("/api/v1/history?minutes=15"));
        Assert.Equal(15 * 60, _data.LastSeconds);
        Assert.Equal(1, JsonDocument.Parse(text).RootElement.GetProperty("points").GetArrayLength());
        await _http.GetStringAsync(Url("/api/v1/history"));
        Assert.Equal(60 * 60, _data.LastSeconds);
    }

    [Fact]
    public async Task OnlyGetIsServed()
    {
        var response = await _http.PostAsync(Url("/api/v1/status"), new StringContent("{}"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Contains("GET", response.Content.Headers.Allow);
    }

    [Fact]
    public async Task AnotherHostNameIsRefusedOnThisPc()
    {
        // A web page that points its own name at 127.0.0.1 still sends that name.
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/v1/status"));
        request.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(request)).StatusCode);

        using var local = new HttpRequestMessage(HttpMethod.Get, Url("/api/v1/status"));
        local.Headers.Host = $"localhost:{_local.Port}";
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(local)).StatusCode);
    }

    [Fact]
    public async Task TheHomeNetworkNeedsTheToken()
    {
        await using var lan = LocalApiServer.Start(_data, new ApiOptions(0, true, Token));
        var url = Url("/api/v1/status", lan.Port);

        var none = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
        Assert.Contains(none.Headers.WwwAuthenticate, h => h.Scheme == "Bearer");

        using var wrong = new HttpRequestMessage(HttpMethod.Get, url);
        wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token + "x");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(wrong)).StatusCode);

        using var right = new HttpRequestMessage(HttpMethod.Get, url);
        right.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        right.Headers.Host = "my-pc:8765"; // any name is fine with the token
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(right)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync($"{url}?token={Token}")).StatusCode);
    }

    [Fact]
    public void ATakenPortThrows()
    {
        var ex = Assert.ThrowsAny<SocketException>(() => LocalApiServer.Start(_data, new ApiOptions(_local.Port, false, Token)));
        Assert.Equal(SocketError.AddressAlreadyInUse, ex.SocketErrorCode);
    }

    [Fact]
    public async Task EventsSendTheStatusNowAndOnEachReading()
    {
        using var response = await _http.GetAsync(Url("/api/v1/events"), HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        async Task<JsonElement> NextAsync()
        {
            string? line;
            while ((line = await reader.ReadLineAsync(cts.Token)) is not null)
                if (line.StartsWith("data: ", StringComparison.Ordinal)) return JsonDocument.Parse(line[6..]).RootElement;
            throw new EndOfStreamException();
        }

        Assert.Equal(80, (await NextAsync()).GetProperty("battery").GetProperty("percent").GetDouble());
        _data.Reading = _data.Reading! with { Soc = 81 };
        _local.Publish();
        Assert.Equal(81, (await NextAsync()).GetProperty("battery").GetProperty("percent").GetDouble());
    }

    static HttpRequestMessage Switch(string url, string body, string? token = Token, string type = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, type) };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    [Fact]
    public async Task SwitchingNeedsTheTokenEvenOnThisPc()
    {
        _data.Control = true;
        using var none = Switch(Url("/api/v1/outputs/ac"), "{\"on\":false}", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(none)).StatusCode);
        // The token in the address is fine for reading, not for switching.
        using var inAddress = Switch(Url($"/api/v1/outputs/ac?token={Token}"), "{\"on\":false}", token: null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.SendAsync(inAddress)).StatusCode);
        Assert.Empty(_data.Switches);
    }

    [Fact]
    public async Task SwitchingNeedsRemoteControlOn()
    {
        using var request = Switch(Url("/api/v1/outputs/dc"), "{\"on\":true}");
        var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("remote_control_off", await response.Content.ReadAsStringAsync());
        Assert.Empty(_data.Switches);
    }

    [Theory]
    [InlineData("{\"on\":\"yes\"}", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("{}", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("on=true", "application/x-www-form-urlencoded", HttpStatusCode.UnsupportedMediaType)]
    public async Task SwitchingTakesOnlyJson(string body, string type, HttpStatusCode expected)
    {
        _data.Control = true;
        using var request = Switch(Url("/api/v1/outputs/ac"), body, type: type);
        Assert.Equal(expected, (await _http.SendAsync(request)).StatusCode);
        Assert.Empty(_data.Switches);
    }

    [Fact]
    public async Task SwitchingSaysWhatTheStationDid()
    {
        _data.Control = true;
        using var request = Switch(Url("/api/v1/outputs/dc"), "{\"on\":false}");
        var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var j = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("dc", j.GetProperty("output").GetString());
        Assert.True(j.GetProperty("confirmed").GetBoolean());
        Assert.False(j.GetProperty("on").GetBoolean());
        Assert.Equal((Output.Dc, false, "API on this PC"), Assert.Single(_data.Switches));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.GetAsync(Url("/api/v1/outputs/dc"))).StatusCode);
    }

    [Fact]
    public async Task ARequestThatIsNotHttpGetsBadRequest()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _local.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("hello\r\n\r\n"));
        var answer = await new StreamReader(stream).ReadToEndAsync();
        Assert.StartsWith("HTTP/1.1 400", answer);
    }
}
