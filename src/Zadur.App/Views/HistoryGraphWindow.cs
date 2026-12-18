using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Git;

namespace Zadur.App.Views;

public sealed class HistoryGraphWindow : Window
{
    private readonly BookSession _session;
    private readonly Func<string, Task> _exportProof;
    private readonly StackPanel _rowsPanel;
    private readonly TextBlock _summaryText;

    private static readonly Color[] LaneColors =
    [
        Color.FromArgb(255, 167, 14, 14),   // Lane 0: Zadur Oxblood (Main)
        Color.FromArgb(255, 124, 58, 237),  // Lane 1: Violet (Experiment)
        Color.FromArgb(255, 15, 118, 110),  // Lane 2: Teal
        Color.FromArgb(255, 180, 83, 9),    // Lane 3: Amber
        Color.FromArgb(255, 29, 78, 216),   // Lane 4: Cobalt
        Color.FromArgb(255, 190, 24, 93),   // Lane 5: Rose
    ];

    public HistoryGraphWindow(BookSession session, Func<string, Task> exportProof)
    {
        _session = session;
        _exportProof = exportProof;
        WindowHelper.ConfigureWindow(this, $"Verlauf – {session.Book.Manifest.Title}", 920, 680);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            Padding = new Thickness(18, 12, 18, 12),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var hGrid = new Grid();
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var hStack = new StackPanel { Spacing = 2 };
        hStack.Children.Add(new TextBlock { Text = "Grafischer Verlauf", FontSize = 18, FontWeight = FontWeights.SemiBold });
        _summaryText = new TextBlock { FontSize = 12.5, Opacity = 0.7, Text = "Lade Verlauf …" };
        hStack.Children.Add(_summaryText);

        var refreshBtn = new Button { Content = "Aktualisieren", VerticalAlignment = VerticalAlignment.Center };
        refreshBtn.Click += async (_, _) => await LoadAsync();
        Grid.SetColumn(refreshBtn, 1);

        hGrid.Children.Add(hStack);
        hGrid.Children.Add(refreshBtn);
        header.Child = hGrid;
        root.Children.Add(header);

        _rowsPanel = new StackPanel { Padding = new Thickness(12, 8, 18, 20), Spacing = 0 };
        var scroll = new ScrollViewer { Content = _rowsPanel };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        Content = root;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _rowsPanel.Children.Clear();
        var rows = await _session.Book.HistoryGraphAsync(limit: 400);
        var sigs = await _session.Book.SignaturesOfAsync(rows.Select(r => r.Commit.Hash).ToList());
        var stamps = await _session.Book.Stamps.AllAsync();

        _summaryText.Text = $"{rows.Count} Versionen · Hauptfassung in Ochsenblutrot, Experimente in eigenen Spuren";
        var maxLane = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(r => Math.Max(r.Lane, Math.Max(r.Passing.DefaultIfEmpty(0).Max(), Math.Max(r.Incoming.DefaultIfEmpty(0).Max(), r.Outgoing.DefaultIfEmpty(0).Max())))) + 1);
        const double laneStep = 22.0;
        const double rowHeight = 56.0;
        var canvasWidth = Math.Max(44.0, maxLane * laneStep + 18.0);

