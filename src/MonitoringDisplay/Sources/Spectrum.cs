using System;

namespace MonitoringDisplay.Sources;

/// <summary>
/// Levels of logarithmic frequency bands, 0..1 each, for the equalizer of the player card.
/// The transform and the scale are CaseLight's (plugins/Equalizer/Spectrum.cs): a full-scale
/// sine reads 0 dB in its band, and a tilt of 3 dB per octave around 1 kHz evens out music,
/// which carries far less energy at the top than at the bottom.
///
/// A level rises at once and falls over <see cref="FallSeconds"/>, so the bars do not flicker.
/// </summary>
public sealed class Spectrum
{
    const double LowHz = 40, HighHz = 16000;
    const double TiltPerOctave = 3;
    const double RangeDb = 50;
    const double FallSeconds = 0.45;

    /// <summary>A block quieter than this long ago counts as silence and the bars go down.</summary>
    const int StaleSoundMs = 200;

    const int N = AudioSource.Window;
    readonly float[] _samples = new float[N];
    readonly double[] _re = new double[N];
    readonly double[] _im = new double[N];
    readonly double[] _hann = new double[N];
    readonly double[] _target;
    long _lastTicks;

    /// <summary>The levels to show, one per band.</summary>
    public double[] Levels { get; }

    public Spectrum(int bands)
    {
        for (int i = 0; i < N; i++) _hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1));
        _target = new double[bands];
        Levels = new double[bands];
    }

    /// <summary>Brings the levels up to date with the latest sound.</summary>
    /// <returns>Whether anything is above zero.</returns>
    public bool Update(AudioSource source)
    {
        long now = Environment.TickCount64;
        double dt = _lastTicks == 0 ? 0 : Math.Clamp((now - _lastTicks) / 1000.0, 0, 0.2);
        _lastTicks = now;

        if (now - source.LastSoundTicks < StaleSoundMs) Measure(source);
        else Array.Clear(_target);

        bool any = false;
        for (int b = 0; b < Levels.Length; b++)
        {
            Levels[b] = _target[b] >= Levels[b] ? _target[b] : Math.Max(_target[b], Levels[b] - dt / FallSeconds);
            if (Levels[b] > 0.01) any = true;
        }
        return any;
    }

    void Measure(AudioSource source)
    {
        source.Latest(_samples);
        for (int i = 0; i < N; i++)
        {
            _re[i] = _samples[i] * _hann[i];
            _im[i] = 0;
        }
        Fft(_re, _im);

        int bands = _target.Length;
        double rate = source.SampleRate;
        double top = Math.Min(HighHz, rate / 2 * 0.95);
        double binHz = rate / N;
        double fullScale = N / 4.0;   // синус полной амплитуды с окном Ханна даёт в своём отсчёте n/4

        for (int b = 0; b < bands; b++)
        {
            double lo = LowHz * Math.Pow(top / LowHz, (double)b / bands);
            double hi = LowHz * Math.Pow(top / LowHz, (double)(b + 1) / bands);
            int from = Math.Clamp((int)Math.Floor(lo / binHz), 1, N / 2 - 1);
            int to = Math.Clamp((int)Math.Ceiling(hi / binHz), from + 1, N / 2);

            // у нижних полос отсчётов меньше одного, тогда берётся ближайший
            double peak = 0;
            for (int k = from; k < to; k++)
                peak = Math.Max(peak, Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]));

            double centre = Math.Sqrt(lo * hi);
            double db = 20 * Math.Log10(Math.Max(1e-12, peak / fullScale)) + TiltPerOctave * Math.Log2(centre / 1000);
            _target[b] = Math.Clamp((db + RangeDb) / RangeDb, 0, 1);
        }
    }

    /// <summary>In-place radix-2 transform; the length is a power of two.</summary>
    static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2 * Math.PI / len;
            double wr = Math.Cos(angle), wi = Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    double tr = re[b] * cr - im[b] * ci;
                    double ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    double next = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = next;
                }
            }
        }
    }
}
