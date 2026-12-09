using System.IO;
using System.Text.Json;

namespace Microexpressions;

internal sealed record TrainingAttempt(Guid Id, DateTimeOffset At, string Emotion, string SelectedEmotion, string Clip)
{
    public bool Correct => Emotion == SelectedEmotion;
}

internal sealed class ProfileData
{
    public int Version { get; set; } = 1;
    public List<TrainingAttempt> Attempts { get; set; } = [];
}

internal sealed class ProfileStore(string folder)
{
    public string FilePath => Path.Combine(folder, "profile.json");
    private static readonly JsonSerializerOptions JsonFormat = new() { WriteIndented = true };

    public ProfileData Read()
    {
        if (!File.Exists(FilePath)) return new();
        var data = JsonSerializer.Deserialize<ProfileData>(File.ReadAllText(FilePath), JsonFormat);
        if (data is null || data.Version != 1 || data.Attempts is null ||
            data.Attempts.Any(attempt => attempt is null || attempt.Id == Guid.Empty ||
                !TrainingSession.Keys.Contains(attempt.Emotion) || !TrainingSession.Keys.Contains(attempt.SelectedEmotion)))
            throw new JsonException("Invalid profile data.");
        return data;
    }

    public ProfileData Merge(IEnumerable<TrainingAttempt> attempts)
    {
        Directory.CreateDirectory(folder);
        // One writer at a time, including other running instances of the application.
        using var profileLock = AcquireLock();
        var data = Read();
        var known = data.Attempts.Select(attempt => attempt.Id).ToHashSet();
        foreach (var attempt in attempts)
            if (known.Add(attempt.Id)) data.Attempts.Add(attempt);
        var staged = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data, JsonFormat);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staged, FilePath, overwrite: true);
        }
        finally { File.Delete(staged); }
        return data;
    }

    private FileStream AcquireLock()
    {
        var deadline = Environment.TickCount64 + 250;
        while (true)
        {
            try { return new FileStream(Path.Combine(folder, "profile.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33 && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(10);
            }
        }
    }
}

internal sealed class LocalProfile
{
    private ProfileStore? store;
    private readonly List<TrainingAttempt> pending = [];
    public ProfileData Data { get; private set; } = new();
    public string? Error { get; private set; }

    public LocalProfile(string? folder)
    {
        if (folder is null) return; // Verification sessions keep training data in memory.
        store = new ProfileStore(folder);
        Refresh();
    }

    public void Record(VideoClip clip, string selectedEmotion)
    {
        var attempt = new TrainingAttempt(Guid.NewGuid(), DateTimeOffset.UtcNow, clip.Emotion, selectedEmotion, clip.Path);
        Data.Attempts.Add(attempt);
        pending.Add(attempt);
        Refresh();
    }

    public void Refresh()
    {
        try
        {
            if (store is not null)
                Data = pending.Count == 0 ? store.Read() : store.Merge(pending);
            pending.Clear();
            Error = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Error = error.Message;
        }
    }

    public void UseFolder(string folder)
    {
        store = new ProfileStore(folder);
        Refresh();
    }
}
