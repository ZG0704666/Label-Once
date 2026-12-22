using System.Windows;
using System.Windows.Controls;

namespace LabelOnce.Desktop.Controls;

/// <summary>Content-sized command rows. Spacing belongs to the container, including wrapped rows.</summary>
public sealed class ActionPanel : Panel
{
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(ActionPanel), new FrameworkPropertyMetadata(8d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        double x = 0, y = 0, row = 0, width = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(available.Width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > available.Width) { width = Math.Max(width, x - Gap); y += row + Gap; x = row = 0; }
            x += size.Width + Gap; row = Math.Max(row, size.Height);
        }
        return new Size(Math.Max(width, Math.Max(0, x - Gap)), y + row);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var row = new List<UIElement>(); double x = 0, y = 0, height = 0;
        void Flush()
        {
            double left = 0;
            foreach (var child in row)
            {
                child.Arrange(new Rect(left, y + (height - child.DesiredSize.Height) / 2, Math.Min(child.DesiredSize.Width, final.Width), child.DesiredSize.Height));
                left += child.DesiredSize.Width + Gap;
            }
            y += height + Gap; row.Clear(); x = height = 0;
        }
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            if (x > 0 && x + child.DesiredSize.Width > final.Width) Flush();
            row.Add(child); x += child.DesiredSize.Width + Gap; height = Math.Max(height, child.DesiredSize.Height);
        }
        Flush(); return final;
    }
}
