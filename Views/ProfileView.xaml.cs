using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Microexpressions;

public partial class ProfileView : UserControl
{
    private sealed record EmotionResult(string Label, string Counts, string Rate, double Accuracy);
    private LocalProfile? profile;
    internal PointCollection Scores { get; private set; } = [];

    public ProfileView() => InitializeComponent();

    internal void UseProfile(LocalProfile localProfile) => profile = localProfile;

    internal void Refresh()
    {
        if (profile is null || DataContext is not Workspace model) return;
        var attempts = profile.Data.Attempts;
        var correct = attempts.Count(attempt => attempt.Correct);
        AttemptCount.Text = attempts.Count.ToString("N0", CultureInfo.CurrentCulture);
        CorrectCount.Text = correct.ToString("N0", CultureInfo.CurrentCulture);
        WrongCount.Text = (attempts.Count - correct).ToString("N0", CultureInfo.CurrentCulture);
        Accuracy.Text = attempts.Count == 0 ? "—" : Percent((double)correct / attempts.Count);
        EmptyState.Visibility = attempts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveError.Visibility = profile.Error is null ? Visibility.Collapsed : Visibility.Visible;
        SaveError.Text = model.Copy["ProfileSaveError"];
        SaveError.ToolTip = profile.Error;
        var results = model.Emotions.Select(emotion =>
        {
            var observed = attempts.Where(attempt => attempt.Emotion == emotion.Key).ToArray();
            var hits = observed.Count(attempt => attempt.Correct);
            var rate = observed.Length == 0 ? 0 : (double)hits / observed.Length;
            return new EmotionResult(emotion.Label,
                observed.Length == 0 ? model.Copy["ProfileNoData"] : string.Format(model.Copy["ProfileCounts"], hits, observed.Length - hits),
                observed.Length == 0 ? "—" : Percent(rate), rate);
        }).ToArray();
        EmotionStats.ItemsSource = results;
        DrawChart(results, attempts.Count > 0);
    }

    private void DrawChart(EmotionResult[] results, bool hasData)
    {
        const double radius = 130;
        Radar.Children.Clear();
        for (var ring = 1; ring <= 4; ring++)
        {
            var polygon = new Polygon { Points = Points(radius * ring / 4), StrokeThickness = 1 };
            polygon.SetResourceReference(Shape.StrokeProperty, "Line");
            Radar.Children.Add(polygon);
            var scale = Label((ring * 25).ToString(CultureInfo.InvariantCulture) + "%", 10, "Muted");
            Place(scale, 286, 200 - radius * ring / 4 - 15);
        }
        for (var index = 0; index < results.Length; index++)
        {
            var end = PointAt(index, radius);
            var axis = new Line { X1 = 280, Y1 = 200, X2 = end.X, Y2 = end.Y, StrokeThickness = 1 };
            axis.SetResourceReference(Shape.StrokeProperty, "Line");
            Radar.Children.Add(axis);
            var position = PointAt(index, 174);
            var label = Label(results[index].Label, 13, "Ink");
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Place(label, position.X - label.DesiredSize.Width / 2, position.Y - label.DesiredSize.Height / 2);
        }
        Scores = new PointCollection(results.Select((result, index) => PointAt(index, radius * result.Accuracy)));
        if (!hasData) return;
        var region = new Polygon { Points = Scores, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round };
        region.SetResourceReference(Shape.StrokeProperty, "Accent");
        var fill = new SolidColorBrush(((SolidColorBrush)FindResource("Accent")).Color) { Opacity = 0.16 };
        region.Fill = fill;
        Radar.Children.Add(region);
        var markers = results.Zip(Scores, (result, score) => (Result: result, Score: score))
            .GroupBy(marker => marker.Score, marker => marker.Result).ToArray();
        foreach (var resultsAtPoint in markers)
        {
            const double dotSize = 7;
            const double maxTargetSize = 20;
            var position = resultsAtPoint.Key;
            // Widen the hit area without covering the neighboring markers.
            var gap = markers.Where(marker => marker.Key != position)
                .Select(marker => Math.Max(Math.Abs(marker.Key.X - position.X), Math.Abs(marker.Key.Y - position.Y)))
                .DefaultIfEmpty(maxTargetSize).Min();
            var targetSize = Math.Clamp(gap, dotSize, maxTargetSize);
            var tooltip = new ToolTip
            {
                Content = string.Join(Environment.NewLine, resultsAtPoint.Select(result =>
                    $"{result.Label} · {(result.Rate == "—" ? result.Counts : result.Rate)}")),
                Padding = new Thickness(9, 5, 9, 5),
                BorderThickness = new Thickness(1)
            };
            tooltip.SetResourceReference(BackgroundProperty, "SurfaceRaised");
            tooltip.SetResourceReference(ForegroundProperty, "Ink");
            tooltip.SetResourceReference(BorderBrushProperty, "Line");
            var target = new Grid
            {
                Width = targetSize, Height = targetSize, Background = Brushes.Transparent, ToolTip = tooltip
            };
            ToolTipService.SetInitialShowDelay(target, 0);
            ToolTipService.SetShowDuration(target, int.MaxValue);
            ToolTipService.SetPlacement(target, PlacementMode.Top);
            var point = new Ellipse
            {
                Width = dotSize, Height = dotSize, StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            point.SetResourceReference(Shape.FillProperty, "Accent");
            point.SetResourceReference(Shape.StrokeProperty, "Surface");
            target.Children.Add(point);
            Place(target, position.X - targetSize / 2, position.Y - targetSize / 2);
        }
    }

    private static string Percent(double number) => number.ToString("P0", CultureInfo.CurrentCulture);

    private static Point PointAt(int index, double radius)
    {
        var angle = index * Math.PI / 4 - Math.PI / 2;
        return new Point(280 + Math.Cos(angle) * radius, 200 + Math.Sin(angle) * radius);
    }

    private static PointCollection Points(double radius) => new(Enumerable.Range(0, 8).Select(index => PointAt(index, radius)));

    private static TextBlock Label(string text, double size, string color)
    {
        var label = new TextBlock { Text = text, FontSize = size };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }

    private void Place(UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        Radar.Children.Add(element);
    }
}
