using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using Windows.Media.Control;

namespace MonitoringDisplay.Sources;

/// <summary>What plays now, for the player card.</summary>
public sealed record Track(string App, string Title, string Artist, string Album,
                           double Position, double Duration, bool Playing, string? CoverKey, string? CoverColor);

/// <summary>
/// The system media sessions: whatever shows in the media flyout of Windows next to the
/// volume, Spotify, a browser tab or another player.
///
/// The sessions are polled once a second rather than followed by events, as in CaseLight's
/// MediaWatch: the events of a session come only while its object is held, and every new
/// player would need a subscription of its own. The cover is read only when the track changes
/// and handed to the page by address, not inside the message sent every second.
/// </summary>
public sealed class MediaSource : IDisposable
{
    const int PollMs = 1000;

    /// <summary>
    /// How long, in seconds, the player stays "playing" after the music stops (15 by default):
    /// a pause between tracks or a short pause by hand should not swap the card on the panel
    /// back and forth.
    /// </summary>
    readonly Func<int> _holdSeconds;

    readonly Thread _thread;
    readonly ManualResetEvent _stop = new(false);
    readonly object _gate = new();

    Track? _track;
    DateTime _lastPlaying;
    string _trackId = "";
    byte[]? _cover;
    string? _coverMime;
    string? _coverKey;
    string? _coverColor;             // преобладающий цвет обложки для пятна за плеером
    string? _previousCover;          // обложка прошлого трека: совпадение с ней значит, что новая ещё не пришла
    DateTime _coverRetryUntil;
    bool _logged;

    /// <param name="fakeCover">A made-up cover: the source then plays a made-up track instead of
    /// reading the system sessions, so README screenshots do not show the user's own music.</param>
    public MediaSource(Func<int> holdSeconds, byte[]? fakeCover = null)
    {
        _holdSeconds = holdSeconds;
        if (fakeCover != null) SetCover(fakeCover, "image/png");
        _thread = new Thread(fakeCover != null ? RunFake : Run) { IsBackground = true, Name = "media" };
        _thread.Start();
    }

    void RunFake()
    {
        var started = DateTime.UtcNow;
        do
        {
            double position = (47 + (DateTime.UtcNow - started).TotalSeconds) % 214;
            lock (_gate)
            {
                _track = new Track("Spotify", "Night Drive", "Neon Harbor", "Coastline", position, 214, true, _coverKey, _coverColor);
                _lastPlaying = DateTime.UtcNow;
            }
        }
        while (!_stop.WaitOne(PollMs));
    }

    /// <summary>The current track, or null when no player has a session.</summary>
    public Track? Current { get { lock (_gate) return _track; } }

    /// <summary>The condition of the player widget: music plays now or stopped a moment ago.</summary>
    public bool Active
    {
        get
        {
            lock (_gate)
                return _track != null && (_track.Playing || DateTime.UtcNow - _lastPlaying < TimeSpan.FromSeconds(_holdSeconds()));
        }
    }

    /// <summary>The cover for its key, served to the page at https://panel.local/cover?k=…</summary>
    public (byte[] Data, string Mime)? Cover(string key)
    {
        lock (_gate)
            return _cover != null && key == _coverKey ? (_cover, _coverMime ?? "image/jpeg") : null;
    }

