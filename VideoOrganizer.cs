using System.Globalization;
using System.IO;
using System.Numerics;

namespace Microexpressions;

internal static class VideoOrganizer
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private sealed record FileMove(string Source, string Staged, string Target);

    internal static IReadOnlyDictionary<string, VideoClip> Move(string library, VideoClip clip, string emotion)
    {
        var source = Path.GetFullPath(clip.Path);
        var relative = Path.GetRelativePath(Path.GetFullPath(library), source);
        var category = relative.Split(Path.DirectorySeparatorChar, 2);
        if (category.Length != 2 || !Paths.Equals(category[0], clip.Emotion) ||
            !TrainingSession.Keys.Contains(emotion) || Paths.Equals(emotion, clip.Emotion) || !IsVideo(source))
            throw new IOException(source);

        var sourceFolder = Path.GetDirectoryName(source)!;
        var destinationFolder = Path.GetFullPath(Path.Combine(library, emotion));
        Directory.CreateDirectory(destinationFolder);
        var sourceFirst = Paths.Compare(sourceFolder, destinationFolder) < 0;
        using var firstLock = LockFolder(sourceFirst ? sourceFolder : destinationFolder);
        using var secondLock = LockFolder(sourceFirst ? destinationFolder : sourceFolder);
        if (!File.Exists(source)) throw new FileNotFoundException(null, source);

        var destinations = new Dictionary<string, VideoClip>(Paths)
        {
            [clip.Path] = new(NextAvailablePath(destinationFolder), emotion)
        };
        var remaining = Directory.EnumerateFiles(sourceFolder).Where(path => IsVideo(path) && !Paths.Equals(path, source))
            .Select(path => (Path: path, Number: NumberOf(path)))
            .OrderBy(file => file.Number is null).ThenBy(file => file.Number).ThenBy(file => file.Path, Paths);
        var index = 0;
        foreach (var file in remaining)
        {
            var target = NumberedPath(sourceFolder, ++index);
            if (!string.Equals(file.Path, target, StringComparison.Ordinal))
                destinations.Add(file.Path, new VideoClip(target, clip.Emotion));
        }

        var files = new List<FileMove>();
        foreach (var (path, video) in destinations)
        {
            var sidecar = Path.ChangeExtension(path, ".info");
            if (File.Exists(sidecar)) files.Add(Stage(sidecar, Path.ChangeExtension(video.Path, ".info")));
            files.Add(Stage(path, video.Path));
        }

        var sources = files.Select(file => file.Source).ToHashSet(Paths);
        foreach (var video in destinations.Values)
        {
            VerifyAvailable(video.Path);
            VerifyAvailable(Path.ChangeExtension(video.Path, ".info"));
        }

        // Free all names before assigning any new numbers. Undo in reverse order if anything fails.
        var journal = new Stack<(string From, string To)>();
        try
        {
            foreach (var file in files) Rename(file.Source, file.Staged);
            foreach (var file in files) Rename(file.Staged, file.Target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            var rollbackErrors = new List<string>();
            while (journal.TryPop(out var step))
            {
                try { File.Move(step.To, step.From); }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add($"{step.To} → {step.From}: {rollbackError.Message}");
                }
            }
            if (rollbackErrors.Count > 0)
                throw new IOException(error.Message + Environment.NewLine + string.Join(Environment.NewLine, rollbackErrors), error);
            throw;
        }
        return destinations;

        void VerifyAvailable(string path)
        {
            if (Exists(path) && !sources.Contains(path)) throw new IOException(path);
        }

        void Rename(string from, string to)
        {
            File.Move(from, to);
            journal.Push((from, to));
        }
    }

    internal static FileStream LockFolder(string folder)
    {
        var path = Path.Combine(folder, ".microexpressions.lock");
        var deadline = Environment.TickCount64 + 1000;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33 && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }

    internal static string NextAvailablePath(string folder)
    {
        var next = Directory.EnumerateFiles(folder).Where(IsVideo)
            .Select(path => NumberOf(path) ?? BigInteger.Zero).DefaultIfEmpty(BigInteger.Zero).Max() + 1;
        while (true)
        {
            var path = NumberedPath(folder, next++);
            if (!Exists(path) && !Exists(Path.ChangeExtension(path, ".info"))) return path;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static bool IsVideo(string path) => Paths.Equals(Path.GetExtension(path), ".mp4");
    private static BigInteger? NumberOf(string path) =>
        BigInteger.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number : null;
    private static string NumberedPath(string folder, BigInteger number) =>
        Path.Combine(folder, number.ToString(CultureInfo.InvariantCulture) + ".mp4");
    private static FileMove Stage(string source, string target) =>
        new(source, Path.Combine(Path.GetDirectoryName(source)!, $".micro-move-{Guid.NewGuid():N}.tmp"), target);
}
