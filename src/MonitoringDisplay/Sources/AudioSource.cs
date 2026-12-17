using System;
using System.Threading;

using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MonitoringDisplay.Sources;

/// <summary>
/// The sound the default output plays, for the equalizer of the player card. Taken from
/// CaseLight (plugins/Audio/AudioSource.cs) without the volume readout.
///
/// Everything that touches Core Audio runs on one thread of its own. The default device is
/// looked up again every 2 s, so plugging in headphones moves the capture over to them.
/// Capture runs only while the page asks for the spectrum: with the player off the panel,
/// or the music paused, nothing is recorded.
/// </summary>
public sealed class AudioSource : IDisposable
{
    const int PollMs = 100;
    const int DeviceCheckMs = 2000;

    /// <summary>How long capture goes on after the spectrum was last asked for.</summary>
    const int WantedForMs = 1500;

    /// <summary>Samples kept for the spectrum: a power of two, 43 ms at 48 kHz.</summary>
    public const int Window = 2048;

    readonly Thread _thread;
    readonly ManualResetEvent _stop = new(false);
    readonly object _gate = new();
    readonly float[] _ring = new float[Window * 2];
    int _ringAt;
    long _wantedTicks;
    long _lastSoundTicks;
    volatile int _sampleRate = 48000;

    public AudioSource()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "audio" };
        _thread.Start();
    }

    /// <summary>Called on every frame of the spectrum; capture stops 1.5 s after the last call.</summary>
    public void WantCapture() => Interlocked.Exchange(ref _wantedTicks, Environment.TickCount64);

    /// <summary><see cref="Environment.TickCount64"/> of the last block that was not silence.</summary>
    public long LastSoundTicks => Interlocked.Read(ref _lastSoundTicks);

    public int SampleRate => _sampleRate;

    /// <summary>The latest <see cref="Window"/> samples, oldest first, mixed down to mono.</summary>
    public void Latest(float[] into)
    {
        lock (_gate)
        {
            int start = (_ringAt - Window + _ring.Length) % _ring.Length;
            for (int i = 0; i < Window; i++) into[i] = _ring[(start + i) % _ring.Length];
        }
    }

    void Run()
    {
        // Исключение в этом потоке закрыло бы всю программу: без звука эквалайзер просто стоит.
        MMDeviceEnumerator enumerator;
        try { enumerator = new MMDeviceEnumerator(); }
        catch { return; }

        using var _ = enumerator;
        MMDevice? device = null;
        WasapiLoopbackCapture? capture = null;
        string deviceId = "";
        long lastDeviceCheck = 0;
        long captureRetryAt = 0;

        while (!_stop.WaitOne(PollMs))
        {
            long now = Environment.TickCount64;
            bool wanted = now - Interlocked.Read(ref _wantedTicks) < WantedForMs;

            try
            {
                if (!wanted)
                {
                    StopCapture(ref capture);
                    continue;
                }

                if (device == null || now - lastDeviceCheck >= DeviceCheckMs)
                {
                    lastDeviceCheck = now;
                    string id = DefaultId(enumerator);
                    if (id != deviceId)
                    {
                        StopCapture(ref capture);
                        device?.Dispose();
                        device = id == "" ? null : enumerator.GetDevice(id);
                        deviceId = id;
                        captureRetryAt = 0;
                    }
                }

                if (device != null && capture == null && now >= captureRetryAt)
                {
                    capture = StartCapture(device);
                    // устройство занято или ушло: следующая попытка через 2 с
                    if (capture == null) captureRetryAt = now + DeviceCheckMs;
                }
            }
            catch
            {
                // устройство пропало посреди опроса: всё заводится заново на следующем такте
                StopCapture(ref capture);
                device?.Dispose();
                device = null;
                deviceId = "";
            }
        }

        StopCapture(ref capture);
        device?.Dispose();
    }

    static string DefaultId(MMDeviceEnumerator enumerator)
    {
        try
        {
            if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return "";
            using var d = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return d.ID;
        }
        catch { return ""; }
    }

    WasapiLoopbackCapture? StartCapture(MMDevice device)
    {
        WasapiLoopbackCapture? capture = null;
        try
        {
            capture = new WasapiLoopbackCapture(device);
            var format = capture.WaveFormat;
            _sampleRate = format.SampleRate;
            capture.DataAvailable += (_, e) => Take(e.Buffer, e.BytesRecorded, format);
            capture.StartRecording();
            return capture;
        }
        catch
        {
            capture?.Dispose();
            return null;
        }
    }

    static void StopCapture(ref WasapiLoopbackCapture? capture)
    {
        if (capture == null) return;
        try { capture.StopRecording(); } catch { /* уже остановлен */ }
        try { capture.Dispose(); } catch { /* устройство ушло */ }
        capture = null;
    }

    /// <summary>Mixes a block of captured sound down to mono and appends it to the ring.</summary>
    void Take(byte[] buffer, int bytes, WaveFormat format)
    {
        int channels = Math.Max(1, format.Channels);
        int bits = format.BitsPerSample;
        int frameBytes = channels * bits / 8;
        if (frameBytes == 0 || bytes < frameBytes) return;

        // Общий режим WASAPI отдаёт 32-битный float; целые форматы разбираются на всякий случай.
        bool isFloat = bits == 32 && format.Encoding is WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible;
        int frames = bytes / frameBytes;
        bool loud = false;

        lock (_gate)
        {
            for (int f = 0; f < frames; f++)
            {
                double sum = 0;
                int at = f * frameBytes;
                for (int c = 0; c < channels; c++)
                {
                    int o = at + c * bits / 8;
                    sum += bits switch
                    {
                        32 when isFloat => BitConverter.ToSingle(buffer, o),
                        32 => BitConverter.ToInt32(buffer, o) / 2147483648.0,
                        24 => ((buffer[o] << 8 | buffer[o + 1] << 16 | buffer[o + 2] << 24) >> 8) / 8388608.0,
                        16 => BitConverter.ToInt16(buffer, o) / 32768.0,
                        _ => 0
                    };
                }

                float sample = (float)(sum / channels);
                if (Math.Abs(sample) > 1e-5f) loud = true;   // при 2 % в микшере тихие места музыки ниже 1e-4
                _ring[_ringAt] = sample;
                _ringAt = (_ringAt + 1) % _ring.Length;
            }
        }

        // тишина тоже приходит блоками нулей, пока играет поток
        if (loud) Interlocked.Exchange(ref _lastSoundTicks, Environment.TickCount64);
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(2000);
        _stop.Dispose();
    }
}
