using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.DiscordVoice;

/// <summary>What there is to show.</summary>
enum CallState
{
    /// <summary>Discord is not running.</summary>
    Off,
    /// <summary>Discord asks the user for access.</summary>
    Asking,
    /// <summary>The user refused; asked again after the plugin or the program is restarted.</summary>
    Denied,
    Idle,
    InCall
}

/// <summary>A person in the call. Mute and deaf: 0 no, 1 by themselves, 2 by the server.</summary>
sealed record Person(string Id, string Name, string Avatar, int Mute, int Deaf, bool Speaking);

/// <summary>The call at a moment.</summary>
sealed record CallView(CallState State, string? Channel, DateTime Since, double? Ping, IReadOnlyList<double> Pings, IReadOnlyList<Person> People);

/// <summary>
/// Follows the voice call of the Discord client: connects, again after Discord restarts, and
/// keeps the state from its events. <see cref="View"/> may be read from any thread.
/// </summary>
sealed class Call(string application, string folder, Action<string> log) : IDisposable
{
    /// <summary>How many pings the chart keeps. Discord sent one every 5–15 s on 17.12.2026.</summary>
    const int PingCount = 40;

    /// <summary>
    /// How long a person counts as speaking after the end of a phrase. The panel takes the values
    /// once a second, and a phrase shorter than that would fall between two looks.
    /// </summary>
    static readonly TimeSpan Hold = TimeSpan.FromSeconds(1.1);

    /// <summary>
    /// How long the call still counts after leaving, for what it switches on the panel: a
    /// reconnection or a move to another channel does not switch the layout back and forth.
    /// </summary>
    static readonly TimeSpan Leaving = TimeSpan.FromSeconds(2);

