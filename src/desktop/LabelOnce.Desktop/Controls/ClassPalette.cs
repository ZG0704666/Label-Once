using System.Windows.Media;

namespace LabelOnce.Desktop.Controls;

/// <summary>Shared per-class colors used by the category list, object list and canvas.</summary>
public static class ClassPalette
{
    static readonly Color[] Colors =
    [
        Color.FromRgb(0x4D,0xA3,0xFF),
        Color.FromRgb(0xFF,0x8A,0x4C),
        Color.FromRgb(0x38,0xC1,0x72),
        Color.FromRgb(0xF6,0xC3,0x43),
        Color.FromRgb(0xC0,0x84,0xFC),
        Color.FromRgb(0xF4,0x72,0xB6),
        Color.FromRgb(0x2D,0xD4,0xBF),
        Color.FromRgb(0xFB,0x71,0x85),
        Color.FromRgb(0xA3,0xE6,0x35),
        Color.FromRgb(0x60,0xA5,0xFA),
        Color.FromRgb(0xF5,0x9E,0x0B),
        Color.FromRgb(0x94,0xA3,0xB8)
    ];

    static readonly SolidColorBrush[] Brushes = Colors.Select(Frozen).ToArray();
    static readonly Dictionary<(int, byte), SolidColorBrush> Fills = [];

    static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static Color ColorAt(int classId) => Colors[Math.Abs(classId) % Colors.Length];

    public static Brush Brush(int classId) => Brushes[Math.Abs(classId) % Brushes.Length];

    public static Brush Fill(int classId, byte alpha = 48)
    {
        int index = Math.Abs(classId) % Colors.Length;
        if (!Fills.TryGetValue((index, alpha), out var brush))
        {
            var color = Colors[index];
            brush = Frozen(Color.FromArgb(alpha, color.R, color.G, color.B));
            Fills[(index, alpha)] = brush;
        }
        return brush;
    }
}