        foreach (var row in rows)
        {
            var r = row;
            var grid = new Grid { MinHeight = rowHeight };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(canvasWidth) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Lane graph canvas
            var canvas = new Canvas { Width = canvasWidth, Height = rowHeight };
            double X(int lane) => 14.0 + lane * laneStep;
            var midY = rowHeight / 2.0;

            // Passing vertical lines
            foreach (var pLane in r.Passing)
            {
                canvas.Children.Add(new Line
                {
                    X1 = X(pLane), Y1 = 0,
                    X2 = X(pLane), Y2 = rowHeight,
                    Stroke = BrushForLane(pLane),
                    StrokeThickness = 2.2
                });
            }

            // Incoming Bezier curves from top -> node
            foreach (var inLane in r.Incoming)
                canvas.Children.Add(CreateCurve(X(inLane), 0, X(r.Lane), midY, BrushForLane(inLane)));

            // Outgoing Bezier curves from node -> bottom
            foreach (var outLane in r.Outgoing)
                canvas.Children.Add(CreateCurve(X(r.Lane), midY, X(outLane), rowHeight, BrushForLane(outLane)));

            // Commit node dot (hollow for merge commits)
            var nodeColor = r.IsMain ? LaneColors[0] : LaneColors[Math.Max(1, r.Lane % LaneColors.Length)];
            var dot = new Ellipse
            {
                Width = r.IsMerge ? 12 : 10,
                Height = r.IsMerge ? 12 : 10,
                Fill = r.IsMerge
                    ? (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"]
                    : new SolidColorBrush(nodeColor),
                Stroke = new SolidColorBrush(nodeColor),
                StrokeThickness = r.IsMerge ? 2.6 : 1.0
            };
            Canvas.SetLeft(dot, X(r.Lane) - dot.Width / 2.0);
            Canvas.SetTop(dot, midY - dot.Height / 2.0);
            canvas.Children.Add(dot);

            grid.Children.Add(canvas);

            // Commit details
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Padding = new Thickness(6, 4, 8, 4) };
            var topLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            topLine.Children.Add(new TextBlock
            {
                Text = r.Commit.Subject,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            foreach (var b in r.Branches)
                topLine.Children.Add(Pill(b, b == "Hauptfassung" ? LaneColors[0] : LaneColors[1]));
            foreach (var ms in r.Milestones)
                topLine.Children.Add(Pill(ms.IsExport ? $"Export: {ms.Name}" : ms.Name, Color.FromArgb(255, 154, 91, 42)));

            info.Children.Add(topLine);

            var subParts = new List<string> { r.Commit.Date.ToLocalTime().ToString("dd.MM.yyyy HH:mm") };
            if (r.Commit.Trailers.TryGetValue("Words", out var wStr))
                subParts.Add($"{wStr} Wörter");
            if (sigs.TryGetValue(r.Commit.Hash, out var sig) && sig.State == Core.Crypto.SignatureState.Good)
                subParts.Add($"✓ Signiert{(string.IsNullOrEmpty(sig.Signer) ? "" : $" ({sig.Signer})")}");
            if (stamps.TryGetValue(r.Commit.Hash, out var st) && st.Count > 0)
                subParts.Add($"⏱ {st.Count} Zeitstempel");
            if (!string.IsNullOrWhiteSpace(r.Commit.Note))
                subParts.Add($"„{r.Commit.Note}“");

            info.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", subParts),
                FontSize = 11.5,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            // Proof / Note menu button
            var moreBtn = new Button
            {
                Content = "⋯",
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 3, 8, 3),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0)
            };
            var menu = new MenuFlyout();
            var noteItem = new MenuFlyoutItem { Text = "Notiz hinzufügen / bearbeiten …" };
            noteItem.Click += async (_, _) =>
            {
                var txt = await WindowHelper.PromptTextAsync(Content.XamlRoot, "Notiz zur Version", "Notiz:", r.Commit.Note ?? "");
                if (txt is not null)
                {
                    await _session.AddNoteToVersionAsync(r.Commit.Hash, txt);
                    await LoadAsync();
                }
            };
            var stampItem = new MenuFlyoutItem { Text = "Zeitstempel jetzt holen" };
            stampItem.Click += async (_, _) =>
            {
                await _session.Book.Stamps.QueueVersionAsync(r.Commit.Hash, daily: false);
                await _session.ProcessStampsAsync(silent: false);
                await LoadAsync();
            };
            var proofItem = new MenuFlyoutItem { Text = "Nachweis exportieren …" };
            proofItem.Click += async (_, _) => await _exportProof(r.Commit.Hash);
            menu.Items.Add(noteItem);
            menu.Items.Add(stampItem);
            menu.Items.Add(proofItem);
            moreBtn.Flyout = menu;
            Grid.SetColumn(moreBtn, 2);
            grid.Children.Add(moreBtn);

            _rowsPanel.Children.Add(grid);
        }
    }

    private static SolidColorBrush BrushForLane(int lane) =>
        new(LaneColors[Math.Abs(lane) % LaneColors.Length]);

    private static Microsoft.UI.Xaml.Shapes.Path CreateCurve(double x1, double y1, double x2, double y2, Brush stroke)
    {
        var midY = (y1 + y2) / 2.0;
        var fig = new PathFigure { StartPoint = new Point(x1, y1), IsClosed = false };
        fig.Segments.Add(new BezierSegment
        {
            Point1 = new Point(x1, midY),
            Point2 = new Point(x2, midY),
            Point3 = new Point(x2, y2)
        });
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geo,
            Stroke = stroke,
            StrokeThickness = 2.2
        };
    }

    private static Border Pill(string text, Color c) => new()
    {
        Padding = new Thickness(6, 1, 6, 1),
        CornerRadius = new CornerRadius(4),
        Background = new SolidColorBrush(Color.FromArgb(32, c.R, c.G, c.B)),
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(c) }
    };
}
