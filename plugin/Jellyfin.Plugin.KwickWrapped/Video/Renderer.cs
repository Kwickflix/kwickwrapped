using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using SkiaSharp;

namespace Jellyfin.Plugin.KwickWrapped.Video;

/// <summary>What making one video came to (numbers only).</summary>
public sealed record RenderReport(IReadOnlyList<string> Slides, int Pictures, double Seconds, long Bytes);

/// <summary>
/// Makes one TV recap video: draws each slide as a picture, makes the sound, and has ffmpeg (the
/// one Jellyfin itself uses) join them with the same slide and fade changes as the tool's
/// make_video.py. A member's own video when the context has a "me" part, else the one for
/// everybody.
/// </summary>
public static class Renderer
{
    /// <summary>Raise this when the slides change, so every video is made again.</summary>
    public const int LookVersion = 1;

    private static readonly CultureInfo Plain = CultureInfo.InvariantCulture;

    /// <summary>The KwickWrapped banner that opens every video and is the tile's picture, as JPEG bytes.</summary>
    public static byte[]? BannerBytes()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("kww.banner");
        if (stream is null)
        {
            return null;
        }

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The picture the video wears in Jellyfin's library (poster.jpg): the banner, or a drawn title.</summary>
    public static void WritePoster(string path, int year, Fonts fonts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var banner = BannerBytes();
        if (banner is not null)
        {
            File.WriteAllBytes(path, banner);
            return;
        }

        using var c = new Canvas(fonts);
        c.Mark(1120, 250, 580, 0.22f);
        c.Rect(Look.Left, 380 - 34, Look.Left + 10, 380 + 4, fill: Look.Blue);
        c.Text(Look.Left + 28, 380, "KwickWrapped", Face.Bold, 44, Look.Yellow);
        c.Text(Look.Left - 6, 560, "Your " + year.ToString(Plain), Face.Black, 170, Look.Text, shadow: (7, 7, Look.Blue));
        c.Text(Look.Left - 6, 730, "In Review", Face.Black, 170, Look.Yellow, shadow: (7, 7, Look.Blue));
        c.SaveJpeg(path);
    }

    /// <summary>Draw every slide of a video into a folder as PNG files and say how they follow on.</summary>
    /// <returns>Each picture: its file, how long it shows, how it arrives ("fade", "smoothleft" or none) and how long that takes.</returns>
    public static List<(string Png, double Seconds, string? Change, double ChangeSeconds, string Id)> Draw(SlideContext ctx, Fonts fonts, string work, out List<Slide> slides, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(work);
        slides = ctx.Me is not null ? Slides.Plan(ctx) : Slides.PlanAll(ctx);
        ctx.Total = slides.Count;
        var clips = new List<(string Png, double Seconds, string? Change, double ChangeSeconds, string Id)>();
        var banner = BannerBytes();
        if (banner is not null)
        {
            using var art = SKImage.FromEncodedData(banner);
            if (art is not null)
            {
                using var c = new Canvas(fonts);
                c.Cover(art);
                var png = Path.Combine(work, "00-banner.png");
                c.SavePng(png);
                clips.Add((png, 3.0, null, 0.0, "banner"));
            }
        }

        for (var idx = 0; idx < slides.Count; idx++)
        {
            var slide = slides[idx];
            for (var b = 0; b < slide.Beats.Length; b++)
            {
                cancel.ThrowIfCancellationRequested();
                var full = b == slide.Beats.Length - 1;
                using var c = Slides.Page(ctx, fonts, idx, slide.Word);
                slide.Draw(ctx, c, full);
                var png = Path.Combine(work, (idx + 1).ToString("00", Plain) + "-" + slide.Id + "-" + (b + 1).ToString(Plain) + ".png");
                c.SavePng(png);
                (string? Name, double Seconds) change;
                if (clips.Count == 0)
                {
                    change = (null, 0.0);
                }
                else if (b > 0)
                {
                    change = ("fade", Look.TBeat);
                }
                else if (clips[^1].Id == "banner")
                {
                    change = ("fade", Look.TOpen);
                }
                else
                {
                    change = ("smoothleft", Look.TSlide);
                }

                clips.Add((png, slide.Beats[b], change.Name, change.Seconds, slide.Id));
            }
        }

        return clips;
    }