    void Run()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager = null;
        do
        {
            try
            {
                manager ??= GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
                Poll(manager);
            }
            catch (Exception ex)
            {
                // менеджер сломался или службы нет: берётся заново на следующем такте
                if (!_logged) { Log.Write("медиа", ex.Message); _logged = true; }
                manager = null;
            }
        }
        while (!_stop.WaitOne(PollMs));
    }

    void Poll(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var sessions = manager.GetSessions();

        // играющий сеанс важнее «текущего» по мнению Windows: им может быть вкладка на паузе
        GlobalSystemMediaTransportControlsSession? session = null;
        foreach (var s in sessions)
        {
            try
            {
                if (s.GetPlaybackInfo()?.PlaybackStatus is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                                                          or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing)
                {
                    session = s;
                    break;
                }
            }
            catch { /* сеанс закрылся посреди опроса */ }
        }
        session ??= manager.GetCurrentSession() ?? sessions.FirstOrDefault();

        if (session == null)
        {
            lock (_gate) _track = null;
            return;
        }

        var props = session.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
        var status = session.GetPlaybackInfo()?.PlaybackStatus;
        bool playing = status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                                or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing;

        // позиция приходит с моментом, когда её записали; у играющего трека она с тех пор ушла вперёд
        var timeline = session.GetTimelineProperties();
        double duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
        double position = (timeline.Position - timeline.StartTime).TotalSeconds;
        if (playing && timeline.LastUpdatedTime.Year > 2000)
            position += (DateTimeOffset.Now - timeline.LastUpdatedTime).TotalSeconds;
        if (duration > 0) position = Math.Clamp(position, 0, duration);

        string app = AppName(session.SourceAppUserModelId);
        string title = props?.Title ?? "";
        string artist = props?.Artist ?? "";
        if (artist.Length == 0) artist = props?.AlbumArtist ?? "";
        string album = props?.AlbumTitle ?? "";

        string id = app + "\n" + title + "\n" + artist + "\n" + album;
        if (id != _trackId)
        {
            _trackId = id;
            _previousCover = _coverKey;
            _coverRetryUntil = DateTime.UtcNow.AddSeconds(10);
            ReadCover(props?.Thumbnail);
            Log.Write("медиа", $"{app}: {artist} — {title}");
        }
        else if (DateTime.UtcNow < _coverRetryUntil && (_coverKey == null || _coverKey == _previousCover))
        {
            // Название трека приходит раньше обложки: на смене трека плеер ещё отдаёт прежнюю
            // картинку или никакой (замечено пользователем на Яндекс Музыке 05.12.2026).
            // Обложка перечитывается, пока не сменится, но не дольше 10 секунд.
            ReadCover(props?.Thumbnail);
        }

        lock (_gate)
        {
            _track = new Track(app, title, artist, album, position, duration, playing, _coverKey, _coverColor);
            if (playing) _lastPlaying = DateTime.UtcNow;
        }
    }

    void ReadCover(Windows.Storage.Streams.IRandomAccessStreamReference? thumbnail)
    {
        byte[]? data = null;
        string? mime = null;
        if (thumbnail != null)
        {
            try
            {
                using var stream = thumbnail.OpenReadAsync().AsTask().GetAwaiter().GetResult();
                mime = stream.ContentType;
                using var read = stream.AsStreamForRead();
                using var memory = new MemoryStream();
                read.CopyTo(memory);
                data = memory.ToArray();
            }
            catch (Exception ex)
            {
                Log.Write("медиа", "обложка: " + ex.Message);
            }
        }

        SetCover(data, mime);
    }

    void SetCover(byte[]? data, string? mime)
    {
        string? color = data is { Length: > 0 } ? CoverColor.Dominant(data) : null;

        lock (_gate)
        {
            _coverColor = color;
            _cover = data is { Length: > 0 } ? data : null;
            _coverMime = string.IsNullOrEmpty(mime) ? "image/jpeg" : mime;
            // ключ меняется вместе с картинкой, поэтому страница не берёт старую из кеша
            _coverKey = _cover == null ? null : Convert.ToHexString(SHA1.HashData(_cover))[..12];
        }
    }

    /// <summary>
    /// A readable player name out of the session's app id: "Spotify.exe",
    /// "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "chrome.exe" and the like.
    /// </summary>
    static string AppName(string id)
    {
        string s = id.ToLowerInvariant();
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("yandex")) return "Yandex Music";
        if (s.Contains("chrome")) return "Chrome";
        if (s.Contains("msedge")) return "Edge";
        if (s.Contains("firefox")) return "Firefox";
        if (s.Contains("vlc")) return "VLC";
        if (s.Contains("zunemusic") || s.Contains("media player")) return "Media Player";

        string name = id.Contains('!') ? id[(id.IndexOf('!') + 1)..] : id;
        name = Path.GetFileNameWithoutExtension(name);
        return name.Length > 0 ? name : "Player";
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(2000);
        _stop.Dispose();
    }
}
