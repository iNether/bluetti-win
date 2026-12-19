// SPDX-License-Identifier: GPL-2.0-or-later
// A small HTTP server inside the app, so other apps and scripts can read what it
// reads. New in the Windows port. Off by default. It listens on this PC only
// (127.0.0.1 and ::1) unless the user turns on the home network, and then every
// request needs the token shown in Settings. Read only: nothing it serves reaches
// the station.
//
// Plain HTTP/1.1 on a socket, not HttpListener: listening on the network through
// HttpListener needs an administrator to reserve the address first.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Bluetti.Core.LocalApi;

/// <summary>What the server reads from the app. Called from the server's threads.</summary>
public interface IApiData
{
    ApiState State();

    /// <summary>The kept history of the last <paramref name="seconds"/>, oldest first.</summary>
    IReadOnlyList<HistoryPoint> History(double seconds);

    /// <summary>False while Gather Data (Local) is off: the history is empty then.</summary>
    bool Gathering { get; }

    /// <summary>The planned outages as JSON, in builds that have them; null otherwise.</summary>
    string? OutagesJson() => null;

    /// <summary>The planned outage now and next, in builds that have them; null otherwise (Home Assistant).</summary>
    OutageNow? Outage() => null;

    /// <summary>
    /// Switches an output for another app or Home Assistant, if Settings' Allow remote control
    /// is on, and logs it. <paramref name="source"/> says who asked, for control.log.
    /// </summary>
    Task<SwitchResult> SwitchAsync(Output output, bool on, string source, CancellationToken ct) =>
        Task.FromResult(SwitchResult.Refused("remote_control_off", "Remote control is off in Power Monitor's Settings."));

    /// <summary>Settings' Allow remote control.</summary>
    bool RemoteControl => false;
}

/// <param name="Off">The grid is planned off now.</param>
/// <param name="NextStart">When the next outage starts (after the current one, if one is on).</param>
/// <param name="End">When the current outage is planned to end, or else the next one.</param>
public sealed record OutageNow(string Queue, bool Off, DateTimeOffset? NextStart, DateTimeOffset? End);

/// <param name="Port">The TCP port; 0 picks a free one (tests).</param>
/// <param name="Lan">Listen on the home network too; every request then needs the token.</param>
public sealed record ApiOptions(int Port, bool Lan, string Token);

public sealed class LocalApiServer : IAsyncDisposable
{
    public const int DefaultPort = 8765;
    public const int MinPort = 1024;

    /// <summary>A browser's EventSource can't send headers, so the token may also come as ?token=.</summary>
    public const string TokenParameter = "token";

    const int MaxConnections = 32;
    const int MaxSubscribers = 8;
    const int MaxHeader = 8192;
    const int MaxBody = 4096;
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(25);

    readonly IApiData _data;
    readonly ApiOptions _options;
    readonly Action<string>? _log;
    readonly List<TcpListener> _listeners = [];
    readonly CancellationTokenSource _stop = new();
    readonly List<Channel<string>> _subscribers = [];
    readonly List<Task> _loops = [];
    int _connections;

    LocalApiServer(IApiData data, ApiOptions options, Action<string>? log)
    {
        _data = data;
        _options = options;
        _log = log;
    }

    /// <summary>The port listened on (the one asked for, or the one picked for 0).</summary>
    public int Port { get; private set; }

    /// <summary>A new random token: 32 bytes, URL-safe base64.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Starts listening; throws <see cref="SocketException"/> when the port is taken.</summary>
    public static LocalApiServer Start(IApiData data, ApiOptions options, Action<string>? log = null)
    {
        if (string.IsNullOrEmpty(options.Token)) throw new ArgumentException("a token is needed", nameof(options));
        var server = new LocalApiServer(data, options, log);
        try
        {
            server.Listen();
        }
        catch
        {
            foreach (var l in server._listeners) l.Stop();
            throw;
        }
        return server;
    }

