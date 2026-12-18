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
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed class TimelineWindow : Window
{
    private readonly BookSession _session;
    private readonly Canvas _chartCanvas;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _summaryText;
    private List<TimelineEntry> _entries = [];

    public TimelineWindow(BookSession session)
    {
        _session = session;
        WindowHelper.ConfigureWindow(this, $"Zeitleiste – {session.Book.Manifest.Title}", 940, 680);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(250) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border
        {
            Padding = new Thickness(18, 12, 18, 12),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        var hStack = new StackPanel { Spacing = 2 };
        hStack.Children.Add(new TextBlock { Text = "Zeitleiste – Erzählzeit vs. Lesereihenfolge", FontSize = 18, FontWeight = FontWeights.SemiBold });
        _summaryText = new TextBlock { FontSize = 12.5, Opacity = 0.7 };
        hStack.Children.Add(_summaryText);
        header.Child = hStack;
        root.Children.Add(header);

        var chartBorder = new Border
        {
            Margin = new Thickness(16, 12, 16, 8),
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1)
        };
        _chartCanvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        _chartCanvas.SizeChanged += (_, _) => DrawChart();
        chartBorder.Child = _chartCanvas;
        Grid.SetRow(chartBorder, 1);
        root.Children.Add(chartBorder);

        _listPanel = new StackPanel { Padding = new Thickness(16, 4, 16, 20), Spacing = 6 };
        var scroll = new ScrollViewer { Content = _listPanel };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        Content = root;

        _session.StructureChanged += OnRefresh;
        Closed += (_, _) => _session.StructureChanged -= OnRefresh;

        Reload();
    }

    private void OnRefresh() => DispatcherQueue.TryEnqueue(Reload);

    private void Reload()
    {
        _entries = _session.Book.Timeline();
        var dated = _entries.Count(e => e.Time is not null);
        var flashbacks = _entries.Count(e => e.IsFlashback);
        _summaryText.Text = $"{dated} von {_entries.Count} Szenen datiert · {flashbacks} Rückblende(n) (orange Rauten) · Klicke eine Szene zum Öffnen";

        DrawChart();
        RebuildList();
    }

    private void DrawChart()
    {
        _chartCanvas.Children.Clear();
        var w = _chartCanvas.ActualWidth;
        var h = _chartCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        var dated = _entries.Where(e => e.Time is not null).ToList();
        if (dated.Count == 0)
        {
            var msg = new TextBlock
            {
                Text = "Gib Szenen im Inspektor ein „Datum“-Faktum (z. B. 14.7.1998 oder Sommer 1978), um den Zeitverlauf zu sehen.",
                Opacity = 0.65,
                FontSize = 13
            };
            Canvas.SetLeft(msg, 16);
            Canvas.SetTop(msg, h / 2 - 10);
            _chartCanvas.Children.Add(msg);
            return;
        }

        const double padL = 62, padR = 20, padT = 18, padB = 26;
        var plotW = w - padL - padR;
        var plotH = h - padT - padB;

        var minYear = dated.Min(e => e.Time!.DecimalYear);
        var maxYear = dated.Max(e => e.Time!.DecimalYear);
        if (Math.Abs(maxYear - minYear) < 0.001) { minYear -= 0.5; maxYear += 0.5; }

        double MapX(int pos) => padL + (_entries.Count <= 1 ? plotW / 2 : (pos - 1.0) / (_entries.Count - 1.0) * plotW);
        double MapY(double decYear) => padT + (1.0 - (decYear - minYear) / (maxYear - minYear)) * plotH;

        // Horizontal reference lines (top = newest, bottom = oldest)
        var gridBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        for (var i = 0; i <= 2; i++)
        {
            var y = padT + i * plotH / 2.0;
            var yr = maxYear - i * (maxYear - minYear) / 2.0;
            _chartCanvas.Children.Add(new Line { X1 = padL, Y1 = y, X2 = w - padR, Y2 = y, Stroke = gridBrush, StrokeThickness = 1 });
            var lbl = new TextBlock { Text = $"{Math.Round(yr)}", FontSize = 11, Opacity = 0.65 };
            Canvas.SetLeft(lbl, 6);
            Canvas.SetTop(lbl, y - 8);
            _chartCanvas.Children.Add(lbl);
        }

        // Polyline connecting dated scenes in reading order
        var poly = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromArgb(255, 154, 91, 42)),
            StrokeThickness = 2.0
        };
        foreach (var item in dated)
            poly.Points.Add(new Point(MapX(item.Position), MapY(item.Time!.DecimalYear)));
        _chartCanvas.Children.Add(poly);

        // Points (circles for chronological, orange diamonds for flashbacks)
        var normalBrush = new SolidColorBrush(Color.FromArgb(255, 167, 14, 14));
        var flashBrush = new SolidColorBrush(Color.FromArgb(255, 234, 88, 12));

        foreach (var item in dated)
        {
            var e = item;
            var cx = MapX(e.Position);
            var cy = MapY(e.Time!.DecimalYear);

            FrameworkElement marker;
            if (e.IsFlashback)
            {
                var diamond = new Polygon
                {
                    Fill = flashBrush,
                    Points = [new Point(0, -7), new Point(7, 0), new Point(0, 7), new Point(-7, 0)]
                };
                Canvas.SetLeft(diamond, cx);
                Canvas.SetTop(diamond, cy);
                marker = diamond;
            }
            else
            {
                var dot = new Ellipse { Width = 10, Height = 10, Fill = normalBrush };
                Canvas.SetLeft(dot, cx - 5);
                Canvas.SetTop(dot, cy - 5);
                marker = dot;
            }

            ToolTipService.SetToolTip(marker, $"#{e.Position} {e.Title}\n{e.TimeText}" + (e.IsFlashback ? "\n(Rückblende)" : ""));
            marker.Tapped += async (_, _) =>
            {
                await _session.SelectSceneAsync(e.SceneId);
                App.MainWindowInstance?.Activate();
            };
            _chartCanvas.Children.Add(marker);
        }
    }

    private void RebuildList()
    {
        _listPanel.Children.Clear();
        foreach (var entry in _entries)
        {
            var e = entry;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock { Text = $"#{e.Position}", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });

            var timeBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(e.TimeText) ? "– ohne Datum –" : e.TimeText,
                FontSize = 12.5,
                FontWeight = e.Time is not null ? FontWeights.SemiBold : FontWeights.Normal,
                Opacity = e.Time is not null ? 1.0 : 0.45,
                Foreground = e.IsFlashback ? new SolidColorBrush(Color.FromArgb(255, 234, 88, 12)) : null,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeBlock, 1);
            row.Children.Add(timeBlock);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = e.Title, FontSize = 13, FontWeight = FontWeights.SemiBold });
            var sub = e.ChapterTitle + (string.IsNullOrEmpty(e.Place) ? "" : $" · {e.Place}");
            titleStack.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Opacity = 0.68 });
            Grid.SetColumn(titleStack, 2);
            row.Children.Add(titleStack);

            if (e.IsFlashback)
            {
                var badge = new Border
                {
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(35, 234, 88, 12)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "Rückblende", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(255, 234, 88, 12)) }
                };
                Grid.SetColumn(badge, 3);
                row.Children.Add(badge);
            }

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
                Content = row
            };
            btn.Click += async (_, _) =>
            {
                await _session.SelectSceneAsync(e.SceneId);
                App.MainWindowInstance?.Activate();
            };
            _listPanel.Children.Add(btn);
        }
    }
}
