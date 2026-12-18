using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Zadur.App.Services;
using Zadur.App.ViewModels;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed class StatsWindow : Window
{
    private readonly BookSession _session;
    private readonly StackPanel _contentPanel;
    private string _range = "30d"; // 30d | 12w | all
    private bool _tableMode;

    public StatsWindow(BookSession session)
    {
        _session = session;
        WindowHelper.ConfigureWindow(this, $"Schreibstatistik – {session.Book.Manifest.Title}", 920, 720);

        _contentPanel = new StackPanel { Padding = new Thickness(24, 18, 24, 28), Spacing = 18 };
        Content = new ScrollViewer { Content = _contentPanel };
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _contentPanel.Children.Clear();
        var stats = await _session.Book.WritingStatsAsync();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var todayWords = stats.WordsToday(_session.LastVersionWords, _session.TotalBookWords, today);
        var weekTotal = stats.Total(today.AddDays(-6), today);
        var streak = stats.Streak(today);
        var dailyGoal = AppViewModel.Shared.Settings.DailyWordGoal;
        var bookGoal = _session.Book.Manifest.Goal;

        // Header
        _contentPanel.Children.Add(new TextBlock
        {
            Text = $"Schreibstatistik – {_session.Book.Manifest.Title}",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold
        });

        // 4 KPI Tiles
        var kpiGrid = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < 4; i++)
            kpiGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var kpis = new[]
        {
            ("Heute", $"{todayWords:N0} Wörter", dailyGoal > 0 ? $"Tagesziel: {Math.Min(100, (int)(todayWords * 100.0 / Math.Max(1, dailyGoal)))}%" : "Kein Tagesziel"),
            ("Letzte 7 Tage", $"{weekTotal.Words:N0} Wörter", $"{weekTotal.WritingDays} Schreibtage · {weekTotal.Minutes} Min."),
            ("Schreibserie", $"{streak} {(streak == 1 ? "Tag" : "Tage")}", streak > 0 ? "Weiter so!" : "Heute starten"),
            ("Gesamtes Buch", $"{_session.TotalBookWords:N0} Wörter", bookGoal is > 0 ? $"Ziel: {Math.Min(100, (int)(_session.TotalBookWords * 100.0 / bookGoal.Value))}% von {bookGoal.Value:N0}" : $"{_session.Book.Manifest.Chapters.Count} Kapitel")
        };

        for (var i = 0; i < 4; i++)
        {
            var (label, big, sub) = kpis[i];
            var card = new Border
            {
                Padding = new Thickness(14, 12, 14, 12),
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 },
                        new TextBlock { Text = big, FontSize = 22, FontWeight = FontWeights.Bold },
                        new TextBlock { Text = sub, FontSize = 11.5, Opacity = 0.72 }
                    }
                }
            };
            Grid.SetColumn(card, i);
            kpiGrid.Children.Add(card);
        }
        _contentPanel.Children.Add(kpiGrid);

        // Goal editors
        var goalRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var dailyBox = new NumberBox
        {
            Header = "Tagesziel (Wörter)",
            Value = dailyGoal,
            Minimum = 0,
            Width = 170
        };
        dailyBox.LostFocus += (_, _) =>
        {
            var v = double.IsNaN(dailyBox.Value) ? 0 : Math.Max(0, (int)dailyBox.Value);
            AppViewModel.Shared.Settings.DailyWordGoal = v;
            AppViewModel.Shared.Settings.Save();
            _ = LoadAsync();
        };

        var bookBox = new NumberBox
        {
            Header = "Buchziel (Wörter)",
            Value = bookGoal ?? double.NaN,
            Minimum = 0,
            PlaceholderText = "Optional",
            Width = 170
        };
        bookBox.LostFocus += (_, _) =>
        {
            int? v = double.IsNaN(bookBox.Value) || bookBox.Value <= 0 ? null : (int)bookBox.Value;
            if (v != _session.Book.Manifest.Goal)
            {
                _session.UpdateManifest(m => m.Goal = v);
                _ = LoadAsync();
            }
        };
        goalRow.Children.Add(dailyBox);
        goalRow.Children.Add(bookBox);
        _contentPanel.Children.Add(goalRow);

        // Range & view switcher
        var ctrlRow = new Grid();
        ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rangeBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var (key, lbl) in new[] { ("30d", "30 Tage"), ("12w", "12 Wochen"), ("all", "Gesamt") })
        {
            var k = key;
            var tb = new ToggleButton { Content = lbl, IsChecked = _range == k, Padding = new Thickness(10, 4, 10, 4) };
            tb.Click += (_, _) => { _range = k; _ = LoadAsync(); };
            rangeBtns.Children.Add(tb);
        }
        ctrlRow.Children.Add(rangeBtns);

        var tableToggle = new ToggleButton { Content = _tableMode ? "Diagramm zeigen" : "Als Tabelle", IsChecked = _tableMode, Padding = new Thickness(10, 4, 10, 4) };
        tableToggle.Click += (_, _) => { _tableMode = !_tableMode; _ = LoadAsync(); };
        Grid.SetColumn(tableToggle, 1);
        ctrlRow.Children.Add(tableToggle);
        _contentPanel.Children.Add(ctrlRow);

        // Daily writing chart or table
        var bars = BuildBars(stats, today);
        if (_tableMode)
        {
            var tbl = new StackPanel { Spacing = 4 };
            foreach (var (label, words) in bars.Where(b => b.Words != 0).Reverse().Take(40))
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = label, FontSize = 12.5 });
                var wt = new TextBlock { Text = $"{words:N0} Wörter", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
                Grid.SetColumn(wt, 1);
                row.Children.Add(wt);
                tbl.Children.Add(row);
            }
            _contentPanel.Children.Add(CardWrap("Geschriebene Wörter", tbl));
        }
        else
        {
            _contentPanel.Children.Add(CardWrap("Schreibverlauf", CreateBarChart(bars, dailyGoal)));
        }

        // Book growth curve
        if (stats.Progress.Count >= 2)
            _contentPanel.Children.Add(CardWrap("Wachstum des Buchs", CreateGrowthChart(stats.Progress)));

        // Chapter completion breakdown
        var chPanel = new StackPanel { Spacing = 8 };
        foreach (var ch in _session.Book.Manifest.Chapters)
        {
            var words = ch.SceneIds.Sum(id => _session.SceneWordCounts.GetValueOrDefault(id));
            var finalCount = 0;
            foreach (var sid in ch.SceneIds)
            {
                try { if (_session.Book.ReadScene(sid).Status == SceneStatus.Done) finalCount++; } catch { }
            }
            var pct = ch.SceneIds.Count == 0 ? 0 : finalCount * 100.0 / ch.SceneIds.Count;

            var row = new StackPanel { Spacing = 3 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(ch.Title) ? "Ohne Titel" : ch.Title, FontSize = 13, FontWeight = FontWeights.SemiBold });
            var meta = new TextBlock { Text = $"{words:N0} Wörter · {finalCount}/{ch.SceneIds.Count} fertig", FontSize = 12, Opacity = 0.7 };
            Grid.SetColumn(meta, 1);
            head.Children.Add(meta);
            row.Children.Add(head);
            row.Children.Add(new ProgressBar { Value = pct, Maximum = 100 });
            chPanel.Children.Add(row);
        }
        _contentPanel.Children.Add(CardWrap("Fortschritt nach Kapiteln", chPanel));
    }

    private List<(string Label, int Words)> BuildBars(WritingStats stats, DateOnly today)
    {
        var byDay = stats.Days.ToDictionary(d => d.Day, d => d.Words);
        if (_range == "30d")
        {
            var res = new List<(string, int)>();
            for (var i = 29; i >= 0; i--)
            {
                var d = today.AddDays(-i);
                res.Add((d.ToString("dd.MM."), byDay.GetValueOrDefault(d)));
            }
            return res;
        }
        if (_range == "12w")
        {
            var res = new List<(string, int)>();
            for (var w = 11; w >= 0; w--)
            {
                var end = today.AddDays(-w * 7);
                var start = end.AddDays(-6);
                var sum = stats.Total(start, end).Words;
                res.Add(($"{start:dd.MM.}", sum));
            }
            return res;
        }
        return stats.Days.OrderBy(d => d.Day).Select(d => (d.Day.ToString("dd.MM.yy"), d.Words)).ToList();
    }

    private static UIElement CreateBarChart(List<(string Label, int Words)> bars, int dailyGoal)
    {
        var canvas = new Canvas { Height = 170 };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear();
            var w = canvas.ActualWidth;
            var h = canvas.ActualHeight;
            if (w < 60 || bars.Count == 0) return;

            var maxVal = Math.Max(100, Math.Max(bars.Max(b => Math.Max(0, b.Words)), dailyGoal));
            var barW = Math.Max(4.0, (w - 20.0) / bars.Count - 3.0);
            var fillBrush = new SolidColorBrush(Color.FromArgb(255, 154, 91, 42));

            if (dailyGoal > 0)
            {
                var gy = h - 22 - (dailyGoal / (double)maxVal) * (h - 32);
                canvas.Children.Add(new Line
                {
                    X1 = 0, Y1 = gy, X2 = w, Y2 = gy,
                    Stroke = new SolidColorBrush(Color.FromArgb(140, 21, 128, 61)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = [4, 3]
                });
            }

            for (var i = 0; i < bars.Count; i++)
            {
                var (lbl, val) = bars[i];
                var bh = Math.Max(val > 0 ? 3.0 : 0.0, Math.Max(0, val) / (double)maxVal * (h - 32));
                var rect = new Rectangle
                {
                    Width = barW,
                    Height = bh,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = fillBrush
                };
                var x = 10 + i * (barW + 3.0);
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, h - 22 - bh);
                ToolTipService.SetToolTip(rect, $"{lbl}: {val:N0} Wörter");
                canvas.Children.Add(rect);
            }
        };
        return canvas;
    }

    private static UIElement CreateGrowthChart(List<StatsPoint> points)
    {
        var canvas = new Canvas { Height = 150 };
        canvas.SizeChanged += (_, _) =>
        {
            canvas.Children.Clear();
            var w = canvas.ActualWidth;
            var h = canvas.ActualHeight;
            if (w < 60 || points.Count < 2) return;

            var minW = points.Min(p => p.Words);
            var maxW = Math.Max(minW + 10, points.Max(p => p.Words));
            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromArgb(255, 167, 14, 14)),
                StrokeThickness = 2.2
            };
            for (var i = 0; i < points.Count; i++)
            {
                var x = 10 + i / (double)(points.Count - 1) * (w - 20);
                var y = h - 14 - (points[i].Words - minW) / (double)(maxW - minW) * (h - 28);
                poly.Points.Add(new Point(x, y));
            }
            canvas.Children.Add(poly);
        };
        return canvas;
    }

    private static Border CardWrap(string title, UIElement child) => new()
    {
        Padding = new Thickness(16, 12, 16, 14),
        CornerRadius = new CornerRadius(8),
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 },
                child
            }
        }
    };
}
