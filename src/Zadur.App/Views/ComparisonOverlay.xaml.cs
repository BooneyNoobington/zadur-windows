using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;
using Zadur.App.ViewModels;
using Zadur.Core.Git;
using Zadur.Core.Model;

namespace Zadur.App.Views;

public sealed partial class ComparisonOverlay : UserControl
{
    private BookSession? _session;

    public ComparisonOverlay()
    {
        InitializeComponent();
    }

    public void Show(BookSession session, SceneVersion version, string oldText, string currentText)
    {
        _session = session;
        var kind = version.IsSnapshot ? "Schnappschuss" : "Version";
        var date = version.Commit.Date.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        HeaderTitle.Text = $"Vergleich mit {kind} vom {date} – {version.Commit.Subject}";

        var segs = WordDiff.Diff(oldText, currentText);
        var summary = WordDiff.Summarize(segs);
        HeaderSummary.Text = $"+{summary.InsertedWords} Wörter neu (grün) · −{summary.RemovedWords} Wörter entfernt (rot durchgestrichen)";

        DiffTextBlock.Blocks.Clear();
        var para = new Paragraph();
        var insertBrush = new SolidColorBrush(Color.FromArgb(255, 21, 128, 61));
        var deleteBrush = new SolidColorBrush(Color.FromArgb(255, 185, 28, 28));

        foreach (var seg in segs)
        {
            var run = new Run { Text = seg.Text };
            switch (seg.Kind)
            {
                case WordDiff.SegmentKind.Inserted:
                    run.Foreground = insertBrush;
                    run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    break;
                case WordDiff.SegmentKind.Removed:
                    run.Foreground = deleteBrush;
                    run.TextDecorations = TextDecorations.Strikethrough;
                    break;
            }
            para.Inlines.Add(run);
        }

        DiffTextBlock.Blocks.Add(para);
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_session is not null)
            await _session.RestoreComparedVersionAsync();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        _session?.CloseComparison();
}
