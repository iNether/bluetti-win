// SPDX-License-Identifier: GPL-2.0-or-later
// A small MQTT 3.1.1 client: connect (with a last will), publish, subscribe and keep
// the link alive. Enough for Home Assistant; no library needed. New in the Windows port.
// QoS 0 for what it sends; a QoS 1 message it receives is acknowledged.

using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace Bluetti.Core.Mqtt;

/// <param name="Host">The broker's name or IP address.</param>
/// <param name="Password">Plain text, held only in memory while connecting; never logged.</param>
/// <param name="Will">Published by the broker, retained, if the link drops without a goodbye.</param>
public sealed record MqttConnectOptions(string Host, int Port, bool Tls, string ClientId, string? User = null, string? Password = null,
    (string Topic, string Payload)? Will = null, int KeepAliveSeconds = 60)
{
    // Keep the password out of logs and exceptions that print the record.
    public override string ToString() => $"{Host}:{Port}{(Tls ? " TLS" : "")} as {ClientId}";
}

public sealed class MqttException(string message) : Exception(message);

public sealed class MqttClient : IAsyncDisposable
{
    const int MaxPacket = 256 * 1024;

    readonly Stream _stream;
    readonly TcpClient? _tcp;
    readonly SemaphoreSlim _write = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    readonly TaskCompletionSource<byte> _connack = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly int _keepAlive;
    Task? _reader;
    Task? _pinger;
    int _packetId;
    long _lastHeard = Environment.TickCount64;

    MqttClient(Stream stream, TcpClient? tcp, int keepAlive)
    {
        _stream = stream;
        _tcp = tcp;
        _keepAlive = keepAlive;
    }

    /// <summary>
    /// A message on a subscribed topic: topic, payload, and whether the broker kept it from
    /// before (retained) rather than passing it on now. Raised on the client's reading thread.
    /// </summary>
    public event Action<string, byte[], bool>? Received;

    /// <summary>The link dropped (or the broker stopped answering). Raised once.</summary>
    public event Action<Exception?>? Closed;

    public bool IsConnected { get; private set; }

