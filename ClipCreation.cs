using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Microexpressions;

internal sealed record VideoCut(string Emotion, TimeSpan Start, TimeSpan End, string OriginalLink, string StartText, string EndText);
internal sealed record VideoBatch(Uri Link, List<VideoCut> Cuts);
internal sealed record CreationProgress(string Stage, int Completed, int Total, int Video, int Videos,
    double? Percent = null, string? Clip = null, VideoCut? Cut = null);

internal sealed class CreationException(string key, string? detail = null) : Exception(detail ?? key)
{
    public string Key { get; } = key;
    public string? Detail { get; } = detail;
}

internal static partial class ClipPlan
{
    private sealed record SourceInput(string? Link, List<CutInput?>? Cuts);
    private sealed record CutInput(string? Emotion, string? Start, string? End);
    private static readonly JsonSerializerOptions JsonFormat = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<VideoBatch> Read(string json)
    {
        List<SourceInput?>? sources;
        try { sources = JsonSerializer.Deserialize<List<SourceInput?>>(json.TrimStart('\uFEFF'), JsonFormat); }
        catch (JsonException error) { throw new CreationException("InvalidJson", error.Message); }
        if (sources is not { Count: > 0 }) throw new CreationException("EmptyPlan");

        var batches = new List<VideoBatch>();
        var byLink = new Dictionary<Uri, VideoBatch>();
        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            if (!Uri.TryCreate(source?.Link?.Trim(), UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0)
                throw new CreationException("InvalidLink", $"#{index + 1}");
            if (source?.Cuts is not { Count: > 0 }) throw new CreationException("EmptyCuts", $"#{index + 1}");

            var link = CanonicalLink(uri);
            if (!byLink.TryGetValue(link, out var batch))
            {
                batch = new VideoBatch(link, []);
                byLink.Add(link, batch);
                batches.Add(batch);
            }
            for (var cutIndex = 0; cutIndex < source.Cuts.Count; cutIndex++)
            {
                var cut = source.Cuts[cutIndex];
                var location = $"#{index + 1} → #{cutIndex + 1}";
                var emotion = TrainingSession.Keys.FirstOrDefault(key =>
                    key.Equals(cut?.Emotion?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (emotion is null) throw new CreationException("InvalidEmotion", $"{location} ({cut?.Emotion})");
                if (!TryReadTime(cut?.Start, out var start) || !TryReadTime(cut?.End, out var end) || end <= start)
                    throw new CreationException("InvalidRange", $"{location} ({cut?.Start} → {cut?.End})");
                batch.Cuts.Add(new VideoCut(emotion, start, end, source.Link!.Trim(), cut!.Start!.Trim(), cut.End!.Trim()));
            }
        }
        return batches;
    }

    private static Uri CanonicalLink(Uri link)
    {
        var host = link.IdnHost;
        var segments = link.AbsolutePath.Trim('/').Split('/');
        string? videoId = null;
        if (host is "youtu.be" or "www.youtu.be")
            videoId = segments[0];
        else if (host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com")
        {
            if (segments.Length == 1 && segments[0] == "watch")
                videoId = link.Query.TrimStart('?').Split('&').FirstOrDefault(part => part.StartsWith("v=", StringComparison.Ordinal))?[2..];
            else if (segments.Length == 2 && segments[0] is "shorts" or "live" or "embed")
                videoId = segments[1];
        }
        return videoId is not null && YouTubeId().IsMatch(videoId)
            ? new Uri($"https://www.youtube.com/watch?v={videoId}")
            : new UriBuilder(link) { Fragment = "" }.Uri;
    }

    internal static bool TryReadTime(string? text, out TimeSpan time)
    {
        time = default;
        var match = TimePattern().Match(text?.Trim() ?? "");
        if (!match.Success) return false;
        var hours = match.Groups["hours"].Success ? int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture) : 0;
        var minutes = int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture);
        if (match.Groups["hours"].Success && minutes >= 60) return false;
        var seconds = double.Parse(match.Groups["seconds"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
        time = TimeSpan.FromSeconds(hours * 3600d + minutes * 60d + seconds);
        return true;
    }

    [GeneratedRegex(@"\A(?:(?<hours>[0-9]{1,6}):)?(?<minutes>[0-9]{1,6}):(?<seconds>[0-5][0-9](?:[.,][0-9]{1,3})?)\z")]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")]
    private static partial Regex YouTubeId();
}

internal sealed record ToolCheck(string Name, string? Path, string? Version, string? Error)
{
    public bool Ready => Path is not null && Version is not null;
}

internal static class MediaTools
{
    public static async Task<ToolCheck[]> CheckAsync(Preferences prefs, CancellationToken cancellation)
    {
        return await Task.WhenAll(
            CheckOneAsync("FFmpeg", "ffmpeg.exe", prefs.FFmpegPath, "-version", cancellation),
            CheckOneAsync("yt-dlp", "yt-dlp.exe", prefs.YtDlpPath, "--version", cancellation)).ConfigureAwait(false);
    }

    private static async Task<ToolCheck> CheckOneAsync(string name, string executable, string? configured,
        string flag, CancellationToken cancellation)
    {
        var path = Resolve(executable, configured);
        if (path is null) return new ToolCheck(name, configured, null, null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var result = await RunAsync(path, [flag], AppContext.BaseDirectory, timeout.Token).ConfigureAwait(false);
            var version = result.Lines.FirstOrDefault(line => name == "FFmpeg"
                ? line.StartsWith("ffmpeg version ", StringComparison.OrdinalIgnoreCase)
                : line.Length >= 10 && DateOnly.TryParseExact(line[..10], "yyyy.MM.dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
            return result.ExitCode == 0 && version is not null
                ? new ToolCheck(name, path, version, null)
                : new ToolCheck(name, path, null, result.Details);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new ToolCheck(name, path, null, "Timeout (12 s).");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            return new ToolCheck(name, path, null, error.Message);
        }
    }

    private static string? Resolve(string executable, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;

        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var programFolder = AppContext.BaseDirectory;
        foreach (var entry in new[] { Path.Combine(programFolder, Preferences.ToolsDirectory), programFolder }.Concat(folders))
        {
            var folder = Environment.ExpandEnvironmentVariables(entry.Trim('"'));
            if (!Path.IsPathFullyQualified(folder)) continue;
            var candidate = Path.Combine(folder, executable);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal sealed record RunResult(int ExitCode, string[] Lines)
    {
        public string Details => string.Join(Environment.NewLine, Lines);
    }

    internal static async Task<RunResult> RunAsync(string executable, IEnumerable<string> arguments, string directory,
        CancellationToken cancellation, Action<string>? onLine = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(executable);
        using var registration = cancellation.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        });
        process.StandardInput.Close();
        var lines = new Queue<string>();

        async Task Drain(StreamReader reader)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                onLine?.Invoke(line);
                lock (lines)
                {
                    if (lines.Count == 28) lines.Dequeue();
                    lines.Enqueue(line.Length > 1200 ? line[..1200] : line);
                }
            }
        }

        await Task.WhenAll(Drain(process.StandardOutput), Drain(process.StandardError), process.WaitForExitAsync()).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        return new RunResult(process.ExitCode, lines.ToArray());
    }
}

internal static partial class ClipCreation
{
    internal const string DownloadFormats = "bv*[height<=?1080]+ba/b[height<=?1080]/bv*[height<=?1080]";
    private static readonly JsonSerializerOptions InfoJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private sealed record DownloadedVideo(string FilePath, string Title);
    public static async Task RunAsync(IReadOnlyList<VideoBatch> batches, Preferences prefs, bool removeAudio,
        IProgress<CreationProgress> progress, CancellationToken cancellation)
    {
        var total = batches.Sum(batch => batch.Cuts.Count);
        progress.Report(new CreationProgress("CheckingTools", 0, total, 0, batches.Count));
        var tools = await MediaTools.CheckAsync(prefs, cancellation).ConfigureAwait(false);
        var issues = tools.Where(tool => !tool.Ready).Select(tool =>
            string.Join(Environment.NewLine, new[] { tool.Name, tool.Path, tool.Error }.Where(value => !string.IsNullOrWhiteSpace(value))));
        if (tools.Any(tool => !tool.Ready))
            throw new CreationException("ToolsUnavailable", string.Join(Environment.NewLine + Environment.NewLine, issues));
        var ffmpeg = tools[0].Path!;
        var downloader = tools[1].Path!;

        var output = prefs.EffectiveOutputFolder;
        var temp = prefs.EffectiveTempFolder;
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(temp);
        var work = Path.Combine(temp, "micro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);

        var completed = 0;
        try
        {
            for (var index = 0; index < batches.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var batch = batches[index];
                var update = new CreationProgress("Downloading", completed, total, index + 1, batches.Count);
                progress.Report(update);
                var source = await DownloadAsync(downloader, ffmpeg, batch.Link, work,
                    percent => progress.Report(update with { Percent = percent }), cancellation).ConfigureAwait(false);
                var duration = await ReadDurationAsync(ffmpeg, source.FilePath, work, cancellation).ConfigureAwait(false);
                foreach (var cut in batch.Cuts)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (duration is { } length && cut.End > length + TimeSpan.FromMilliseconds(10))
                        throw new CreationException("CutOutsideVideo", $"{batch.Link}{Environment.NewLine}{cut.Emotion} · {FormatRange(cut)} · {length:c}");
                    var cutting = update with { Stage = "Cutting", Completed = completed, Cut = cut, Percent = 0 };
                    progress.Report(cutting);
                    var clip = await CutAsync(ffmpeg, source, output, batch.Link, cut, removeAudio,
                        percent => progress.Report(cutting with { Percent = percent }), cancellation).ConfigureAwait(false);
                    completed++;
                    progress.Report(cutting with { Completed = completed, Percent = 1, Clip = clip });
                }
                File.Delete(source.FilePath);
            }
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    private static async Task<DownloadedVideo> DownloadAsync(string ytDlp, string ffmpeg, Uri link, string work,
        Action<double> progress, CancellationToken cancellation)
    {
        const string sourcePrefix = "MICRO_SOURCE:";
        const string progressPrefix = "MICRO_DOWNLOAD:";
        string? sourceJson = null;
        var result = await MediaTools.RunAsync(ytDlp,
            ["--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-playlist", "--playlist-items", "1", "--windows-filenames",
             "--no-simulate", "--progress", "--newline", "--progress-delta", "0.25", "--encoding", "utf-8",
             "--ffmpeg-location", ffmpeg, "--merge-output-format", "mkv", "--format", DownloadFormats,
             "--output", Path.Combine(work, "source.%(ext)s"),
             "--progress-template", $"download:{progressPrefix}%(progress._percent_str)s",
             "--print", $"after_move:{sourcePrefix}%(.{{filepath,title}})j", "--", link.AbsoluteUri],
            work, cancellation, line =>
            {
                if (line.StartsWith(sourcePrefix, StringComparison.Ordinal)) sourceJson = line[sourcePrefix.Length..];
                if (line.StartsWith(progressPrefix, StringComparison.Ordinal) &&
                    double.TryParse(line[progressPrefix.Length..].Trim().TrimEnd('%'), CultureInfo.InvariantCulture, out var percent))
                    progress(Math.Clamp(percent / 100, 0, 1));
            }).ConfigureAwait(false);
        if (result.ExitCode == 0 && sourceJson is not null)
        {
            DownloadedVideo? source = null;
            try { source = JsonSerializer.Deserialize<DownloadedVideo>(sourceJson, InfoJson); }
            catch (JsonException) { }
            if (source is not null && !string.IsNullOrWhiteSpace(source.Title) && File.Exists(source.FilePath) &&
                string.Equals(Path.GetDirectoryName(Path.GetFullPath(source.FilePath)), work, StringComparison.OrdinalIgnoreCase))
                return source;
        }
        throw new CreationException("DownloadFailed", $"{link}{Environment.NewLine}{result.Details}");
    }

    private static async Task<TimeSpan?> ReadDurationAsync(string ffmpeg, string source, string work, CancellationToken cancellation)
    {
        TimeSpan? duration = null;
        var result = await MediaTools.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-i", source, "-map", "0:v:0", "-t", "0", "-f", "null", "-"],
            work, cancellation, line =>
            {
                var match = DurationPattern().Match(line);
                if (match.Success && ClipPlan.TryReadTime(match.Groups[1].Value, out var time)) duration = time;
            }).ConfigureAwait(false);
        if (result.ExitCode != 0) throw new CreationException("VideoUnreadable", result.Details);
        return duration;
    }

    private static async Task<string> CutAsync(string ffmpeg, DownloadedVideo source, string output, Uri sourceUrl, VideoCut cut, bool removeAudio,
        Action<double> progress, CancellationToken cancellation)
    {
        var folder = Path.Combine(output, cut.Emotion);
        Directory.CreateDirectory(folder);
        var staged = Path.Combine(folder, ".micro-" + Guid.NewGuid().ToString("N") + ".part");
        var stagedInfo = staged + ".info";
        var duration = cut.End - cut.Start;
        string[] audioArguments = removeAudio ? ["-an"] : ["-map", "0:a:0?", "-c:a", "aac"];
        var hasFrames = 0;
        try
        {
            var result = await MediaTools.RunAsync(ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-n", "-stats_period", "0.25", "-progress", "pipe:1",
                 "-ss", Seconds(cut.Start), "-i", source.FilePath, "-t", Seconds(duration), "-map", "0:v:0", .. audioArguments,
                 "-vf", "pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "fast", "-crf", "18",
                 "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-f", "mp4", staged],
                folder, cancellation, line =>
                {
                    if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line[6..], out var frames) && frames > 0)
                        Interlocked.Exchange(ref hasFrames, 1);
                    if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && long.TryParse(line[12..], out var elapsed))
                        progress(Math.Clamp(elapsed / (duration.TotalSeconds * 1_000_000), 0, 1));
                }).ConfigureAwait(false);
            if (result.ExitCode != 0 || hasFrames == 0 || !File.Exists(staged))
                throw new CreationException("CutFailed", $"{cut.Emotion} · {FormatRange(cut)}{Environment.NewLine}{result.Details}");
            var metadata = JsonSerializer.Serialize(new
            {
                source.Title,
                Link = cut.OriginalLink,
                Start = cut.StartText,
                End = cut.EndText,
                SourceUrl = sourceUrl.AbsoluteUri
            }, InfoJson);
            await File.WriteAllTextAsync(stagedInfo, metadata, cancellation).ConfigureAwait(false);
            return Publish(staged, stagedInfo, folder, cut.Emotion, cancellation);
        }
        finally
        {
            File.Delete(staged);
            File.Delete(stagedInfo);
        }
    }

    private static string Publish(string staged, string stagedInfo, string folder, string emotion, CancellationToken cancellation)
    {
        using var folderLock = VideoOrganizer.LockFolder(folder);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var destination = VideoOrganizer.NextAvailablePath(folder);
            var info = Path.ChangeExtension(destination, ".info");
            // Reserve the name through its metadata and expose the MP4 to the library last.
            try { File.Move(stagedInfo, info); }
            catch (IOException) when (File.Exists(info)) { continue; }
            try
            {
                File.Move(staged, destination);
                return Path.Combine(emotion, Path.GetFileName(destination));
            }
            catch (IOException) when (File.Exists(destination))
            {
                File.Move(info, stagedInfo);
            }
            catch
            {
                File.Delete(info);
                throw;
            }
        }
    }

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);
    public static string FormatRange(VideoCut cut) => $"{cut.Start:c} → {cut.End:c}";

    [GeneratedRegex(@"Duration:\s*([0-9]+:[0-9]+:[0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex DurationPattern();
}