    void Listen()
    {
        if (_options.Lan)
        {
            // One dual-stack socket takes IPv4 and IPv6 from anywhere; IPv4 alone where IPv6 is off.
            TcpListener any;
            try
            {
                any = new TcpListener(IPAddress.IPv6Any, _options.Port);
                any.Server.DualMode = true;
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressFamilyNotSupported)
            {
                any = new TcpListener(IPAddress.Any, _options.Port);
            }
            Add(any);
        }
        else
        {
            Add(new TcpListener(IPAddress.Loopback, _options.Port));
            // "localhost" may mean ::1 first; a PC without IPv6 just skips it.
            try { Add(new TcpListener(IPAddress.IPv6Loopback, Port)); }
            catch (SocketException) { }
        }
        _log?.Invoke($"Local API listening on port {Port}{(_options.Lan ? ", home network too" : ", this PC only")}.");
    }

    void Add(TcpListener listener)
    {
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _listeners.Add(listener);
        _loops.Add(Task.Run(() => AcceptAsync(listener)));
    }

    /// <summary>A new reading or state: sent to everyone on /api/v1/events.</summary>
    public void Publish()
    {
        Channel<string>[] subscribers;
        lock (_subscribers) subscribers = [.. _subscribers];
        if (subscribers.Length == 0) return;
        var json = ApiJson.Status(_data.State());
        foreach (var s in subscribers) s.Writer.TryWrite(json);
    }

