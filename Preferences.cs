using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Microexpressions;

public sealed class Preferences
{
    private static readonly PreferenceStore Store = new(AppContext.BaseDirectory);
    internal const string VideoDirectory = "Videos";
    internal const string ToolsDirectory = "Tools";
    internal const string SettingsDirectory = "Settings";
    internal const string TemporaryDirectory = "temp";

    public bool English { get; set; }
    public bool DeveloperMode { get; set; }
    public bool ShowVideoTitle { get; set; }
    public string? VideoFolder { get; set; }
    public string? OutputFolder { get; set; }
    public string? TempFolder { get; set; }
    public string? JsonFolder { get; set; }
    public string? FFmpegPath { get; set; }
    public string? YtDlpPath { get; set; }
    public string? ProfileFolder { get; set; }

    [JsonIgnore] public string? StorageFolder { get; set; }
    [JsonIgnore] public string EffectiveVideoFolder => TrainingSession.FindVideoFolder(AppContext.BaseDirectory, VideoFolder);
    [JsonIgnore] public string EffectiveOutputFolder => OutputFolder ?? EffectiveVideoFolder;
    [JsonIgnore] public string EffectiveTempFolder => TempFolder ?? Path.Combine(AppContext.BaseDirectory, TemporaryDirectory);
    [JsonIgnore] public string EffectiveJsonFolder => JsonFolder ?? AppContext.BaseDirectory;
    [JsonIgnore] public string EffectiveProfileFolder => ProfileFolder ?? Path.Combine(
        StorageFolder ?? Path.Combine(AppContext.BaseDirectory, SettingsDirectory), "Profile");

    public Preferences Copy() => (Preferences)MemberwiseClone();

    public static Preferences Read() => Store.Read(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microexpressions", "preferences.json"));

    public bool Save()
    {
        try { SaveOrThrow(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public void SaveOrThrow() => Store.Save(this);
}

internal sealed class PreferenceStore(string programFolder)
{
    private static readonly JsonSerializerOptions JsonFormat = new() { WriteIndented = true };
    private const string FileName = "preferences.json";
    private string DefaultFolder => Path.Combine(programFolder, Preferences.SettingsDirectory);
    private string LocationFile => Path.Combine(DefaultFolder, "preferences-location.json");
    private string LegacyLocationFile => Path.Combine(programFolder, "preferences-location.json");

    public Preferences Read(string? legacyFile = null)
    {
        var folder = CustomFolder(ReadFile<string>(File.Exists(LocationFile) ? LocationFile : LegacyLocationFile));

        var file = Path.Combine(folder ?? DefaultFolder, FileName);
        var preferences = ReadFile<Preferences>(file);
        if (preferences is null && folder is null && !File.Exists(file))
        {
            preferences = ReadFile<Preferences>(Path.Combine(programFolder, FileName));
            if (preferences is null && legacyFile is not null) preferences = ReadFile<Preferences>(legacyFile);
        }

        preferences ??= new();
        preferences.StorageFolder = folder;
        return preferences;
    }

    public void Save(Preferences preferences)
    {
        var folder = CustomFolder(preferences.StorageFolder);
        var currentFolder = ReadFile<string>(LocationFile);
        WriteFile(Path.Combine(folder ?? DefaultFolder, FileName), preferences);
        if (!string.Equals(currentFolder, folder, StringComparison.OrdinalIgnoreCase) ||
            (!File.Exists(LocationFile) && File.Exists(LegacyLocationFile)))
            WriteFile(LocationFile, folder);
    }

    private string? CustomFolder(string? folder) =>
        folder is not null && Path.IsPathFullyQualified(folder) &&
        !string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(DefaultFolder), StringComparison.OrdinalIgnoreCase)
            ? folder
            : null;

    private static T? ReadFile<T>(string path) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static void WriteFile<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staged, JsonSerializer.Serialize(value, JsonFormat));
            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