    static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);
    static readonly string[] ChannelEvents = ["VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE", "SPEAKING_START", "SPEAKING_STOP"];

    sealed class Member
    {
        public required string Name, Avatar;
        public int Mute, Deaf;
        public bool Speaking;
        public DateTime Spoke = DateTime.MinValue;
    }

    readonly CancellationTokenSource _stop = new();
    readonly Access _access = new(application, folder, log);
    readonly object _lock = new();
    readonly Dictionary<string, Member> _members = new();
    readonly List<double> _pings = new();
    CallState _state = CallState.Off;
    string? _channelId, _channel;
    DateTime _since, _left = DateTime.MinValue;
    double? _ping;
    string _logged = "";

    public void Start() => _ = Task.Run(LoopAsync);

    /// <summary>Whether the user is in a call, or left it within <see cref="Leaving"/>.</summary>
    public bool On
    {
        get { lock (_lock) return _state == CallState.InCall || DateTime.UtcNow - _left < Leaving; }
    }

    public CallView View()
    {
        var now = DateTime.UtcNow;
        lock (_lock)
            return new(_state, _channel, _since, _ping, _pings.ToArray(), _members
                .Select(m => new Person(m.Key, m.Value.Name, m.Value.Avatar, m.Value.Mute, m.Value.Deaf,
                                        m.Value.Mute == 0 && (m.Value.Speaking || now - m.Value.Spoke < Hold)))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToList());
    }

    async Task LoopAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = await RpcClient.ConnectAsync(application, token);
                if (client != null) await FollowAsync(client, token);
            }
            catch (AccessDeniedException ex)
            {
                // без повтора: окно Discord иначе появлялось бы снова и снова
                Reset(CallState.Denied);
                Say("доступ не дан: " + ex.Message);
                return;
            }
            catch (Exception ex) when (!token.IsCancellationRequested) { Say(ex.Message); }
            catch { return; }
            Reset(CallState.Off);
            try { await Task.Delay(Retry, token); } catch (OperationCanceledException) { return; }
        }
    }

    async Task FollowAsync(RpcClient client, CancellationToken token)
    {
        // окно Discord может ждать ответа сколько угодно, но закрытый канал прервёт и его
        await _access.AuthenticateAsync(client, () => Reset(CallState.Asking), token);
        Reset(CallState.Idle);
        Say("подключено");
        await client.CommandAsync("SUBSCRIBE", new { }, token, "VOICE_CHANNEL_SELECT");
        await client.CommandAsync("SUBSCRIBE", new { }, token, "VOICE_CONNECTION_STATUS");
        await EnterAsync(client, token);

        await foreach (var e in client.Events.ReadAllAsync(token))
            if (e.Name == "VOICE_CHANNEL_SELECT") await EnterAsync(client, token);
            else Take(e);
    }

    /// <summary>Takes up the channel the user is in now, or none.</summary>
    async Task EnterAsync(RpcClient client, CancellationToken token)
    {
        var channel = await client.CommandAsync("GET_SELECTED_VOICE_CHANNEL", new { }, token);
        string? id = channel.Text("id"), old = _channelId;
        if (id == old) return;

        if (old != null)
        {
            foreach (var name in ChannelEvents)
                try { await client.CommandAsync("UNSUBSCRIBE", new { channel_id = old }, token, name); }
                catch (RpcException) { }   // канал могли удалить

            // в очереди остались события прежнего канала: своего канала они не называют
            bool moved = false;
            while (client.Events.TryRead(out var e))
                if (e.Name == "VOICE_CHANNEL_SELECT") moved = true;
                else if (e.Name == "VOICE_CONNECTION_STATUS") Take(e);
            if (moved)
            {
                // за это время канал сменился ещё раз
                channel = await client.CommandAsync("GET_SELECTED_VOICE_CHANNEL", new { }, token);
                id = channel.Text("id");
            }
        }

        lock (_lock)
        {
            _channelId = id;
            _channel = channel.Text("name");
            _members.Clear();
            if (id == null && _state == CallState.InCall) _left = DateTime.UtcNow;
            _state = id == null ? CallState.Idle : CallState.InCall;
            _since = DateTime.UtcNow;
            if (old == null || id == null)
            {
                _pings.Clear();
                _ping = null;
            }
        }
        if (id == null) return;

        // сначала подписка, потом список: вошедший между ними не потеряется
        foreach (var name in ChannelEvents) await client.CommandAsync("SUBSCRIBE", new { channel_id = id }, token, name);
        channel = await client.CommandAsync("GET_SELECTED_VOICE_CHANNEL", new { }, token);
        if (channel.Text("id") == id && channel.TryGetProperty("voice_states", out var states) && states.ValueKind == JsonValueKind.Array)
            foreach (var state in states.EnumerateArray()) Put(state);
    }

    void Take(RpcEvent e)
    {
        switch (e.Name)
        {
            case "VOICE_STATE_CREATE" or "VOICE_STATE_UPDATE":
                Put(e.Data);
                break;
            case "VOICE_STATE_DELETE":
                if (e.Data.TryGetProperty("user", out var gone) && gone.Text("id") is { } id) lock (_lock) _members.Remove(id);
                break;
            case "SPEAKING_START" or "SPEAKING_STOP":
                lock (_lock)
                    if (e.Data.Text("user_id") is { } speaker && _members.TryGetValue(speaker, out var m))
                    {
                        // при входе приходит конец речи, которой не было
                        if (m.Speaking) m.Spoke = DateTime.UtcNow;
                        m.Speaking = e.Name == "SPEAKING_START";
                    }
                break;
            case "VOICE_CONNECTION_STATUS":
                lock (_lock) TakePing(e.Data);
                break;
        }
    }

    void Put(JsonElement data)
    {
        if (!data.TryGetProperty("user", out var user) || user.Text("id") is not { } id) return;
        var state = data.TryGetProperty("voice_state", out var s) ? s : default;
        string name = data.Text("nick") is { Length: > 0 } nick ? nick : user.Text("global_name") ?? user.Text("username") ?? id;
        string avatar = user.Text("avatar") is { Length: > 0 } hash
            ? $"https://cdn.discordapp.com/avatars/{id}/{hash}.png?size=128"
            : $"https://cdn.discordapp.com/embed/avatars/{(ulong.TryParse(id, out ulong n) ? (n >> 22) % 6 : 0)}.png";
        lock (_lock)
        {
            if (!_members.TryGetValue(id, out var m)) _members[id] = m = new Member { Name = name, Avatar = avatar };
            m.Name = name;
            m.Avatar = avatar;
            m.Mute = state.Flag("mute") || state.Flag("suppress") ? 2 : state.Flag("self_mute") ? 1 : 0;
            m.Deaf = state.Flag("deaf") ? 2 : state.Flag("self_deaf") ? 1 : 0;
        }
    }

    void TakePing(JsonElement data)
    {
        if (data.Text("state") == "DISCONNECTED")
        {
            _ping = null;
            _pings.Clear();
            return;
        }
        if (data.Number("last_ping") is not { } ping) return;
        // звонок шёл до запуска плагина: первые столбики берутся из истории, которую помнит Discord
        if (_pings.Count == 0 && data.TryGetProperty("pings", out var past) && past.ValueKind == JsonValueKind.Array)
            foreach (var p in past.EnumerateArray().SkipLast(1))
                if ((p.ValueKind == JsonValueKind.Number ? p.GetDouble() : p.Number("value")) is { } v) _pings.Add(v);
        _ping = ping;
        _pings.Add(ping);
        if (_pings.Count > PingCount) _pings.RemoveRange(0, _pings.Count - PingCount);
    }

    void Reset(CallState state)
    {
        lock (_lock)
        {
            if (_state == CallState.InCall) _left = DateTime.UtcNow;
            _state = state;
            _channelId = _channel = null;
            _ping = null;
            _pings.Clear();
            _members.Clear();
        }
    }

    /// <summary>A line of the journal, unless it repeats the last one.</summary>
    void Say(string text)
    {
        if (text == _logged) return;
        _logged = text;
        log(text);
    }

    public void Dispose() => _stop.Cancel();
}
