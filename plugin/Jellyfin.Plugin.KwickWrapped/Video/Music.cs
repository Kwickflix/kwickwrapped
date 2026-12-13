using System.Buffers.Binary;

namespace Jellyfin.Plugin.KwickWrapped.Video;

/// <summary>
/// The sound under the TV recap: a soft, slow pad made here (nothing borrowed), four warm chords
/// going round with quiet bell notes on top. The same notes as the tool's make_video.py. Each
/// chord's bar is worked out once and then laid down as often as the video is long.
/// </summary>
public static class Music
{
    private const int Rate = 48000;
    private const double Bar = 4.5;
    private const double Rise = 1.6;
    private const double Fall = 2.4;

    private static readonly double[][] Chords =
    {
        new[] { 130.81, 196.00, 329.63, 493.88 },
        new[] { 110.00, 164.81, 261.63, 392.00 },
        new[] { 87.31, 130.81, 220.00, 329.63 },
        new[] { 98.00, 146.83, 246.94, 440.00 }
    };

    private static readonly object Gate = new();
    private static (float[] Left, float[] Right)[]? _bars;

    /// <summary>Write the sound for a video of this many seconds as a WAV file (48 kHz, stereo, 16 bit).</summary>
    public static void Write(string path, double seconds)
    {
        var bars = Bars();
        var total = (int)(seconds * Rate);
        var room = total + Rate;
        var left = new float[total];
        var right = new float[total];
        var barLength = bars[0].Left.Length;
        for (var k = 0; k * Bar < seconds; k++)
        {
            var start = (int)(k * Bar * Rate);
            if (Math.Min(barLength, room - start) <= (int)((Rise + Fall) * Rate))
            {
                break;
            }

            var (bl, br) = bars[k % bars.Length];
            var n = Math.Min(barLength, total - start);
            for (var i = 0; i < n; i++)
            {
                left[start + i] += bl[i];
                right[start + i] += br[i];
            }
        }

        float peak = 1e-9f;
        for (var i = 0; i < total; i++)
        {
            var sway = (float)(1 + (0.06 * Math.Sin(2 * Math.PI * 0.07 * i / Rate)));
            left[i] *= sway;
            right[i] *= sway;
            peak = Math.Max(peak, Math.Max(Math.Abs(left[i]), Math.Abs(right[i])));
        }

        var gain = 0.30f / peak;                                   // about -10 dB: quiet, never clipping
        var fadeIn = (int)(2.0 * Rate);
        var fadeOut = (int)(Math.Min(3.5, seconds / 3) * Rate);
        var bytes = new byte[44 + (total * 4)];
        Header(bytes, total);
        for (var i = 0; i < total; i++)
        {
            double shape = 1;
            if (i < fadeIn)
            {
                var t = fadeIn > 1 ? (double)i / (fadeIn - 1) : 1;
                shape = t * t;
            }

            if (i >= total - fadeOut)
            {
                var t = fadeOut > 1 ? (double)(total - 1 - i) / (fadeOut - 1) : 0;
                shape = Math.Min(shape, t * t);
            }

            var l = Math.Clamp(left[i] * gain * shape, -1, 1);
            var r = Math.Clamp(right[i] * gain * shape, -1, 1);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + (i * 4)), (short)(l * 32767));
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(46 + (i * 4)), (short)(r * 32767));
        }

        File.WriteAllBytes(path, bytes);
    }

    private static void Header(byte[] b, int frames)
    {
        var data = frames * 4;
        "RIFF"u8.CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), 36 + data);
        "WAVEfmt "u8.CopyTo(b.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(20), 1);          // plain PCM
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(22), 2);          // stereo
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), Rate);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28), Rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(32), 4);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(34), 16);
        "data"u8.CopyTo(b.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(40), data);
    }

    /// <summary>One bar of each of the four chords, with its three bell notes, rising and falling away.</summary>
    private static (float[] Left, float[] Right)[] Bars()
    {
        lock (Gate)
        {
            if (_bars is not null)
            {
                return _bars;
            }

            var length = (int)((Bar + Fall) * Rate);
            var up = (int)(Rise * Rate);
            var down = (int)(Fall * Rate);
            var made = new (float[] Left, float[] Right)[Chords.Length];
            for (var k = 0; k < Chords.Length; k++)
            {
                var left = new double[length];
                var right = new double[length];
                var notes = Chords[k];
                for (var j = 0; j < notes.Length; j++)
                {
                    var f = notes[j];
                    var level = j == 0 ? 0.20 : 0.13;
                    for (var i = 0; i < length; i++)
                    {
                        var t = (double)i / Rate;
                        double e = 1;
                        if (i < up)
                        {
                            e = 0.5 - (0.5 * Math.Cos(Math.PI * i / (up - 1)));
                        }
                        else if (i >= length - down)
                        {
                            e = 0.5 + (0.5 * Math.Cos(Math.PI * (i - (length - down)) / (down - 1)));
                        }

                        var a = 2 * Math.PI * f * t;
                        left[i] += level * e * (Math.Sin(a * 0.9985) + (0.18 * Math.Sin(2 * a)) + (0.05 * Math.Sin(3 * a)));
                        right[i] += level * e * (Math.Sin((a * 1.0015) + 0.7) + (0.18 * Math.Sin((2 * a) + 0.4)) + (0.05 * Math.Sin(3 * a)));
                    }
                }

                // Quiet bell notes, one every beat and a half, walking up the chord.
                for (var b = 0; b < 3; b++)
                {
                    var at = (int)(b * 1.5 * Rate);
                    var ln = Math.Min((int)(1.4 * Rate), length - at);
                    var f = notes[b + 1] * 2;
                    var pan = (k + b) % 2 == 1 ? 0.35 : 0.65;
                    for (var i = 0; i < ln; i++)
                    {
                        var t = (double)i / Rate;
                        var hit = (Math.Sin(2 * Math.PI * f * t) + (0.25 * Math.Sin(4 * Math.PI * f * t))) * Math.Exp(-t / 0.38) * Math.Min(1, t / 0.008);
                        left[at + i] += 0.085 * (1 - pan) * 2 * hit;
                        right[at + i] += 0.085 * pan * 2 * hit;
                    }
                }

                made[k] = (Array.ConvertAll(left, v => (float)v), Array.ConvertAll(right, v => (float)v));
            }

            _bars = made;
            return made;
        }
    }
}
