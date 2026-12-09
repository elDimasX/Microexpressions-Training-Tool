using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Microexpressions;

// Optional local verification: exercises the real window, media decoder and training flow.
internal static class Verification
{
    public static async Task<int> Run(MainWindow window, string output, (string FFmpeg, string YtDlp)? tools = null)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var report = new List<string>();
        void Check(bool condition, string description)
        {
            report.Add($"{(condition ? "PASS" : "FAIL")} {description}");
            if (!condition) throw new InvalidOperationException(description);
        }
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!window.MediaReady && !window.MediaFailed && DateTime.UtcNow < deadline) await Task.Delay(100);
            Check(window.Model.Session.Clips.Count > 0, $"Existing catalog loaded: {window.Model.Session.Clips.Count} videos");
            Check(window.Model.Session.Clips.Select(c => c.Emotion).Distinct().Count() == 8, "All eight existing categories found");
            Check(window.MediaReady, "Native MP4 decoder opened the actual training video: " + window.MediaErrorDetail);
            foreach (var rate in new[] { 1.5, 2, 0.5, 0.25, 1 })
            {
                window.SpeedButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(window.Player.SpeedRatio == rate, $"Playback speed cycles through {rate}x");
            }
            var attemptsBefore = window.Profile.Data.Attempts.Count;
            var first = window.Model.Session.Current!;
            Check(!window.Model.Session.Next(), "Next exercise stays locked before a correct answer");
            window.TogglePlayback(true);
            Check(window.PlayLabel.Text == window.Model.Copy["Pause"] &&
                  window.PlayGlyph.Data == (Geometry)window.FindResource("PauseIcon"),
                  "Playback uses the new pause icon");
            await Task.Delay(550);
            window.TogglePlayback();
            Check(window.Player.Position > TimeSpan.Zero, "Playback advances through real video frames");
            await Capture(window, Path.Combine(output, "01-pratica.png"));
            var wrong = window.Model.Emotions.First(o => o.Key != first.Emotion);
            window.Answer(wrong);
            Check(!window.Model.Session.Solved && !window.NextButton.IsEnabled && wrong.Marker == "×", "Wrong answer receives feedback and permits retry");
            await Capture(window, Path.Combine(output, "02-tentar-novamente.png"));
            var correct = window.Model.Emotions.First(o => o.Key == first.Emotion);
            window.Answer(correct);
            Check(window.Model.Session.Solved && window.NextButton.IsEnabled && correct.Marker == "✓", "Correct answer unlocks next exercise");
            window.Answer(correct);
            var attempts = window.Profile.Data.Attempts.Skip(attemptsBefore).ToArray();
            Check(attempts.Length == 2 && attempts[0].Emotion == first.Emotion && attempts[0].SelectedEmotion == wrong.Key &&
                  !attempts[0].Correct && attempts[1].Correct,
                  "Each accepted answer records the actual emotion and selected emotion, including retries, once");
            await Capture(window, Path.Combine(output, "03-acerto.png"));
            window.Player.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MediaElement.MediaEndedEvent));
            Check(window.PlayLabel.Text == window.Model.Copy["Replay"] &&
                  window.PlayGlyph.Data == (Geometry)window.FindResource("ReplayIcon"),
                  "Ended media uses the new replay icon");
            window.TogglePlayback(true);
            window.TogglePlayback();
            Check(window.PlayLabel.Text == window.Model.Copy["Continue"] &&
                  window.PlayGlyph.Data == (Geometry)window.FindResource("PlayIcon"),
                  "Paused media uses the new resume icon");
            Check(window.Icon is not null, "The application window has its embedded application icon");
            await VerifyMaximization(window, Check);
            await VerifyProfile(window, output, Check);
            window.SwitchLanguage();
            Check(window.Model.Copy["Practice"] == "Practice" && window.Model.Emotions[0].Label == "Happiness", "English updates labels without restarting or losing the current exercise");
            Check(window.Model.Session.Solved, "Language change preserves the answer state");
            await Capture(window, Path.Combine(output, "04-english.png"));
            window.SwitchLanguage();
            window.ShowLibrary();
            Check(window.DialogLayer.Visibility == Visibility.Visible, "Library dialog opens");
            await Capture(window, Path.Combine(output, "05-biblioteca.png"));
            window.CloseDialog();
            window.ShowHelp();
            await Capture(window, Path.Combine(output, "06-ajuda.png"));
            window.CloseDialog();
            window.Next();
            Check(window.Model.Session.Current?.Path != first.Path && !window.Model.Session.Solved && !window.NextButton.IsEnabled, "Next loads a different video and clears feedback");
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (!window.MediaReady && !window.MediaFailed && DateTime.UtcNow < deadline) await Task.Delay(100);
            Check(window.MediaReady, "Second video opens after navigation");
            var initialSize = new Size(window.Width, window.Height);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await Capture(window, Path.Combine(output, "07-janela-menor.png"));
            Check(window.EmotionCards.ActualWidth >= 290, "All emotion cards have room for readable labels at minimum window size");
            Check(PracticeFits(window), "All practice controls fit in Portuguese at minimum window size");
            window.SwitchLanguage();
            await Capture(window, Path.Combine(output, "08-janela-menor-ingles.png"));
            Check(PracticeFits(window), "All practice controls fit in English at minimum window size");
            window.SwitchLanguage();
            window.Width = initialSize.Width;
            window.Height = initialSize.Height;
            window.Model.Session.Load(null); window.LoadCurrent();
            Check(window.ChooseFolderButton.Visibility == Visibility.Visible && !window.EmotionCards.IsEnabled && !window.NextButton.IsEnabled, "Empty collection offers folder selection and disables training actions");
            await Capture(window, Path.Combine(output, "09-sem-videos.png"));

            var fixtures = Path.Combine(output, "fixtures");
            Directory.CreateDirectory(Path.Combine(fixtures, "Anger", "nested"));
            File.WriteAllText(Path.Combine(fixtures, "Anger", "nested", "broken.MP4"), "invalid media for verification");
            var session = new TrainingSession();
            Check(session.Load(fixtures) && session.Current?.Emotion == "Anger", "Nested files and case-insensitive MP4 extensions preserve the category");
            Check(!session.Answer("Fear") && session.Answer("Anger") && session.Next(), "Single-video catalog permits retry and loops safely");
            window.Model.Session.Load(fixtures); window.LoadCurrent();
            deadline = DateTime.UtcNow.AddSeconds(15);
            while (!window.MediaFailed && DateTime.UtcNow < deadline) await Task.Delay(100);
            Check(window.MediaFailed && window.NextButton.IsEnabled && !window.EmotionCards.IsEnabled, "Broken video produces a recoverable error and skip action");
            await Capture(window, Path.Combine(output, "10-erro-video.png"));
            if (tools is { } mediaTools)
                await VerificationCreation.Run(window, output, mediaTools, Check);
            await VerifyVideoMove(window, output, first.Path, Check);
            report.Add("Verification complete. Screenshots are rendered from the real WPF application.");
            File.WriteAllLines(Path.Combine(output, "verification.txt"), report);
            return 0;
        }
        catch (Exception error)
        {
            report.Add(error.ToString());
            File.WriteAllLines(Path.Combine(output, "verification.txt"), report);
            await Capture(window, Path.Combine(output, "failure.png"));
            return 1;
        }
    }

    private static bool PracticeFits(MainWindow window)
    {
        var bounds = new Rect(window.RenderSize);
        FrameworkElement[] controls = [window.VideoStage, window.ReplayButton, window.SpeedButton, window.EmotionCards, window.NextButton, window.KeyboardFooter];
        return controls.All(control => bounds.Contains(control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize))));
    }

    private static async Task VerifyVideoMove(MainWindow window, string output, string sample, Action<bool, string> check)
    {
        var library = Path.Combine(output, "move-fixtures", Guid.NewGuid().ToString("N"));
        var origin = Directory.CreateDirectory(Path.Combine(library, "Anger")).FullName;
        var destination = Directory.CreateDirectory(Path.Combine(library, "Fear")).FullName;
        var first = Path.Combine(origin, "1.mp4");
        var selected = Path.Combine(origin, "4.MP4");
        var last = Path.Combine(origin, "10.mp4");
        File.WriteAllText(first, "first");
        File.WriteAllText(selected, "selected");
        File.WriteAllText(Path.ChangeExtension(selected, ".info"), "selected metadata");
        File.WriteAllText(last, "last");
        File.WriteAllText(Path.ChangeExtension(last, ".info"), "last metadata");
        File.WriteAllText(Path.Combine(destination, "7.mp4"), "existing");
        var clip = new VideoClip(selected, "Anger");
        var rolledBack = false;
        using (File.Open(last, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { VideoOrganizer.Move(library, clip, "Fear"); }
            catch (IOException) { rolledBack = true; }
        }
        check(rolledBack && File.ReadAllText(selected) == "selected" &&
              File.ReadAllText(Path.ChangeExtension(selected, ".info")) == "selected metadata" &&
              !Directory.EnumerateFiles(origin, ".micro-move-*.tmp").Any(),
              "A locked source video rolls back the staged renames");
        var moves = VideoOrganizer.Move(library, clip, "Fear");
        var appended = Path.Combine(destination, "8.mp4");
        check(moves[clip.Path].Path == appended && !File.Exists(selected) && !File.Exists(last) &&
              File.ReadAllText(first) == "first" && File.ReadAllText(Path.Combine(origin, "2.mp4")) == "last" &&
              File.ReadAllText(Path.Combine(origin, "2.info")) == "last metadata" &&
              File.ReadAllText(appended) == "selected" && File.ReadAllText(Path.ChangeExtension(appended, ".info")) == "selected metadata" &&
              File.ReadAllText(Path.Combine(destination, "7.mp4")) == "existing",
              "Moving a video compacts the origin and appends one video and its .info to the destination");

        var playbackLibrary = Path.Combine(library, "playback");
        var playbackOrigin = Directory.CreateDirectory(Path.Combine(playbackLibrary, "Anger")).FullName;
        var playingPath = Path.Combine(playbackOrigin, "3.mp4");
        File.Copy(sample, playingPath);
        window.ShowSettings();
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        var trainingField = VisualChildren<TextBox>(window.SettingsPage)
            .Single(field => AutomationProperties.GetName(field) == window.Model.Copy["TrainingFolder"]);
        trainingField.Text = playbackLibrary;
        window.SettingsPage.SaveSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.ShowPractice();
        var menu = (MenuItem)window.VideoStage.ContextMenu.Items[0];
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(!window.DialogLayer.IsVisible, "Moving videos is unavailable while Developer mode is off");
        window.ShowSettings();
        window.SettingsPage.DeveloperModeCheckBox.IsChecked = true;
        await Capture(window, Path.Combine(output, "20-desenvolvedores.png"));
        check(window.SettingsPage.ShowVideoTitleCheckBox.IsEnabled && window.SettingsPage.ShowVideoTitleCheckBox.ActualHeight > 0,
              "Enabling Developer mode expands its options");
        window.SettingsPage.SaveSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.ShowPractice();
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (!window.MediaReady && !window.MediaFailed && DateTime.UtcNow < deadline) await Task.Delay(100);
        check(window.MediaReady && window.Model.Session.Current?.Path == playingPath, "Move fixture is open in the real player");
        window.TogglePlayback();
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var options = window.DialogContent.Children.OfType<UniformGrid>().Single().Children.OfType<RadioButton>().ToArray();
        check(options.Length == 7 && !window.DialogAction.IsEnabled, "The move dialog requires one of the other emotions");
        options[0].IsChecked = true;
        options.Single(option => Equals(option.Content, window.Model.Emotions.Single(emotion => emotion.Key == "Surprise").Label)).IsChecked = true;
        check(options.Count(option => option.IsChecked == true) == 1 && window.DialogAction.IsEnabled,
              "Move destinations are mutually exclusive radio buttons");
        await Capture(window, Path.Combine(output, "21-mover-video.png"));
        window.DialogAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        deadline = DateTime.UtcNow.AddSeconds(12);
        while ((!window.MediaReady || window.DialogLayer.IsVisible) && DateTime.UtcNow < deadline) await Task.Delay(100);
        check(window.MediaReady && !window.DialogLayer.IsVisible && !File.Exists(playingPath) &&
              window.Model.Session.Current is { Emotion: "Surprise" } current &&
              current.Path == Path.Combine(playbackLibrary, "Surprise", "1.mp4") && File.Exists(current.Path),
              "Confirming the dialog moves the open video and reloads it in its new category");
    }

    internal static IEnumerable<T> VisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in VisualChildren<T>(child)) yield return descendant;
        }
    }

    private static async Task VerifyMaximization(MainWindow window, Action<bool, string> check)
    {
        if (SystemParameters.VirtualScreenWidth != SystemParameters.PrimaryScreenWidth ||
            SystemParameters.VirtualScreenHeight != SystemParameters.PrimaryScreenHeight)
            return;

        window.WindowState = WindowState.Maximized;
        try
        {
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
            var frame = window.WindowFrame;
            var fromDevice = PresentationSource.FromVisual(frame)!.CompositionTarget!.TransformFromDevice;
            var topLeft = fromDevice.Transform(frame.PointToScreen(new Point()));
            var bottomRight = fromDevice.Transform(frame.PointToScreen(new Point(frame.ActualWidth, frame.ActualHeight)));
            var bounds = new Rect(topLeft, bottomRight);
            var workArea = SystemParameters.WorkArea;
            const double tolerance = 2;
            check(Math.Abs(bounds.Left - workArea.Left) <= tolerance && Math.Abs(bounds.Top - workArea.Top) <= tolerance &&
                  Math.Abs(bounds.Right - workArea.Right) <= tolerance && Math.Abs(bounds.Bottom - workArea.Bottom) <= tolerance,
                $"Maximized content fits the work area reserved by Windows ({bounds} / {workArea})");
        }
        finally
        {
            window.WindowState = WindowState.Normal;
            await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        }
    }

    private static async Task VerifyProfile(MainWindow window, string output, Action<bool, string> check)
    {
        var folder = Path.Combine(output, "profile-fixtures", Guid.NewGuid().ToString("N"));
        var profile = new LocalProfile(folder);
        var anotherInstance = new LocalProfile(folder);
        var clip = new VideoClip("practice.mp4", "Anger");
        profile.Record(clip, "Fear");
        anotherInstance.Record(clip, "Anger");
        profile.Refresh();
        check(profile.Error is null && profile.Data.Attempts.Count == 2 &&
              profile.Data.Attempts.Count(attempt => attempt.Correct) == 1,
              "Local profile persists every attempt and merges records from another instance");
        var reloaded = new LocalProfile(folder);
        check(reloaded.Data.Attempts.Select(attempt => attempt.Id).Distinct().Count() == 2,
              "Reopening a profile restores its attempts without duplication");
        var migrated = Path.Combine(folder, "moved");
        new ProfileStore(migrated).Merge(profile.Data.Attempts);
        profile.UseFolder(migrated);
        profile.Record(clip, "Anger");
        check(new LocalProfile(migrated).Data.Attempts.Count == 3 && File.Exists(Path.Combine(folder, "profile.json")),
              "Changing the profile folder keeps the attempt history");

        var chartProfile = new LocalProfile(null);
        window.ProfilePage.UseProfile(chartProfile);
        window.ShowProfile();
        await Capture(window, Path.Combine(output, "17-perfil-vazio.png"));
        check(window.ProfilePage.Scores.All(point => point == new Point(280, 200)),
              "Untrained emotions start with zero chart radius");
        for (var emotionIndex = 0; emotionIndex < TrainingSession.Keys.Length; emotionIndex++)
        {
            var key = TrainingSession.Keys[emotionIndex];
            var selectedWrong = TrainingSession.Keys[(emotionIndex + 1) % TrainingSession.Keys.Length];
            for (var attemptIndex = 0; attemptIndex < 8; attemptIndex++)
                chartProfile.Record(new VideoClip("sample.mp4", key), attemptIndex <= emotionIndex ? key : selectedWrong);
        }
        window.ProfilePage.Refresh();
        var before = window.ProfilePage.Scores[0];
        check(window.ProfilePage.Scores.Count == 8 && Math.Abs((before - new Point(280, 200)).Length - 130d / 8) < 0.001,
              "Radar axes use accuracy for the eight actual video emotions");
        chartProfile.Record(new VideoClip("sample.mp4", "Happiness"), "Happiness");
        window.ProfilePage.Refresh();
        check(window.ProfilePage.Scores[0].Y < before.Y, "A new correct answer immediately expands its radar axis");
        await Capture(window, Path.Combine(output, "18-perfil.png"));
        var size = new Size(window.Width, window.Height);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.SwitchLanguage();
        await Capture(window, Path.Combine(output, "19-perfil-compacto-ingles.png"));
        check(window.ProfilePage.Radar.ActualWidth > 0 && window.ProfileNav.IsVisible,
              "Profile chart and navigation remain available in the compact English layout");
        window.SwitchLanguage();
        window.Width = size.Width;
        window.Height = size.Height;
        window.ProfilePage.UseProfile(window.Profile);
        window.ShowPractice();
    }

    internal static async Task Capture(Window window, string path)
    {
        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Render);
        await Task.Delay(180);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
