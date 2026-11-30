namespace Unity.Desktop.Controls;

public sealed class AdaptiveGrid : Panel
{
    public double MinimumColumnWidth { get; set; } = 200;
    public double Gap { get; set; } = 14;
    public int MaximumColumns { get; set; } = 3;
    private int columns;
    private double cellWidth;
    private readonly List<double> heights = [];
    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinimumColumnWidth * MaximumColumns : available.Width;
        columns = Math.Clamp((int)((width + Gap) / (MinimumColumnWidth + Gap)), 1, MaximumColumns);
        cellWidth = Math.Max(0, (width - Gap * (columns - 1)) / columns); heights.Clear();
        int i = 0;
        foreach (UIElement child in InternalChildren)
        {
            var row = i++ / columns; if (row == heights.Count) heights.Add(0);
            child.Measure(new Size(cellWidth, double.PositiveInfinity)); heights[row] = Math.Max(heights[row], child.DesiredSize.Height);
        }
        return new Size(width, heights.Sum() + Gap * Math.Max(0, heights.Count - 1));
    }
    protected override Size ArrangeOverride(Size final)
    {
        double y = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var column = i % columns; var row = i / columns; if (i > 0 && column == 0) y += heights[row - 1] + Gap;
            InternalChildren[i].Arrange(new Rect(column * (cellWidth + Gap), y, cellWidth, heights[row]));
        }
        return final;
    }
}
