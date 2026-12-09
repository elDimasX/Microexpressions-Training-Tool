using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Microexpressions;

public partial class MainWindow : Window
{
    internal Workspace Model { get; }
    internal LocalProfile Profile { get; }
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer loadTimeout = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool ready, playing, failed, watched, paused, reloadPractice, closing;
    private bool movingVideo;
    private string? moveDestination;
    private double speed = 1;
    private string? feedbackKey, feedbackEmotion, dialog;
    private string? folder;
    private IInputElement? priorFocus;
    private readonly bool verification;
    internal bool MediaReady => ready;
    internal bool MediaFailed => failed;
    internal string? MediaErrorDetail { get; private set; }
    private string T(string key) => Model.Copy[key];
    private Brush ThemeBrush(string key) => (Brush)FindResource(key);

    public MainWindow(bool verification = false)
    {
        this.verification = verification;
        Model = new(verification);
        Profile = new LocalProfile(verification ? null : Model.Preferences.EffectiveProfileFolder);
        InitializeComponent();
        DataContext = Model;
        CreatorPage.ClipsCreated += IncludeCreatedClips;
        SettingsPage.SaveRequested += ApplySettings;
        SettingsPage.SupportRequested += ShowSupport;
        ProfilePage.UseProfile(Profile);
        UpdateProfileStatus();
        timer.Tick += (_, _) => UpdateTimeline();
        loadTimeout.Tick += (_, _) => SetMediaError("Media loading timed out.");
        StateChanged += (_, _) =>
        {
            var maximized = WindowState == WindowState.Maximized;
            UpdateWindowFrame(VisualTreeHelper.GetDpi(this));
            MaximizeGlyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty,
                maximized ? "RestoreIcon" : "MaximizeIcon");
        };
        DpiChanged += (_, args) => UpdateWindowFrame(args.NewDpi);
    }

    private void UpdateWindowFrame(DpiScale dpi)
    {
        if (WindowState != WindowState.Maximized)
        {
            WindowFrame.Margin = default;
            return;
        }

        // Windows extends a maximized frame past the work area by its invisible resize border.
        const int sizeFrameWidth = 32;
        const int sizeFrameHeight = 33;
        const int paddedBorder = 92;
        var dpiX = (uint)Math.Round(96 * dpi.DpiScaleX);
        var dpiY = (uint)Math.Round(96 * dpi.DpiScaleY);
        var horizontal = (GetSystemMetricsForDpi(sizeFrameWidth, dpiX) + GetSystemMetricsForDpi(paddedBorder, dpiX)) / dpi.DpiScaleX;
        var vertical = (GetSystemMetricsForDpi(sizeFrameHeight, dpiY) + GetSystemMetricsForDpi(paddedBorder, dpiY)) / dpi.DpiScaleY;
        WindowFrame.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetricsForDpi(int metric, uint dpi);

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        folder = Model.Preferences.EffectiveVideoFolder;
        try { Model.Session.Load(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowMessage(T("FolderError"), ex.Message); }
        Model.Refresh();
        LoadCurrent();
    }

    internal void LoadCurrent()
    {
        reloadPractice = false;
        timer.Stop(); loadTimeout.Stop();
        Player.Stop(); Player.Close();
        ready = playing = failed = watched = paused = false;
        MediaErrorDetail = null;
        feedbackKey = feedbackEmotion = null;
        foreach (var emotion in Model.Emotions) emotion.Mark(null);
        EmotionCards.IsEnabled = ReplayButton.IsEnabled = SpeedButton.IsEnabled = NextButton.IsEnabled = false;
        CenterPlay.Visibility = Visibility.Collapsed;
        VideoPlaceholder.Visibility = Visibility.Visible;
        PlaybackProgress.Value = 0;
        PlaybackTime.Text = "0:00 / 0:00";
        UpdateTexts();
        Model.Refresh();
        if (Model.Session.Current is null) return;
        Player.Source = new Uri(Model.Session.Current.Path);
        Player.SpeedRatio = speed;
        Player.Play();
        loadTimeout.Start();
    }

    private void Player_Opened(object sender, RoutedEventArgs e)
    {
        if (Player.Source?.LocalPath != Model.Session.Current?.Path) return;
        loadTimeout.Stop(); failed = false;
        Player.Pause();
        // Prime the first decoded frame without giving away the category in the UI.
        Player.Position = TimeSpan.FromMilliseconds(1);
        ready = true;
        VideoPlaceholder.Visibility = Visibility.Collapsed;
        CenterPlay.Visibility = Visibility.Visible;
        EmotionCards.IsEnabled = ReplayButton.IsEnabled = SpeedButton.IsEnabled = true;
        UpdateTexts(); UpdateTimeline();
    }

    private void Player_Ended(object sender, RoutedEventArgs e)
    {
        playing = false; watched = true;
        timer.Stop();
        PlaybackProgress.Value = 1;
        CenterPlay.Visibility = Visibility.Collapsed;
        UpdateTexts();
    }

    private void Player_Failed(object sender, ExceptionRoutedEventArgs e)
        => SetMediaError(e.ErrorException.Message);

    private void SetMediaError(string detail)
    {
        timer.Stop(); loadTimeout.Stop(); Player.Stop(); ready = playing = false; failed = true;
        MediaErrorDetail = detail;
        VideoPlaceholder.Visibility = Visibility.Visible;
        CenterPlay.Visibility = Visibility.Collapsed;
        EmotionCards.IsEnabled = ReplayButton.IsEnabled = SpeedButton.IsEnabled = false;
        NextButton.IsEnabled = Model.Session.Current is not null;
        UpdateTexts();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlayback();
    internal void TogglePlayback(bool replay = false)
    {
        if (!ready || failed) return;
        if (playing && !replay)
        {
            Player.Pause(); playing = false; paused = true; timer.Stop(); CenterPlay.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (watched || replay) Player.Position = TimeSpan.Zero;
            watched = paused = false; playing = true;
            Player.SpeedRatio = speed;
            Player.Play(); timer.Start(); CenterPlay.Visibility = Visibility.Collapsed;
        }
        UpdateTexts();
    }

    private void UpdateTimeline()
    {
        if (!Player.NaturalDuration.HasTimeSpan) return;
        var duration = Player.NaturalDuration.TimeSpan;
        var position = Player.Position;
        PlaybackTime.Text = $"{position:m\\:ss} / {duration:m\\:ss}";
        PlaybackProgress.Value = duration.TotalSeconds > 0 ? Math.Clamp(position.TotalSeconds / duration.TotalSeconds, 0, 1) : 0;
    }

    private void Emotion_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EmotionOption option }) Answer(option);
    }
    internal void Answer(EmotionOption option)
    {
        if (!ready || failed || Model.Session.Solved || dialog is not null || !PracticePage.IsVisible) return;
        var correct = Model.Session.Answer(option.Key);
        Profile.Record(Model.Session.Current!, option.Key);
        ProfilePage.Refresh();
        UpdateProfileStatus();
        option.Mark(correct);
        feedbackKey = correct ? "Correct" : "Wrong";
        feedbackEmotion = option.Key;
        NextButton.IsEnabled = correct;
        UpdateFeedback();
        if (correct) NextButton.Focus();
    }

    private void Next_Click(object sender, RoutedEventArgs e) => Next();
    internal void Next()
    {
        if (dialog is null && Model.Session.Next(failed)) LoadCurrent();
    }
    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        speed = speed switch { 1 => 1.5, 1.5 => 2, 2 => 0.5, 0.5 => 0.25, _ => 1 };
        Player.SpeedRatio = speed;
        SpeedButton.Content = speed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";
    }

    private void UpdateTexts()
    {
        PlayLabel.Text = T(playing ? "Pause" : watched ? "Replay" : paused ? "Continue" : "Play");
        PlayGlyph.SetResourceReference(System.Windows.Shapes.Path.DataProperty,
            playing ? "PauseIcon" : watched ? "ReplayIcon" : "PlayIcon");
        PlaceholderTitle.Text = T(failed ? "MediaError" : Model.Session.Current is null ? "Empty" : "Loading");
        PlaceholderBody.Text = failed ? T("MediaErrorBody") : Model.Session.Current is null ? T("EmptyBody") : "";
        ChooseFolderButton.Visibility = Model.Session.Current is null ? Visibility.Visible : Visibility.Collapsed;
        NextLabel.Text = T(failed ? "Skip" : "Next");
        UpdateFeedback();
    }
    private void UpdateFeedback()
    {
        var state = failed ? "Unavailable" : feedbackKey ?? (ready ? "Hint" : "Waiting");
        var message = T(state + "Body");
        var label = Model.Emotions.FirstOrDefault(o => o.Key == feedbackEmotion)?.Label.ToLowerInvariant();
        FeedbackTitle.Text = T(state);
        FeedbackBody.Text = label is null ? message : string.Format(message, label);
        var (fill, border, iconColor, glyph) = state switch
        {
            "Correct" => ("CorrectFill", "CorrectLine", "CorrectInk", "\uE73E"),
            "Wrong" => ("WrongFill", "WrongLine", "WrongInk", "\uE7BA"),
            _ => ("Chrome", "Line", "Muted", "\uE946")
        };
        FeedbackBox.SetResourceReference(Border.BackgroundProperty, fill);
        FeedbackBox.SetResourceReference(Border.BorderBrushProperty, border);
        FeedbackGlyph.SetResourceReference(TextBlock.ForegroundProperty, iconColor);
        FeedbackGlyph.Text = glyph;
    }

    internal void SwitchLanguage()
    {
        Model.Preferences.English = !Model.English;
        Model.Translate(); UpdateTexts();
        CreatorPage.Refresh();
        SettingsPage.Translate();
        ProfilePage.Refresh();
        if (!verification && !Model.Preferences.Save()) ShowMessage(T("Language"), T("SaveError"));
    }
    private void Language_Click(object sender, RoutedEventArgs e) => SwitchLanguage();

    private void ChooseFolder_Click(object sender, RoutedEventArgs e) => ChooseFolder();
    private void ChooseFolder()
    {
        var picker = new OpenFolderDialog { Title = T("ChangeFolder"), InitialDirectory = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            // Validate before switching, so an accidental empty selection doesn't discard the current exercise.
            var candidate = new TrainingSession();
            if (!candidate.Load(picker.FolderName)) { ShowMessage(T("Library"), T("FolderEmpty")); return; }
            Model.Session.UseCatalog(candidate);
            folder = picker.FolderName;
            Model.Preferences.VideoFolder = folder;
            SettingsPage.UpdateTrainingPath();
            CloseDialog(); RefreshCatalog();
            if (!verification && !Model.Preferences.Save()) ShowMessage(T("Library"), T("SaveError"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowMessage(T("FolderError"), ex.Message); }
    }

    private void Practice_Click(object sender, RoutedEventArgs e) => ShowPage(PracticePage);
    private void Creator_Click(object sender, RoutedEventArgs e) => ShowCreator();
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();
    private void Profile_Click(object sender, RoutedEventArgs e) => ShowProfile();

    internal void ShowProfile()
    {
        Profile.Refresh();
        ProfilePage.Refresh();
        UpdateProfileStatus();
        ShowPage(ProfilePage);
    }

    private void UpdateProfileStatus()
    {
        ProfileSaveStatus.Visibility = Profile.Error is null ? Visibility.Collapsed : Visibility.Visible;
        ProfileSaveStatus.ToolTip = Profile.Error;
    }

    internal void ShowCreator()
    {
        ShowPage(CreatorPage);
        CreatorPage.Refresh();
    }

    internal void ShowSettings()
    {
        SettingsPage.Activate();
        ShowPage(SettingsPage);
    }

    internal void ShowPractice() => ShowPage(PracticePage);

    private void ShowPage(FrameworkElement page)
    {
        if (playing && page != PracticePage) TogglePlayback();
        foreach (var (view, button) in new (FrameworkElement, Button)[]
                 { (PracticePage, PracticeNav), (CreatorPage, CreatorNav), (SettingsPage, SettingsNav), (ProfilePage, ProfileNav) })
        {
            view.Visibility = view == page ? Visibility.Visible : Visibility.Collapsed;
            button.SetResourceReference(StyleProperty, view == page ? "NavSelected" : "Nav");
        }
        if (page == PracticePage && reloadPractice) LoadCurrent();
    }

    private void ApplySettings(Preferences draft)
    {
        var newFolder = draft.EffectiveVideoFolder;
        TrainingSession? catalog = null;
        if (!SameFolder(folder, newFolder))
        {
            catalog = new TrainingSession();
            catalog.Load(newFolder);
        }
        if (!verification)
        {
            Profile.Refresh();
            if (!SameFolder(Model.Preferences.EffectiveProfileFolder, draft.EffectiveProfileFolder))
                new ProfileStore(draft.EffectiveProfileFolder).Merge(Profile.Data.Attempts);
            draft.SaveOrThrow();
            Profile.UseFolder(draft.EffectiveProfileFolder);
        }
        Model.ApplyPreferences(draft);
        CreatorPage.Refresh();
        ProfilePage.Refresh();
        UpdateProfileStatus();
        if (catalog is null) return;
        folder = newFolder;
        Model.Session.UseCatalog(catalog);
        RefreshCatalog();
    }

    private void IncludeCreatedClips(string output, IReadOnlyList<string> clips)
    {
        if (!SameFolder(folder, output)) return;
        var wasEmpty = Model.Session.Current is null;
        Model.Session.AddClips(output, clips);
        if (wasEmpty) RefreshCatalog();
        else Model.Refresh();
    }

    private void RefreshCatalog()
    {
        Model.Refresh();
        if (PracticePage.IsVisible) LoadCurrent();
        else reloadPractice = true;
    }

    private static bool SameFolder(string? left, string right) => left is not null &&
        string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    private void Library_Click(object sender, RoutedEventArgs e) => ShowLibrary();
    internal void ShowLibrary()
    {
        OpenDialog("library", T("LocalCollection"), T("ChangeFolder"));
        AddHeading(T("LibraryTitle"), T("LibraryBody"));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new(-3, 15, -3, 12) };
        foreach (var emotion in Model.Emotions)
        {
            var content = new DockPanel();
            var count = new TextBlock
            {
                Text = Model.Session.Clips.Count(c => c.Emotion == emotion.Key).ToString(),
                FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrush("Accent")
            };
            DockPanel.SetDock(count, Dock.Right);
            content.Children.Add(count);
            content.Children.Add(new TextBlock { Text = emotion.Label, FontSize = 13 });
            grid.Children.Add(new Border
            {
                Child = content, Background = ThemeBrush("SurfaceRaised"), BorderBrush = ThemeBrush("Line"),
                BorderThickness = new(1), CornerRadius = new(8), Padding = new(12, 9, 12, 9), Margin = new(3)
            });
        }
        DialogContent.Children.Add(grid);
        AddText(T("Folder"), 11, true);
        AddText(folder ?? T("NoFolder"), 12);
    }
    private void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();
    internal void ShowHelp()
    {
        OpenDialog("help", T("Help"), T("Close"));
        AddHeading(T("HelpTitle"), "");
        for (var i = 1; i <= 3; i++)
        {
            AddText(T("Step" + i), 15, true, 18);
            AddText(T("Step" + i + "Body"), 13, top: 4);
        }
        AddText($"1–8  {T("KeyEmotion")}   ·   {T("KeySpace")}  {T("KeyReplay")}   ·   Enter  {T("KeyNext")}", 12, top: 18);
    }
    private void ShowSupport()
    {
        OpenDialog("support", T("Support"), T("Close"));
        AddHeading(T("SupportTitle"), T("SupportBody"));
        AddText("Pix / PicPay", 13, true, 24); AddSelectable("dimasperreira595@gmail.com");
        AddText("PayPal", 13, true, 20); AddSelectable("dimasperreira595paypal@gmail.com");
    }
    private void ShowMessage(string title, string body)
    {
        OpenDialog("message", "MICROEXPRESSIONS", T("Close")); AddHeading(title, body);
    }
    private void OpenDialog(string kind, string eyebrow, string action)
    {
        if (dialog is null) priorFocus = Keyboard.FocusedElement;
        if (playing) TogglePlayback();
        dialog = kind; DialogContent.Children.Clear(); DialogEyebrow.Text = eyebrow; DialogAction.Content = action;
        DialogAction.IsEnabled = true;
        DialogLayer.Visibility = Visibility.Visible;
        // Disable the underlying interface for both pointer and keyboard interaction.
        for (var i = 0; i < Root.Children.Count - 1; i++) Root.Children[i].IsEnabled = false;
        DialogClose.Focus();
    }
    internal void CloseDialog()
    {
        if (movingVideo) return;
        dialog = null; DialogLayer.Visibility = Visibility.Collapsed;
        for (var i = 0; i < Root.Children.Count - 1; i++) Root.Children[i].IsEnabled = true;
        if (priorFocus is not null) Keyboard.Focus(priorFocus);
    }
    private void DialogClose_Click(object sender, RoutedEventArgs e) => CloseDialog();
    private async void DialogAction_Click(object sender, RoutedEventArgs e)
    {
        switch (dialog)
        {
            case "library": ChooseFolder(); break;
            case "move-video": await MoveVideoAsync(); break;
            default: CloseDialog(); break;
        }
    }

    private bool CanMoveVideo => Model.Preferences.DeveloperMode && Model.Session.Current is not null && folder is not null;

    private void VideoStage_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = !CanMoveVideo || dialog is not null;
        MoveVideoMenuItem.Header = T("MoveVideo");
        MoveVideoMenuItem.IsEnabled = !CreatorPage.IsRunning;
    }

    private void MoveVideo_Click(object sender, RoutedEventArgs e)
    {
        if (!CanMoveVideo || CreatorPage.IsRunning || dialog is not null || Model.Session.Current is not { } clip) return;
        moveDestination = null;
        OpenDialog("move-video", T("MoveVideo"), "OK");
        DialogAction.IsEnabled = false;
        AddHeading(Path.GetFileName(clip.Path), "");
        var current = Model.Emotions.First(emotion => emotion.Key == clip.Emotion);
        AddText($"{T("MoveVideoFrom")}  ·  {current.Label}", 13);
        AddText(T("MoveVideoTo"), 14, true, 16);
        var options = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 7, 0, 0) };
        foreach (var emotion in Model.Emotions.Where(emotion => emotion != current))
        {
            var option = new RadioButton
            {
                Content = emotion.Label, GroupName = "VideoDestination", Style = (Style)FindResource("EmotionRadio")
            };
            option.Checked += (_, _) =>
            {
                moveDestination = emotion.Key;
                DialogAction.IsEnabled = true;
            };
            options.Children.Add(option);
        }
        DialogContent.Children.Add(options);
    }

    private async Task MoveVideoAsync()
    {
        if (movingVideo || !CanMoveVideo || CreatorPage.IsRunning || folder is not { } library ||
            Model.Session.Current is not { } clip || moveDestination is not { } destination) return;

        movingVideo = true;
        DialogClose.IsEnabled = DialogAction.IsEnabled = DialogContent.IsEnabled = false;
        Exception? moveError = null;
        try
        {
            timer.Stop();
            loadTimeout.Stop();
            Player.Stop();
            Player.Close();
            Player.Source = null;
            var moves = await Task.Run(() => VideoOrganizer.Move(library, clip, destination));
            Model.Session.ApplyVideoMoves(moves);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            moveError = error;
        }
        finally
        {
            movingVideo = false;
            DialogClose.IsEnabled = DialogAction.IsEnabled = DialogContent.IsEnabled = true;
        }

        CloseDialog();
        LoadCurrent();
        if (moveError is not null) ShowMessage(T("MoveVideoError"), moveError.Message);
    }
    private void AddHeading(string heading, string body) { AddText(heading, 26, true, 0); if (body.Length > 0) AddText(body, 13); }
    private void AddText(string text, double size, bool bold = false, double top = 8) => DialogContent.Children.Add(new TextBlock
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = ThemeBrush(bold ? "Ink" : "Muted"), TextWrapping = TextWrapping.Wrap, Margin = new(0, top, 0, 0)
    });
    private void AddSelectable(string text) => DialogContent.Children.Add(new TextBox
    {
        Text = text, IsReadOnly = true, BorderThickness = new(1), BorderBrush = ThemeBrush("Line"), Background = ThemeBrush("SurfaceRaised"),
        Foreground = ThemeBrush("Accent"), Padding = new(10), Margin = new(0, 8, 0, 0), FontSize = 13
    });

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (dialog is not null) { if (e.Key == Key.Escape) { CloseDialog(); e.Handled = true; } return; }
        if (!PracticePage.IsVisible) return;
        if (Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat) return;
        var digit = e.Key >= Key.D1 && e.Key <= Key.D8 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad8 ? e.Key - Key.NumPad1 : -1;
        if (digit >= 0) { Answer(Model.Emotions[digit]); e.Handled = true; }
        else if (e.Key == Key.Space) { TogglePlayback(true); e.Handled = true; }
        else if (e.Key == Key.Enter && NextButton.IsEnabled && Keyboard.FocusedElement is not Button) { Next(); e.Handled = true; }
    }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void VideoStage_SizeChanged(object sender, SizeChangedEventArgs e)
        => VideoStage.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (movingVideo)
        {
            e.Cancel = true;
            return;
        }
        if (!CreatorPage.IsRunning) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        await CreatorPage.StopAsync();
        Close();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        timer.Stop(); loadTimeout.Stop(); Player.Close();
        Profile.Refresh();
    }
}