    public static async Task<MqttClient> ConnectAsync(MqttConnectOptions options, CancellationToken ct, TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(options.Host, options.Port, deadline.Token);
            Stream stream = tcp.GetStream();
            if (options.Tls)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = options.Host }, deadline.Token);
                stream = ssl;
            }
            var client = new MqttClient(stream, tcp, options.KeepAliveSeconds);
            try
            {
                await client.HandshakeAsync(options, deadline.Token);
            }
            catch
            {
                await client.DisposeAsync();
                throw;
            }
            return client;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new MqttException(Loc.F("The broker at {0} didn't answer.", options.Host));
        }
        catch (Exception e) when (e is SocketException or System.Security.Authentication.AuthenticationException or IOException)
        {
            tcp.Dispose();
            throw new MqttException(e is System.Security.Authentication.AuthenticationException
                ? Loc.F("The broker at {0} has no certificate Windows trusts.", options.Host)
                : Loc.F("Can't reach the broker at {0}.", options.Host));
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>For tests: a client over a stream that is already open.</summary>
    internal static async Task<MqttClient> ConnectAsync(Stream stream, MqttConnectOptions options, CancellationToken ct)
    {
        var client = new MqttClient(stream, null, options.KeepAliveSeconds);
        await client.HandshakeAsync(options, ct);
        return client;
    }

    async Task HandshakeAsync(MqttConnectOptions o, CancellationToken ct)
    {
        var body = new List<byte>();
        Str(body, "MQTT");
        body.Add(4); // 3.1.1
        byte flags = 0x02; // clean session
        if (o.Will is not null) flags |= 0x04 | 0x20; // will, retained, QoS 0
        if (!string.IsNullOrEmpty(o.User))
        {
            flags |= 0x80;
            if (o.Password is not null) flags |= 0x40;
        }
        body.Add(flags);
        body.Add((byte)(o.KeepAliveSeconds >> 8));
        body.Add((byte)o.KeepAliveSeconds);
        Str(body, o.ClientId);
        if (o.Will is { } will)
        {
            Str(body, will.Topic);
            Bin(body, Encoding.UTF8.GetBytes(will.Payload));
        }
        if (!string.IsNullOrEmpty(o.User))
        {
            Str(body, o.User);
            if (o.Password is not null) Str(body, o.Password);
        }
        await SendAsync(0x10, body, ct);
        _reader = Task.Run(ReadLoopAsync);
        var code = await _connack.Task.WaitAsync(ct);
        if (code != 0)
            throw new MqttException(code switch
            {
                1 => Loc.T("The broker doesn't speak MQTT 3.1.1."),
                2 => Loc.T("The broker turned down the app's client ID."),
                3 => Loc.T("The broker is unavailable just now."),
                4 => Loc.T("The broker turned down the user name or password."),
                5 => Loc.T("The broker says this user may not connect."),
                _ => Loc.F("The broker refused the connection (code {0}).", code),
            });
        IsConnected = true;
        _pinger = Task.Run(PingLoopAsync);
    }

    public Task PublishAsync(string topic, string payload, bool retain, CancellationToken ct = default) =>
        PublishAsync(topic, Encoding.UTF8.GetBytes(payload), retain, ct);

    public async Task PublishAsync(string topic, byte[] payload, bool retain, CancellationToken ct = default)
    {
        var body = new List<byte>(topic.Length + payload.Length + 4);
        Str(body, topic);
        body.AddRange(payload);
        await SendAsync((byte)(0x30 | (retain ? 1 : 0)), body, ct);
    }

    /// <summary>Asks for messages on these topics, at QoS 1 at most.</summary>
    public async Task SubscribeAsync(IEnumerable<string> topics, CancellationToken ct = default)
    {
        var body = new List<byte>();
        var id = NextId();
        body.Add((byte)(id >> 8));
        body.Add((byte)id);
        foreach (var t in topics)
        {
            Str(body, t);
            body.Add(1);
        }
        await SendAsync(0x82, body, ct);
    }

    ushort NextId()
    {
        var id = (ushort)Interlocked.Increment(ref _packetId);
        return id == 0 ? NextId() : id;
    }

    async Task SendAsync(byte header, List<byte> body, CancellationToken ct)
    {
        if (body.Count > MaxPacket) throw new MqttException("message too large");
        var packet = new byte[1 + 4 + body.Count];
        packet[0] = header;
        var n = 1;
        var length = body.Count;
        do
        {
            var b = (byte)(length % 128);
            length /= 128;
            if (length > 0) b |= 0x80;
            packet[n++] = b;
        } while (length > 0);
        body.CopyTo(packet, n);
        n += body.Count;
        await _write.WaitAsync(ct);
        try
        {
            await _stream.WriteAsync(packet.AsMemory(0, n), ct);
            await _stream.FlushAsync(ct);
        }
        finally
        {
            _write.Release();
        }
    }

    async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            var head = new byte[1];
            while (!_stop.IsCancellationRequested)
            {
                await _stream.ReadExactlyAsync(head, _stop.Token);
                var length = 0;
                for (int i = 0, mul = 1; ; i++, mul *= 128)
                {
                    if (i == 4) throw new MqttException("bad packet length");
                    var b = new byte[1];
                    await _stream.ReadExactlyAsync(b, _stop.Token);
                    length += (b[0] & 0x7F) * mul;
                    if ((b[0] & 0x80) == 0) break;
                }
                if (length > MaxPacket) throw new MqttException("packet too large");
                var body = new byte[length];
                await _stream.ReadExactlyAsync(body, _stop.Token);
                Interlocked.Exchange(ref _lastHeard, Environment.TickCount64);
                await HandleAsync(head[0], body);
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or ObjectDisposedException or OperationCanceledException
                                  or MqttException or SocketException)
        {
            if (!_stop.IsCancellationRequested) error = e;
        }
        finally
        {
            IsConnected = false;
            _connack.TrySetException(new MqttException(Loc.T("The broker closed the connection.")));
            if (!_stop.IsCancellationRequested) Closed?.Invoke(error);
        }
    }

    async Task HandleAsync(byte header, byte[] body)
    {
        switch (header >> 4)
        {
            case 2: // CONNACK
                if (body.Length >= 2) _connack.TrySetResult(body[1]);
                break;
            case 3: // PUBLISH
            {
                var qos = (header >> 1) & 3;
                var topicLength = BinaryPrimitives.ReadUInt16BigEndian(body);
                var topic = Encoding.UTF8.GetString(body, 2, topicLength);
                var at = 2 + topicLength;
                if (qos > 0)
                {
                    var id = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(at));
                    at += 2;
                    await SendAsync(0x40, [(byte)(id >> 8), (byte)id], _stop.Token); // PUBACK
                }
                Received?.Invoke(topic, body[at..], (header & 1) == 1);
                break;
            }
            // SUBACK, PINGRESP, PUBACK: nothing to do beyond noting the broker is there.
        }
    }

    async Task PingLoopAsync()
    {
        try
        {
            var every = TimeSpan.FromSeconds(Math.Max(5, _keepAlive / 2));
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(every, _stop.Token);
                if (Environment.TickCount64 - Interlocked.Read(ref _lastHeard) > _keepAlive * 1500L)
                {
                    // The broker is gone without closing the socket: drop it so the reader ends.
                    _stream.Dispose();
                    return;
                }
                await SendAsync(0xC0, [], _stop.Token);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { }
    }

    static void Str(List<byte> to, string s) => Bin(to, Encoding.UTF8.GetBytes(s));

    static void Bin(List<byte> to, byte[] bytes)
    {
        to.Add((byte)(bytes.Length >> 8));
        to.Add((byte)bytes.Length);
        to.AddRange(bytes);
    }

    /// <summary>Says goodbye (so the will isn't sent) and closes.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested) return;
        if (IsConnected)
        {
            try
            {
                using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await SendAsync(0xE0, [], quick.Token);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or SocketException) { }
        }
        IsConnected = false;
        _stop.Cancel();
        _stream.Dispose();
        _tcp?.Dispose();
        foreach (var t in new[] { _reader, _pinger })
            if (t is not null)
                try { await t; } catch { }
        _stop.Dispose();
    }
}
