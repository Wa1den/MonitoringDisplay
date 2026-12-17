using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace MonitoringDisplay.DiscordVoice;

/// <summary>Discord answered a command with an error.</summary>
sealed class RpcException(int code, string message) : Exception(message)
{
    public int Code => code;
}

/// <summary>An event of the client: its name and data.</summary>
readonly record struct RpcEvent(string Name, JsonElement Data);

/// <summary>
/// The local RPC of the Discord client: a named pipe with frames of an opcode, a length and JSON.
/// https://docs.discord.com/developers/topics/rpc
/// </summary>
sealed class RpcClient : IDisposable
{
#if FAKE
    const string PipeName = "fake-discord-ipc-";   // сборка для проб с подставным клиентом
#else
    const string PipeName = "discord-ipc-";
#endif
    const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4;
    const int MaxFrame = 16 * 1024 * 1024;

    static readonly TimeSpan Answer = TimeSpan.FromSeconds(10);

    readonly NamedPipeClientStream _pipe;
    readonly CancellationTokenSource _closed = new();
    readonly SemaphoreSlim _write = new(1, 1);
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _waiting = new();
    readonly Channel<RpcEvent> _events = Channel.CreateUnbounded<RpcEvent>();

    RpcClient(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>What the client reports; completes with an error when the pipe closes.</summary>
    public ChannelReader<RpcEvent> Events => _events.Reader;

    /// <summary>Connects to the running client; null if Discord is not running.</summary>
    public static async Task<RpcClient?> ConnectAsync(string application, CancellationToken token)
    {
        // список каналов вместо подключения наугад: то ждёт появления канала и кончается исключением
        var name = Directory.GetFiles(@"\\.\pipe\").Select(p => Path.GetFileName(p)!)
            .Where(p => p.StartsWith(PipeName, StringComparison.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault();
        if (name == null) return null;

        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var client = new RpcClient(pipe);
        try
        {
            await pipe.ConnectAsync(2000, token);
            await client.SendAsync(Handshake, new { v = 1, client_id = application }, token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Answer);
            await client.ReadAsync(limit.Token);   // READY; отказ приходит кадром Close
            _ = Task.Run(client.ReadLoopAsync, CancellationToken.None);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>Sends a command and returns its data. Without <paramref name="limit"/> waits 10 s.</summary>
    public async Task<JsonElement> CommandAsync(string command, object args, CancellationToken token, string? evt = null, TimeSpan? limit = null)
    {
        string nonce = Guid.NewGuid().ToString();
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[nonce] = answer;
        try
        {
            if (_closed.IsCancellationRequested) throw new IOException("Discord закрыл канал");
            var message = new Dictionary<string, object> { ["cmd"] = command, ["args"] = args, ["nonce"] = nonce };
            if (evt != null) message["evt"] = evt;
            await SendAsync(Frame, message, token);
            return await answer.Task.WaitAsync(limit ?? Answer, token);
        }
        finally { _waiting.TryRemove(nonce, out _); }
    }

    async Task SendAsync(int opcode, object data, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(data);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        await _write.WaitAsync(token);
        try { await _pipe.WriteAsync(frame, token); }
        finally { _write.Release(); }
    }

    /// <summary>The next frame with a message; answers pings on the way.</summary>
    async Task<JsonElement> ReadAsync(CancellationToken token)
    {
        var head = new byte[8];
        while (true)
        {
            await _pipe.ReadExactlyAsync(head, token);
            int opcode = BinaryPrimitives.ReadInt32LittleEndian(head), length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
            if (length is < 0 or > MaxFrame) throw new InvalidDataException("неверная длина кадра: " + length);
            var body = new byte[length];
            await _pipe.ReadExactlyAsync(body, token);
            var data = length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(body);
            if (opcode == Ping) await SendAsync(Pong, data, token);
            else if (opcode == Close) throw Error(data);
            else if (opcode == Frame) return data;
        }
    }

    static RpcException Error(JsonElement data) => new(
        data.TryGetProperty("code", out var code) && code.TryGetInt32(out int n) ? n : 0, data.Text("message") ?? "ошибка Discord");

    async Task ReadLoopAsync()
    {
        Exception? end = null;
        try
        {
            while (true)
            {
                var message = await ReadAsync(_closed.Token);
                var data = message.TryGetProperty("data", out var d) ? d : default;
                string? name = message.Text("evt");
                if (message.Text("nonce") is { } nonce)
                {
                    if (!_waiting.TryRemove(nonce, out var answer)) continue;
                    if (name == "ERROR") answer.TrySetException(Error(data));
                    else answer.TrySetResult(data);
                }
                else if (name != null) _events.Writer.TryWrite(new RpcEvent(name, data));
            }
        }
        catch (Exception ex) { end = ex is EndOfStreamException ? new IOException("Discord закрыл канал") : ex; }
        _closed.Cancel();
        _events.Writer.TryComplete(end);
        foreach (var answer in _waiting.Values) answer.TrySetException(end);
    }

    public void Dispose()
    {
        _closed.Cancel();
        _pipe.Dispose();
    }
}

static class Json
{
    /// <summary>A string property; null if it is missing, null or of another type.</summary>
    public static string? Text(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Flag(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static double? Number(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
