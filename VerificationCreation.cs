using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Microexpressions;

internal static class VerificationCreation
{
    public static async Task Run(MainWindow window, string output, (string FFmpeg, string YtDlp) tools, Action<bool, string> check)
    {
        var root = Path.Combine(output, "creation-fixtures", Guid.NewGuid().ToString("N"));
        var dates = ClipPlan.Read("""
            [
              {"link":"https://youtu.be/-c_PgkemtaA?t=12","cuts":[{"emotion":" contempt ","start":"16:12.125","end":"16:15"}]},
              {"link":"https://www.youtube.com/watch?v=-c_PgkemtaA","cuts":[{"emotion":"Neutral","start":"01:00:00,25","end":"01:00:01"}]}
            ]
            """);
        check(dates.Count == 1 && dates[0].Cuts.Count == 2 && dates[0].Cuts[0].Emotion == "Contempt" &&
              dates[0].Cuts[0].Start == TimeSpan.FromMilliseconds(972125),
              "Equivalent YouTube links are grouped and fractional time codes are parsed");
        try
        {
            ClipPlan.Read("""[{"link":"https://example.com/video","cuts":[{"emotion":"../Outside","start":"00:01","end":"00:02"}]}]""");
            check(false, "Path-like emotions are rejected");
        }
        catch (CreationException error) { check(error.Key == "InvalidEmotion", "Path-like emotions are rejected"); }

        var expected = new Preferences
        {
            FFmpegPath = tools.FFmpeg, YtDlpPath = tools.YtDlp,
            VideoFolder = Path.Combine(root, "clipes"), OutputFolder = Path.Combine(root, "clipes"),
            TempFolder = Path.Combine(root, "temporários"), JsonFolder = root,
            StorageFolder = Path.Combine(root, "preferências")
        };
        var programFolder = Path.Combine(root, "program");
        var store = new PreferenceStore(programFolder);
        store.Save(new Preferences { English = true });
        check(store.Read().English && File.Exists(Path.Combine(programFolder, "Settings", "preferences.json")),
              "Default preferences are stored in the program's Settings folder");
        var defaultLibrary = Path.Combine(programFolder, "Videos");
        check(TrainingSession.FindVideoFolder(programFolder, null) == defaultLibrary &&
              new Preferences { VideoFolder = defaultLibrary }.EffectiveOutputFolder == defaultLibrary,
              "Videos is the default library and an unset output follows the training library");
        Directory.CreateDirectory(defaultLibrary);
        check(TrainingSession.FindVideoFolder(programFolder, Path.Combine(programFolder, "!Videos")) == defaultLibrary,
              "A saved legacy library path resolves after the folder is renamed to Videos");
        store.Save(expected);
        var loaded = store.Read();
        check(loaded.FFmpegPath == expected.FFmpegPath && loaded.YtDlpPath == expected.YtDlpPath &&
              loaded.OutputFolder == expected.OutputFolder && loaded.TempFolder == expected.TempFolder &&
              loaded.VideoFolder == expected.VideoFolder && loaded.JsonFolder == expected.JsonFolder &&
              loaded.StorageFolder == expected.StorageFolder && !loaded.English, "Custom tool and folder settings survive reopening");
        loaded.StorageFolder = null;
        store.Save(loaded);
        check(store.Read().StorageFolder is null && store.Read().OutputFolder == expected.OutputFolder,
              "Returning to the default settings folder updates the locator");

        window.ShowSettings();
        await Verification.Capture(window, Path.Combine(output, "11-configuracoes.png"));
        var settings = window.SettingsPage;
        var fields = Verification.VisualChildren<TextBox>(settings).ToDictionary(AutomationProperties.GetName);
        check(fields.Values.Count(field => field.Text.Length == 0 && HasPlaceholder(field)) == 8,
              "All eight empty settings fields show placeholders");
        void Set(string label, string value)
        {
            var field = fields[label];
            field.Text = value;
            field.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        }
        var embeddedTools = Path.Combine(AppContext.BaseDirectory, "Tools");
        if (File.Exists(Path.Combine(embeddedTools, "ffmpeg.exe")) && File.Exists(Path.Combine(embeddedTools, "yt-dlp.exe")))
        {
            Click(settings.TestToolsButton);
            await WaitUntil(() => settings.TestToolsButton.IsEnabled);
            check(settings.ToolDetails.Text.Contains(Path.Combine(embeddedTools, "ffmpeg.exe")) &&
                  settings.ToolDetails.Text.Contains(Path.Combine(embeddedTools, "yt-dlp.exe")),
                  "Empty tool settings discover both executables inside the program's Tools folder");
        }
        Set("FFmpeg", expected.FFmpegPath);
        Set("yt-dlp", expected.YtDlpPath);
        Set(window.Model.Copy["TrainingFolder"], expected.VideoFolder);
        Set(window.Model.Copy["TempFolder"], expected.TempFolder);
        Set(window.Model.Copy["JsonFolder"], expected.JsonFolder);
        Set(window.Model.Copy["StorageFolder"], expected.StorageFolder);
        Click(settings.TestToolsButton);
        await WaitUntil(() => settings.TestToolsButton.IsEnabled);
        check(settings.ToolStatus.Text.Contains("FFmpeg disponível") && settings.ToolStatus.Text.Contains("yt-dlp disponível"),
              "The Settings page verifies both real executables");
        Click(settings.SaveSettingsButton);
        check(settings.SaveStatus.Text == window.Model.Copy["SettingsSaved"] && window.Model.Preferences.OutputFolder is null &&
              window.Model.Preferences.EffectiveOutputFolder == expected.VideoFolder,
              "Saving the training library routes new videos there when the output setting is blank");

        await VerifyFormatLimit(tools.YtDlp, root, check);

        var fixture = Path.Combine(root, "sample.mp4");
        var generated = await MediaTools.RunAsync(tools.FFmpeg,
            ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=25:duration=5",
             "-f", "lavfi", "-i", "sine=frequency=440:duration=5",
             "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", fixture], root, CancellationToken.None);
        check(generated.ExitCode == 0, "Real FFmpeg generated a deterministic MP4 for the local server");
        var contempt = Directory.CreateDirectory(Path.Combine(expected.OutputFolder, "Contempt")).FullName;
        File.Copy(fixture, Path.Combine(contempt, "1.mp4"));
        File.Copy(fixture, Path.Combine(contempt, "3.MP4"));
        File.WriteAllText(Path.Combine(contempt, "100.txt"), "");
        var originalSize = new FileInfo(fixture).Length;
        await using var server = new MediaServer(await File.ReadAllBytesAsync(fixture));
        window.ShowCreator();
        var creator = window.CreatorPage;
        check(creator.RemoveAudioCheckBox.IsChecked == true, "Remove audio is checked by default");
        creator.JsonBox.Focus();
        await Verification.Capture(window, Path.Combine(output, "16-plano-vazio.png"));
        check(creator.JsonBox.Text.Length == 0 && HasPlaceholder(creator.JsonBox), "An empty cut plan shows a placeholder without changing the JSON");
        var placeholder = (TextBlock)creator.JsonBox.Template.FindName("Placeholder", creator.JsonBox);
        var example = placeholder.Text;
        var placeholderStart = placeholder.TranslatePoint(new Point(), creator.JsonBox);
        var caretStart = creator.JsonBox.GetRectFromCharacterIndex(0);
        check(!caretStart.IsEmpty && Math.Abs(placeholderStart.Y - caretStart.Y) <= 2 &&
              Math.Abs(placeholderStart.X - caretStart.X) <= 3,
              $"The empty editor caret aligns with the first line of the placeholder ({caretStart.Location} / {placeholderStart})");
        Click(creator.ExampleButton);
        check(ClipPlan.Read(example).Count == 1 && creator.JsonBox.Text == example && creator.JsonBox.CaretIndex == 0,
              "The placeholder is valid JSON and Insert example copies it into the editor");
        var alternateLink = server.Link + "#segundo-corte";
        File.WriteAllText(Path.Combine(contempt, "6.info"), "existing metadata");
        creator.JsonBox.Text = JsonSerializer.Serialize(new[]
        {
            new { link = server.Link, cuts = new[] { new { emotion = "contempt", start = "00:01.200", end = "00:02.400" } } },
            new { link = alternateLink, cuts = new[] { new { emotion = "Contempt", start = "00:02,000", end = "00:03" },
                new { emotion = "Contempt", start = "00:03", end = "00:04" } } }
        }, new JsonSerializerOptions { WriteIndented = true });
        await Verification.Capture(window, Path.Combine(output, "12-criar-videos.png"));
        check(!HasPlaceholder(creator.JsonBox), "Typing a cut plan hides the placeholder");
        var fullSize = new Size(window.Width, window.Height);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SwitchLanguage();
        await Verification.Capture(window, Path.Combine(output, "15-compacto-ingles.png"));
        var buttonBounds = creator.StartButton.TransformToAncestor(window).TransformBounds(new Rect(creator.StartButton.RenderSize));
        check(new Rect(window.RenderSize).Contains(buttonBounds) && creator.JsonBox.ActualHeight > 180,
              "The creator editor and generate button fit at minimum size in English");
        window.SwitchLanguage();
        window.Width = fullSize.Width;
        window.Height = fullSize.Height;
        Click(creator.StartButton);
        await WaitUntil(() => creator.StageLabel.Text.StartsWith("Baixando", StringComparison.Ordinal) || !creator.IsRunning);
        check(creator.IsRunning && creator.ActivityBar.IsIndeterminate && creator.CancelButton.IsVisible, "The download stage displays its active progress animation and cancel action");
        await Verification.Capture(window, Path.Combine(output, "13-baixando.png"));
        await WaitUntil(() => !creator.IsRunning);
        check(creator.StageLabel.Text == window.Model.Copy["CreationDone"], "yt-dlp downloaded the fixture and FFmpeg cut it through the UI: " + creator.ErrorDetails.Text);
        check(File.Exists(Path.Combine(contempt, "4.mp4")) && File.Exists(Path.Combine(contempt, "5.mp4")) &&
              new FileInfo(Path.Combine(contempt, "3.MP4")).Length == originalSize && !File.Exists(Path.Combine(contempt, "2.mp4")),
              "Outputs use highest existing MP4 number plus one with gaps and mixed case, without overwriting");
        using var firstInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(contempt, "4.info")));
        using var secondInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(contempt, "5.info")));
        var metadata = firstInfo.RootElement;
        var alternateMetadata = secondInfo.RootElement;
        check(metadata.GetProperty("title").GetString() == "sample" &&
              metadata.GetProperty("link").GetString() == server.Link &&
              metadata.GetProperty("start").GetString() == "00:01.200" && metadata.GetProperty("end").GetString() == "00:02.400" &&
              alternateMetadata.GetProperty("link").GetString() == alternateLink &&
              alternateMetadata.GetProperty("sourceUrl").GetString() == server.Link &&
              alternateMetadata.GetProperty("start").GetString() == "00:02,000",
              "Each MP4 gets matching JSON metadata with the title, exact source link and times from its cut");
        check(File.ReadAllText(Path.Combine(contempt, "6.info")) == "existing metadata" &&
              !File.Exists(Path.Combine(contempt, "6.mp4")) &&
              File.Exists(Path.Combine(contempt, "7.mp4")) && File.Exists(Path.Combine(contempt, "7.info")),
              "Publishing skips a number reserved by an existing .info file without overwriting it");
        var probe = await MediaTools.RunAsync(tools.FFmpeg, ["-hide_banner", "-i", Path.Combine(contempt, "4.mp4"),
            "-map", "0:v:0", "-t", "0", "-f", "null", "-"], root, CancellationToken.None);
        check(probe.ExitCode == 0 && probe.Details.Contains("Duration: 00:00:01.20") && probe.Details.Contains("Video: h264") &&
              !probe.Details.Contains("Audio:"), "Default export is a decodable 1.20-second MP4 without any audio track");
        check(window.Model.Session.Clips.Count == 3 && !Directory.EnumerateFileSystemEntries(expected.TempFolder).Any(),
              "New clips join the active library when folders match, and downloaded originals are cleaned up");
        await Verification.Capture(window, Path.Combine(output, "14-clipes-salvos.png"));

        creator.RemoveAudioCheckBox.IsChecked = false;
        creator.JsonBox.Text = Plan(server.Link, new { emotion = "Happiness", start = "00:01", end = "00:02" });
        Click(creator.StartButton);
        await WaitUntil(() => !creator.IsRunning);
        var withAudio = await MediaTools.RunAsync(tools.FFmpeg,
            ["-hide_banner", "-i", Path.Combine(expected.OutputFolder, "Happiness", "1.mp4"),
             "-map", "0:a:0", "-t", "0", "-f", "null", "-"], root, CancellationToken.None);
        check(creator.StageLabel.Text == window.Model.Copy["CreationDone"] && withAudio.ExitCode == 0 &&
              withAudio.Details.Contains("Audio: aac"), "Unchecking Remove audio preserves a decodable audio track");

        creator.JsonBox.Text = Plan(server.Link, new { emotion = "Contempt", start = "00:01", end = "00:02" });
        Click(creator.StartButton);
        await WaitUntil(() => creator.StageLabel.Text.StartsWith("Baixando", StringComparison.Ordinal) || !creator.IsRunning);
        Click(creator.CancelButton);
        await WaitUntil(() => !creator.IsRunning);
        check(creator.StageLabel.Text == window.Model.Copy["CreationCancelled"] && !File.Exists(Path.Combine(contempt, "8.mp4")) &&
              !File.Exists(Path.Combine(contempt, "8.info")) &&
              !Directory.EnumerateFileSystemEntries(expected.TempFolder).Any(), "Cancelling a download leaves no partial clips or temporary files");

        window.ShowSettings();
        Set("FFmpeg", Path.Combine(root, "missing-ffmpeg.exe"));
        Set("yt-dlp", Path.Combine(root, "missing-yt-dlp.exe"));
        Click(settings.SaveSettingsButton);
        window.ShowCreator();
        Click(creator.StartButton);
        await WaitUntil(() => !creator.IsRunning);
        check(creator.StageLabel.Text == window.Model.Copy["CreationStopped"] &&
              creator.ErrorDetails.Text.Contains("FFmpeg") && creator.ErrorDetails.Text.Contains("yt-dlp") &&
              !File.Exists(Path.Combine(contempt, "8.mp4")), "A failed preflight identifies both missing executables and creates no clip");
    }

    private static string Plan(string url, params object[] cuts) =>
        JsonSerializer.Serialize(new[] { new { link = url, cuts } }, new JsonSerializerOptions { WriteIndented = true });

    private static bool HasPlaceholder(TextBox field) =>
        field.Template.FindName("Placeholder", field) is TextBlock { IsVisible: true, Text.Length: > 0 };

    private static async Task VerifyFormatLimit(string ytDlp, string root, Action<bool, string> check)
    {
        var info = Path.Combine(root, "formats.info.json");
        await File.WriteAllTextAsync(info, """
            {
              "id": "format-test",
              "title": "Format selection test",
              "formats": [
                {"format_id":"4k","url":"https://example.com/4k.mp4","ext":"mp4","height":2160,"width":3840,"vcodec":"avc1","acodec":"aac"},
                {"format_id":"1080p","url":"https://example.com/1080p.mp4","ext":"mp4","height":1080,"width":1920,"vcodec":"avc1","acodec":"aac"},
                {"format_id":"720p","url":"https://example.com/720p.mp4","ext":"mp4","height":720,"width":1280,"vcodec":"avc1","acodec":"aac"}
              ]
            }
            """);
        var result = await MediaTools.RunAsync(ytDlp, ["--ignore-config", "--simulate", "--load-info-json", info,
            "--format", ClipCreation.DownloadFormats, "--print", "%(height)s"], root, CancellationToken.None);
        check(result.ExitCode == 0 && result.Lines.Contains("1080") && !result.Lines.Contains("2160"),
              "yt-dlp selects the 1080p stream when a 4K stream is also advertised: " + result.Details);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Timed out waiting for the creation UI.");
            await Task.Delay(50);
        }
    }

    private sealed class MediaServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task serving;

        public MediaServer(byte[] content)
        {
            listener.Start();
            Link = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/sample.mp4";
            serving = Serve(content);
        }

        public string Link { get; }

        private async Task Serve(byte[] content)
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, leaveOpen: true);
                    var request = await reader.ReadLineAsync(stop.Token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(request)) continue;
                    while (await reader.ReadLineAsync(stop.Token).ConfigureAwait(false) is { Length: > 0 }) { }
                    await Task.Delay(700, stop.Token).ConfigureAwait(false);
                    var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: {content.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, stop.Token).ConfigureAwait(false);
                    if (request.StartsWith("GET ", StringComparison.Ordinal)) await stream.WriteAsync(content, stop.Token).ConfigureAwait(false);
                }
                catch (IOException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            try { await serving; }
            catch (OperationCanceledException) { }
            listener.Stop();
            stop.Dispose();
        }
    }
}