    async Task AcceptAsync(TcpListener listener)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (_stop.IsCancellationRequested) return;
                continue;
            }
            if (Interlocked.Increment(ref _connections) > MaxConnections)
            {
                Interlocked.Decrement(ref _connections);
                client.Dispose();
                continue;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(client); }
                catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                catch (Exception e) { _log?.Invoke($"Local API: {e.GetType().Name}: {e.Message}"); }
                finally
                {
                    client.Dispose();
                    Interlocked.Decrement(ref _connections);
                }
            });
        }
    }

    async Task HandleAsync(TcpClient client)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        HttpRequest? request;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            timeout.CancelAfter(RequestTimeout);
            request = await HttpRequest.ReadAsync(stream, MaxHeader, MaxBody, timeout.Token);
        }
        var ct = _stop.Token;
        if (request is not null && client.Client.RemoteEndPoint is IPEndPoint peer)
            request.Remote = peer.Address.IsIPv4MappedToIPv6 ? peer.Address.MapToIPv4() : peer.Address;
        if (request is null)
        {
            await RespondAsync(stream, 400, ApiJson.Error("bad_request", "Not an HTTP request this server understands."), ct);
            return;
        }
        // On this PC only, a page from elsewhere could still reach us by pointing its own
        // name at 127.0.0.1; it can't make the browser send "localhost" as the host.
        if (!_options.Lan && request.Host is { } host && !IsLocalHost(host))
        {
            await RespondAsync(stream, 403, ApiJson.Error("forbidden", "Use localhost or 127.0.0.1 to reach this server."), ct);
            return;
        }
        if (_options.Lan && !HasToken(request))
        {
            await RespondAsync(stream, 401, ApiJson.Error("unauthorized", "Send the token from Settings as \"Authorization: Bearer <token>\"."), ct,
                "WWW-Authenticate: Bearer\r\n");
            return;
        }

        var outages = _data.OutagesJson;
        switch (request.Path)
        {
            case "/" or "/api" or "/api/v1" or "/api/v1/":
                if (await GetOnlyAsync(stream, request, ct)) await RespondAsync(stream, 200, ApiJson.Index(_data.OutagesJson() is not null), ct);
                break;
            case "/api/v1/status":
                if (await GetOnlyAsync(stream, request, ct)) await RespondAsync(stream, 200, ApiJson.Status(_data.State()), ct);
                break;
            case "/api/v1/history":
                if (!await GetOnlyAsync(stream, request, ct)) break;
                var minutes = request.Query.TryGetValue("minutes", out var m) && int.TryParse(m, out var n) ? n : 60;
                if (minutes is < 1 or > 24 * 60)
                {
                    await RespondAsync(stream, 400, ApiJson.Error("bad_request", "minutes must be 1 to 1440."), ct);
                    break;
                }
                await RespondAsync(stream, 200, ApiJson.History(_data.History(minutes * 60.0), _data.Gathering, DateTimeOffset.Now), ct);
                break;
            case "/api/v1/outages" when outages() is not null:
                if (await GetOnlyAsync(stream, request, ct)) await RespondAsync(stream, 200, outages()!, ct);
                break;
            case "/api/v1/outputs/ac" or "/api/v1/outputs/dc":
                await SwitchAsync(stream, request, request.Path.EndsWith("ac") ? Output.Ac : Output.Dc, ct);
                break;
            case "/api/v1/events":
                if (await GetOnlyAsync(stream, request, ct)) await StreamEventsAsync(stream, ct);
                break;
            default:
                await RespondAsync(stream, 404, ApiJson.Error("not_found", "No such endpoint. See /api/v1."), ct);
                break;
        }
    }

    /// <summary>
    /// POST {"on": true|false}. Needs Settings' Allow remote control and the token in the
    /// Authorization header, even on this PC; the token in the address isn't enough here.
    /// </summary>
    async Task SwitchAsync(Stream stream, HttpRequest request, Output output, CancellationToken ct)
    {
        if (request.Method != "POST")
        {
            await RespondAsync(stream, 405, ApiJson.Error("method_not_allowed", "Switch an output with POST."), ct, "Allow: POST\r\n");
            return;
        }
        if (!HasToken(request, headerOnly: true))
        {
            await RespondAsync(stream, 401, ApiJson.Error("unauthorized",
                "Switching needs the token from Settings as \"Authorization: Bearer <token>\", also on this PC."), ct, "WWW-Authenticate: Bearer\r\n");
            return;
        }
        if (!_data.RemoteControl)
        {
            await RespondAsync(stream, 403, ApiJson.Error("remote_control_off", "Remote control is off in Power Monitor's Settings."), ct);
            return;
        }
        if (!(request.Headers.GetValueOrDefault("Content-Type") ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
        {
            await RespondAsync(stream, 415, ApiJson.Error("bad_request", "Send JSON: {\"on\": true} or {\"on\": false}."), ct);
            return;
        }
        bool on;
        try
        {
            using var doc = JsonDocument.Parse(request.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("on", out var value)
                || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new JsonException();
            on = value.GetBoolean();
        }
        catch (JsonException)
        {
            await RespondAsync(stream, 400, ApiJson.Error("bad_request", "Send JSON: {\"on\": true} or {\"on\": false}."), ct);
            return;
        }
        var from = _options.Lan && request.Remote is { } remote && !IPAddress.IsLoopback(remote) ? $"API from {remote}" : "API on this PC";
        var result = await _data.SwitchAsync(output, on, from, ct);
        await RespondAsync(stream, result.Done ? 200 : result.Code == "failed" ? 502 : 409, ApiJson.Switched(output, result), ct);
    }

    static async Task<bool> GetOnlyAsync(Stream stream, HttpRequest request, CancellationToken ct)
    {
        if (request.Method == "GET") return true;
        await RespondAsync(stream, 405, ApiJson.Error("method_not_allowed", "Only GET is served here."), ct, "Allow: GET\r\n");
        return false;
    }

    /// <summary>Server-sent events: the status now, then each new one, with a comment line to keep the link open.</summary>
    async Task StreamEventsAsync(Stream stream, CancellationToken ct)
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(4) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_subscribers)
        {
            if (_subscribers.Count >= MaxSubscribers) channel = null;
            else _subscribers.Add(channel);
        }
        if (channel is null)
        {
            await RespondAsync(stream, 503, ApiJson.Error("busy", "Too many event streams are open."), ct);
            return;
        }
        try
        {
            var head = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nCache-Control: no-store\r\nConnection: keep-alive\r\n\r\n";
            await WriteAsync(stream, head, ct);
            await WriteAsync(stream, Event(ApiJson.Status(_data.State())), ct);
            while (!ct.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(KeepAlive);
                string? json = null;
                try
                {
                    json = await channel.Reader.ReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                await WriteAsync(stream, json is null ? ": keep-alive\n\n" : Event(json), ct);
            }
        }
        finally
        {
            lock (_subscribers) _subscribers.Remove(channel);
        }
    }

    static string Event(string json) => $"event: status\ndata: {json}\n\n";

    bool HasToken(HttpRequest request, bool headerOnly = false)
    {
        string? given = null;
        if (request.Headers.TryGetValue("Authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            given = auth[7..].Trim();
        else if (!headerOnly && request.Query.TryGetValue(TokenParameter, out var q))
            given = q;
        return given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(_options.Token));
    }

    static bool IsLocalHost(string host)
    {
        // Drop the port: "localhost:8765", "[::1]:8765".
        var name = host.StartsWith('[') ? host[..(host.IndexOf(']') + 1)] : host.Split(':')[0];
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name is "127.0.0.1" or "[::1]";
    }

    static readonly Dictionary<int, string> Reasons = new()
    {
        [200] = "OK", [400] = "Bad Request", [401] = "Unauthorized", [403] = "Forbidden", [404] = "Not Found",
        [405] = "Method Not Allowed", [502] = "Bad Gateway", [409] = "Conflict", [413] = "Content Too Large", [415] = "Unsupported Media Type",
        [503] = "Service Unavailable",
    };

    internal static async Task RespondAsync(Stream stream, int status, string json, CancellationToken ct, string extraHeaders = "")
    {
        var body = Encoding.UTF8.GetBytes(json);
        var head = $"HTTP/1.1 {status} {Reasons.GetValueOrDefault(status, "Error")}\r\nContent-Type: application/json; charset=utf-8\r\n" +
                   $"Content-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n{extraHeaders}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    static async Task WriteAsync(Stream stream, string text, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
        await stream.FlushAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        foreach (var l in _listeners) l.Stop();
        // Not back on the caller's thread: the app stops the server from its UI thread and waits.
        try { await Task.WhenAll(_loops).ConfigureAwait(false); }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
        _stop.Dispose();
        _log?.Invoke("Local API stopped.");
    }
}

/// <summary>One HTTP/1.1 request: the request line, headers and a small body.</summary>
public sealed class HttpRequest
{
    public required string Method { get; init; }
    public required string Path { get; init; }
    public required IReadOnlyDictionary<string, string> Query { get; init; }
    public required IReadOnlyDictionary<string, string> Headers { get; init; }
    public byte[] Body { get; init; } = [];
    /// <summary>Who sent it, for control.log.</summary>
    public IPAddress? Remote { get; set; }
    public string? Host => Headers.GetValueOrDefault("Host");

    /// <summary>The request, or null when it is malformed or too large.</summary>
    public static async Task<HttpRequest?> ReadAsync(Stream stream, int maxHeader, int maxBody, CancellationToken ct)
    {
        var buffer = new byte[maxHeader];
        var got = 0;
        var end = -1;
        try
        {
            while (end < 0)
            {
                if (got == buffer.Length) return null;
                var n = await stream.ReadAsync(buffer.AsMemory(got), ct);
                if (n == 0) return null;
                got += n;
                end = buffer.AsSpan(0, got).IndexOf("\r\n\r\n"u8);
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        var lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || first[1].Length == 0 || first[1][0] != '/') return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) return null;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var (path, query) = SplitTarget(first[1]);
        var body = Array.Empty<byte>();
        if (headers.TryGetValue("Content-Length", out var lengthText))
        {
            if (!int.TryParse(lengthText, out var length) || length < 0 || length > maxBody) return null;
            body = new byte[length];
            var already = Math.Min(length, got - end - 4);
            Array.Copy(buffer, end + 4, body, 0, already);
            try
            {
                for (var at = already; at < length;)
                {
                    var n = await stream.ReadAsync(body.AsMemory(at), ct);
                    if (n == 0) return null;
                    at += n;
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
        else if (headers.ContainsKey("Transfer-Encoding")) return null;

        return new HttpRequest { Method = first[0], Path = path, Query = query, Headers = headers, Body = body };
    }

    static (string Path, Dictionary<string, string> Query) SplitTarget(string target)
    {
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        var q = target.IndexOf('?');
        if (q < 0) return (target, query);
        foreach (var pair in target[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Unescape(eq < 0 ? pair : pair[..eq]);
            query[key] = eq < 0 ? "" : Unescape(pair[(eq + 1)..]);
        }
        return (target[..q], query);
    }

    static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s.Replace('+', ' ')); }
        catch (UriFormatException) { return s; }
    }
}