    /// <summary>Make one video. The work folder is emptied afterwards.</summary>
    /// <param name="ctx">Whose year, and the look.</param>
    /// <param name="fonts">The fonts (kept by the caller, so a batch loads them once).</param>
    /// <param name="outPath">Where the finished .mp4 goes.</param>
    /// <param name="work">A folder of its own for the slide pictures and the sound.</param>
    /// <param name="ffmpeg">The ffmpeg to run (Jellyfin's own).</param>
    /// <param name="threads">How many processor threads ffmpeg may use.</param>
    /// <param name="quality">18 (biggest file, sharpest) to 26 (smallest).</param>
    /// <param name="cancel">Stops it part way.</param>
    public static RenderReport Render(SlideContext ctx, Fonts fonts, string outPath, string work, string ffmpeg, int threads, int quality, CancellationToken cancel)
    {
        try
        {
            var clips = Draw(ctx, fonts, work, out var slides, cancel);

            // Where each picture lands on the clock.
            double length = 0;
            for (var i = 0; i < clips.Count; i++)
            {
                var start = i > 0 ? length - clips[i].ChangeSeconds : 0.0;
                length = start + clips[i].Seconds;
            }

            var bed = Path.Combine(work, "bed.wav");
            Music.Write(bed, length);
            cancel.ThrowIfCancellationRequested();

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-nostdin", "-y" };
            foreach (var clip in clips)
            {
                args.AddRange(new[] { "-framerate", Look.Fps.ToString(Plain), "-i", clip.Png });
            }

            args.AddRange(new[] { "-i", bed });
            var graph = new List<string>();
            for (var i = 0; i < clips.Count; i++)
            {
                var s = clips[i].Seconds.ToString("F3", Plain);
                graph.Add("[" + i + ":v]scale=" + Look.W + ":" + Look.H + ":out_color_matrix=bt709:out_range=tv,format=yuv420p,"
                    + "tpad=stop_mode=clone:stop_duration=" + s + ",trim=duration=" + s + ","
                    + "fps=" + Look.Fps + ",settb=AVTB,setpts=PTS-STARTPTS[c" + i + "]");
            }

            var last = "c0";
            var run = clips[0].Seconds;
            for (var i = 1; i < clips.Count; i++)
            {
                var d = clips[i].ChangeSeconds;
                graph.Add("[" + last + "][c" + i + "]xfade=transition=" + clips[i].Change + ":duration=" + d.ToString("F3", Plain)
                    + ":offset=" + (run - d).ToString("F3", Plain) + "[x" + i + "]");
                last = "x" + i;
                run = run - d + clips[i].Seconds;
            }

            graph.Add("[" + last + "]fade=t=in:st=0:d=0.5,fade=t=out:st=" + (length - 0.9).ToString("F3", Plain) + ":d=0.9,format=yuv420p[v]");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            var gop = (Look.Fps * 2).ToString(Plain);
            args.AddRange(new[]
            {
                "-filter_complex", string.Join(';', graph), "-map", "[v]", "-map", clips.Count.ToString(Plain) + ":a",
                "-t", length.ToString("F3", Plain), "-r", Look.Fps.ToString(Plain),
                "-c:v", "libx264", "-preset", "medium", "-crf", quality.ToString(Plain), "-profile:v", "high", "-level:v", "4.1",
                "-pix_fmt", "yuv420p", "-g", gop, "-keyint_min", gop, "-sc_threshold", "0",
                "-maxrate", "8M", "-bufsize", "16M",
                "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv",
                "-threads", Math.Max(1, threads).ToString(Plain),
                "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2",
                "-movflags", "+faststart", "-f", "mp4", outPath
            });
            Run(ffmpeg, args, cancel);
            return new RenderReport(slides.Select(s => s.Id).ToList(), clips.Count, Math.Round(length, 1), new FileInfo(outPath).Length);
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                {
                    Directory.Delete(work, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the next run to clear.
            }
        }
    }

    private static void Run(string ffmpeg, List<string> args, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg could not be started.");
        try
        {
            // Members watching come first: the video maker takes what is left over.
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception)
        {
            // Not allowed on this system: it just runs at the ordinary priority.
        }

        var said = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null && said.Length < 4000)
            {
                said.AppendLine(e.Data);
            }
        };
        process.OutputDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        using (cancel.Register(() => Kill(process)))
        {
            if (!process.WaitForExit(600_000))
            {
                Kill(process);
                throw new TimeoutException("ffmpeg took more than ten minutes over one video and was stopped.");
            }

            process.WaitForExit();
        }

        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            var text = said.ToString().Trim();
            throw new InvalidOperationException("ffmpeg could not make the video: " + (text.Length > 600 ? text[^600..] : text));
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(true);
            }
        }
        catch (Exception)
        {
            // Already gone.
        }
    }
}
