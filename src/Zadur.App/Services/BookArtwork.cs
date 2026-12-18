using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Zadur.App.Services;

/// <summary>
/// Zadur's brand palette & deterministic 6-paper title-page palette (ported from ZadurArtwork.swift & Bookshelf.swift).
/// </summary>
public static class BookArtwork
{
    public static readonly Color PaperTop = Color.FromArgb(255, 252, 242, 229);     // #FCF2E5
    public static readonly Color PaperBottom = Color.FromArgb(255, 244, 225, 201);  // #F4E1C9
    public static readonly Color Ink = Color.FromArgb(255, 32, 27, 22);             // #201B16
    public static readonly Color MutedInk = Color.FromArgb(255, 107, 99, 89);       // #6B6359
    public static readonly Color OxbloodCursor = Color.FromArgb(255, 167, 14, 14);  // #A70E0E

    private static readonly (Color Top, Color Bottom)[] TitlePagePalettes =
    [
        (Color.FromArgb(255, 252, 242, 229), Color.FromArgb(255, 244, 225, 201)), // Zadur Cream
        (Color.FromArgb(255, 237, 241, 231), Color.FromArgb(255, 215, 223, 203)), // Sage
        (Color.FromArgb(255, 234, 239, 243), Color.FromArgb(255, 207, 217, 227)), // Blue-Grey
        (Color.FromArgb(255, 249, 237, 233), Color.FromArgb(255, 234, 211, 203)), // Clay
        (Color.FromArgb(255, 239, 237, 244), Color.FromArgb(255, 218, 214, 228)), // Lavender
        (Color.FromArgb(255, 251, 242, 221), Color.FromArgb(255, 237, 219, 178)), // Ochre
    ];

    public static (Color Top, Color Bottom) PaletteForTitle(string title)
    {
        // Deterministic FNV-1a 32-bit hash matching Bookshelf.swift
        uint hash = 2166136261u;
        foreach (var ch in title)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return TitlePagePalettes[hash % (uint)TitlePagePalettes.Length];
    }

    public static LinearGradientBrush CreatePaperBrush(string title)
    {
        var (top, bottom) = PaletteForTitle(title);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = top, Offset = 0.0 },
                new GradientStop { Color = bottom, Offset = 1.0 }
            }
        };
    }
}
