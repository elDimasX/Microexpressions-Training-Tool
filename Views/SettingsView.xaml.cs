using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Microexpressions;

public partial class SettingsView : UserControl
{
    private sealed class PathField(string key, Func<Preferences, string?> read, Action<Preferences, string?> write, string? executable = null) : Observable
    {
        private string label = key;
        public string Key { get; } = key;
        public string? Executable { get; } = executable;
        public Func<Preferences, string?> Read { get; } = read;
        public Action<Preferences, string?> Write { get; } = write;
        public string Label { get => label; set { label = value; Changed(); } }
        private string placeholder = "";
        public string Placeholder { get => placeholder; set { placeholder = value; Changed(); } }
        private string value = "";
        public string Value { get => value; set { this.value = value; Changed(); } }
    }

    private readonly PathField[] tools =
    [
        new("FFmpeg", p => p.FFmpegPath, (p, value) => p.FFmpegPath = value, "ffmpeg.exe"),
        new("yt-dlp", p => p.YtDlpPath, (p, value) => p.YtDlpPath = value, "yt-dlp.exe")
    ];
    private readonly PathField[] folders =
    [
        new("TrainingFolder", p => p.VideoFolder, (p, value) => p.VideoFolder = value),
        new("OutputFolder", p => p.OutputFolder, (p, value) => p.OutputFolder = value),
        new("TempFolder", p => p.TempFolder, (p, value) => p.TempFolder = value),
        new("JsonFolder", p => p.JsonFolder, (p, value) => p.JsonFolder = value),
        new("StorageFolder", p => p.StorageFolder, (p, value) => p.StorageFolder = value),
        new("ProfileFolder", p => p.ProfileFolder, (p, value) => p.ProfileFolder = value)
    ];

    private Workspace Model => (Workspace)DataContext;
    private IEnumerable<PathField> Fields => tools.Concat(folders);
    private readonly DispatcherTimer saveStatusTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private ToolCheck[]? toolResults;
    private bool checking;
    internal event Action<Preferences>? SaveRequested;
    internal event Action? SupportRequested;

    public SettingsView()
    {
        InitializeComponent();
        ProgramFolderLabel.Text = AppContext.BaseDirectory;
        saveStatusTimer.Tick += (_, _) => ClearStatus();
    }

    private string T(string key) => Model.Copy[key];

    internal void Activate()
    {
        if (ToolFields.ItemsSource is null)
        {
            foreach (var field in Fields) field.Value = field.Read(Model.Preferences) ?? "";
            DeveloperModeCheckBox.IsChecked = Model.Preferences.DeveloperMode;
            ShowVideoTitleCheckBox.IsChecked = Model.Preferences.ShowVideoTitle;
            Translate();
            ToolFields.ItemsSource = tools;
            FolderFields.ItemsSource = folders;
        }
    }

    internal void UpdateTrainingPath()
    {
        if (FolderFields.ItemsSource is not null)
            folders[0].Value = Model.Preferences.VideoFolder ?? "";
    }

    internal void Translate()
    {
        foreach (var field in tools)
            field.Placeholder = Path.Combine(Preferences.ToolsDirectory, field.Executable!);
        foreach (var field in folders)
        {
            field.Label = T(field.Key);
            field.Placeholder = T(field.Key + "Hint");
        }
        RenderToolStatus();
        ClearStatus();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: PathField field }) return;
        var current = field.Value.Trim();
        if (field.Executable is not null)
        {
            var toolsFolder = Path.Combine(AppContext.BaseDirectory, Preferences.ToolsDirectory);
            var picker = new OpenFileDialog
            {
                Title = field.Label, Filter = "Executável (*.exe)|*.exe", CheckFileExists = true,
                InitialDirectory = File.Exists(current) ? Path.GetDirectoryName(current)
                    : Directory.Exists(toolsFolder) ? toolsFolder : AppContext.BaseDirectory
            };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
                field.Value = picker.FileName;
        }
        else
        {
            var picker = new OpenFolderDialog
            {
                Title = field.Label, InitialDirectory = Directory.Exists(current) ? current : AppContext.BaseDirectory
            };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
                field.Value = picker.FolderName;
        }
    }

    private Preferences ReadDraft(IEnumerable<PathField> fields)
    {
        var draft = Model.Preferences.Copy();
        foreach (var field in fields)
        {
            var path = field.Value.Trim().Trim('"');
            if (path.Length == 0)
            {
                field.Write(draft, null);
                continue;
            }
            if (!Path.IsPathFullyQualified(path)) throw new CreationException("FullPathRequired", field.Label);
            field.Write(draft, Path.GetFullPath(path));
        }
        return draft;
    }

    private async void TestTools_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var draft = ReadDraft(tools);
            checking = true;
            toolResults = null;
            TestToolsButton.IsEnabled = false;
            RenderToolStatus();
            toolResults = await Task.Run(() => MediaTools.CheckAsync(draft, CancellationToken.None));
        }
        catch (CreationException error) { ShowStatus(T(error.Key) + " " + error.Detail, "WrongInk"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            ShowStatus(T("ToolsUnavailable") + " " + error.Message, "WrongInk");
        }
        finally
        {
            checking = false;
            TestToolsButton.IsEnabled = true;
            RenderToolStatus();
        }
    }

    private void RenderToolStatus()
    {
        var results = toolResults;
        var details = results is null ? "" : string.Join(Environment.NewLine + Environment.NewLine, results
            .Select(tool => tool.Ready ? tool.Path + Environment.NewLine + tool.Version : tool.Error)
            .Where(line => !string.IsNullOrWhiteSpace(line)));
        ToolStatus.Text = checking ? T("CheckingTools") : results is null ? "" : string.Join(Environment.NewLine, results.Select(tool =>
            string.Format(T(tool.Ready ? "ToolReady" : tool.Error is null ? "ToolMissing" : "ToolInvalid"), tool.Name)));
        ToolStatus.Visibility = ToolStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolStatus.SetResourceReference(TextBlock.ForegroundProperty, results is null ? "Muted" : results.All(tool => tool.Ready) ? "Accent" : "WrongInk");
        ToolDetails.Text = details;
        ToolDetails.Visibility = details.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var draft = ReadDraft(Fields);
            draft.DeveloperMode = DeveloperModeCheckBox.IsChecked == true;
            draft.ShowVideoTitle = ShowVideoTitleCheckBox.IsChecked == true;
            SaveRequested?.Invoke(draft);
            ShowStatus(T("SettingsSaved"), "Accent", autoHide: true);
        }
        catch (CreationException error) { ShowStatus(T(error.Key) + " " + error.Detail, "WrongInk"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowStatus(T("SettingsSaveFailed") + " " + error.Message, "WrongInk");
        }
    }

    private void ShowStatus(string text, string color, bool autoHide = false)
    {
        saveStatusTimer.Stop();
        SaveStatus.Text = text;
        SaveStatus.SetResourceReference(TextBlock.ForegroundProperty, color);
        if (autoHide) saveStatusTimer.Start();
    }

    private void ClearStatus()
    {
        saveStatusTimer.Stop();
        SaveStatus.Text = "";
    }

    private void Support_Click(object sender, RoutedEventArgs e) => SupportRequested?.Invoke();
}
