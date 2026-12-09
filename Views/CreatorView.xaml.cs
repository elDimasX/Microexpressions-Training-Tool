using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Microexpressions;

public partial class CreatorView : UserControl
{
    private const string Sample = """
        [
          {
            "link": "https://www.youtube.com/watch?v=-c_PgkemtaA",
            "cuts": [
              { "emotion": "Contempt", "start": "16:12", "end": "16:15" },
              { "emotion": "Contempt", "start": "16:29", "end": "16:31" },
              { "emotion": "Contempt", "start": "17:13", "end": "17:15" }
            ]
          }
        ]
        """;

    private readonly ObservableCollection<string> clips = [];
    private Workspace Model => (Workspace)DataContext;
    private CancellationTokenSource? cancellation;
    private Task? work;
    private CreationProgress? latest;
    private CreationException? problem;
    private string? resultStage;
    private string? batchOutput;
    private bool loadingJson;
    internal bool IsRunning => cancellation is not null;
    internal event Action<string, IReadOnlyList<string>>? ClipsCreated;

    public CreatorView()
    {
        InitializeComponent();
        JsonBox.Tag = Sample;
        CreatedClips.ItemsSource = clips;
    }

    private string T(string key) => Model.Copy[key];

    internal void Refresh()
    {
        OutputLabel.Text = batchOutput ?? Model.Preferences.EffectiveOutputFolder;
        OutputCaption.Text = T(batchOutput is null ? "OutputFolder" : "BatchFolder");
        OpenOutputButton.IsEnabled = Directory.Exists(OutputLabel.Text);
        var stage = IsRunning && cancellation!.IsCancellationRequested
            ? "Cancelling" : resultStage ?? latest?.Stage ?? (IsRunning ? "ValidatingPlan" : null);
        StageLabel.Text = stage switch
        {
            "Downloading" => string.Format(T(stage), latest!.Video, latest.Videos),
            "Cutting" => string.Format(T(stage), Model.Emotions.First(emotion => emotion.Key == latest!.Cut!.Emotion).Label),
            null => T("ProgressIdle"),
            _ => T(stage)
        };
        var total = latest?.Total ?? 0;
        CountsLabel.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (total > 0) CountsLabel.Text = string.Format(T("ProgressCounts"), latest!.Completed, total);
        CurrentCut.Text = resultStage is null && latest?.Cut is { } cut ? ClipCreation.FormatRange(cut) : "";
        ErrorDetails.Text = problem is null ? "" : string.Join(Environment.NewLine, new[] { T(problem.Key), problem.Detail }.Where(text => !string.IsNullOrWhiteSpace(text)));
        ErrorDetails.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        FilesPanel.Visibility = clips.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusGlyph.Text = resultStage switch
        {
            "CreationDone" => "\uE73E",
            "CreationStopped" => "\uE7BA",
            "CreationCancelled" => "\uE711",
            _ => "\uE916"
        };
        StatusGlyph.SetResourceReference(TextBlock.ForegroundProperty,
            problem is not null ? "WrongInk" : resultStage == "CreationDone" ? "CorrectInk" : "Accent");
        var percent = latest?.Percent;
        ActivityBar.IsIndeterminate = IsRunning && (percent is null || stage == "Cancelling");
        ActivityBar.Value = resultStage == "CreationDone" ? 1 : percent ?? 0;
    }

    private void Example_Click(object sender, RoutedEventArgs e)
    {
        JsonBox.Text = Sample;
        JsonBox.Focus();
        JsonBox.CaretIndex = 0;
    }

    private void Json_Changed(object sender, TextChangedEventArgs e) =>
        ExampleButton.IsEnabled = !IsRunning && !loadingJson && string.IsNullOrWhiteSpace(((TextBox)sender).Text);

    private async void OpenJson_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = T("OpenJson"), Filter = "JSON (*.json)|*.json", CheckFileExists = true,
            InitialDirectory = Model.Preferences.EffectiveJsonFolder
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        loadingJson = true;
        SetWorking(false);
        try { JsonBox.Text = await File.ReadAllTextAsync(picker.FileName); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = new CreationException("FileReadFailed", error.Message);
            resultStage = "CreationStopped";
            Refresh();
        }
        finally
        {
            loadingJson = false;
            SetWorking(false);
        }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (IsRunning || loadingJson) return;
        work = RunAsync();
        await work;
        work = null;
    }

    private async Task RunAsync()
    {
        latest = null;
        problem = null;
        resultStage = null;
        batchOutput = Model.Preferences.EffectiveOutputFolder;
        clips.Clear();
        try
        {
            using var tokenSource = new CancellationTokenSource();
            cancellation = tokenSource;
            SetWorking(true);
            var settings = Model.Preferences.Copy();
            settings.OutputFolder = batchOutput;
            var json = JsonBox.Text;
            var removeAudio = RemoveAudioCheckBox.IsChecked == true;
            var progress = new Progress<CreationProgress>(update =>
            {
                latest = update;
                if (update.Clip is not null) clips.Add(update.Clip);
                Refresh();
            });
            Refresh();
            await Task.Run(() => ClipCreation.RunAsync(ClipPlan.Read(json), settings, removeAudio, progress, tokenSource.Token));
            resultStage = "CreationDone";
        }
        catch (OperationCanceledException) { resultStage = "CreationCancelled"; }
        catch (CreationException error)
        {
            problem = error;
            resultStage = "CreationStopped";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
        {
            problem = new CreationException("CreationIoError", error.Message);
            resultStage = "CreationStopped";
        }
        finally
        {
            cancellation = null;
            SetWorking(false);
            Refresh();
        }
        if (clips.Count > 0) ClipsCreated?.Invoke(batchOutput!, clips.ToArray());
    }

    private void SetWorking(bool running)
    {
        StartButton.IsEnabled = OpenJsonButton.IsEnabled = !running && !loadingJson;
        ExampleButton.IsEnabled = !running && !loadingJson && string.IsNullOrWhiteSpace(JsonBox.Text);
        JsonBox.IsReadOnly = running || loadingJson;
        RemoveAudioCheckBox.IsEnabled = !running;
        CancelButton.IsEnabled = running;
        CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => RequestCancel();

    private void RequestCancel()
    {
        cancellation?.Cancel();
        CancelButton.IsEnabled = false;
        Refresh();
    }

    internal async Task StopAsync()
    {
        RequestCancel();
        if (work is { } pending) await pending;
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(OutputLabel.Text) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            problem = new CreationException("OutputOpenFailed", error.Message);
            Refresh();
        }
    }
}
