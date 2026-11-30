using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Shell;

namespace Unity.Desktop.Controls;

/// <summary>A stack that wraps horizontal action rows when space is limited.</summary>
public sealed class FlowStack : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(FlowStack), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(FlowStack), new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    protected override Size MeasureOverride(Size available)
    {
        double x = 0, y = 0, line = 0, width = 0; int count = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(available.Width, double.PositiveInfinity)); var s = child.DesiredSize;
            if (Orientation == Orientation.Vertical) { y += (count++ > 0 ? Spacing : 0) + s.Height; width = Math.Max(width, s.Width); }
            else
            {
                if (x > 0 && x + s.Width > available.Width) { y += line + Spacing; x = line = 0; }
                width = Math.Max(width, x + s.Width); x += s.Width + Spacing; line = Math.Max(line, s.Height);
            }
        }
        return new Size(Math.Ceiling(width), Math.Ceiling(Orientation == Orientation.Vertical ? y : y + line));
    }
    protected override Size ArrangeOverride(Size final)
    {
        double x = 0, y = 0, line = 0; int count = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue; var s = child.DesiredSize;
            if (Orientation == Orientation.Vertical) { if (count++ > 0) y += Spacing; child.Arrange(new Rect(0, y, final.Width, s.Height)); y += s.Height; }
            else
            {
                if (x > 0 && x + s.Width > final.Width + 1) { y += line + Spacing; x = line = 0; }
                child.Arrange(new Rect(x, y, Math.Min(s.Width, final.Width), s.Height)); x += s.Width + Spacing; line = Math.Max(line, s.Height);
            }
        }
        return final;
    }
}

public sealed class SpacedGrid : System.Windows.Controls.Grid
{
    public double RowSpacing { get; set; }
    public double ColumnSpacing { get; set; }
    public Thickness Padding { get => Margin; set => Margin = value; }
    private readonly Dictionary<FrameworkElement, Thickness> original = [];
    protected override Size MeasureOverride(Size constraint)
    {
        foreach (var child in Children.OfType<FrameworkElement>())
        {
            if (!original.TryGetValue(child, out var margin)) original[child] = margin = child.Margin;
            var right = GetColumn(child) + GetColumnSpan(child) < ColumnDefinitions.Count ? ColumnSpacing : 0;
            var bottom = GetRow(child) + GetRowSpan(child) < RowDefinitions.Count ? RowSpacing : 0;
            var next = new Thickness(margin.Left, margin.Top, margin.Right + right, margin.Bottom + bottom);
            if (child.Margin != next) child.Margin = next;
        }
        foreach (var removed in original.Keys.Where(c => !Children.Contains(c)).ToArray()) original.Remove(removed);
        return base.MeasureOverride(constraint);
    }
}

public sealed class ActionButton : System.Windows.Controls.Button
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(ActionButton), new PropertyMetadata(new CornerRadius(8)));
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
}
public sealed class EntryBox : System.Windows.Controls.TextBox
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(string), typeof(EntryBox), new PropertyMetadata(""));
    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(nameof(PlaceholderText), typeof(string), typeof(EntryBox), new PropertyMetadata(""));
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(EntryBox), new PropertyMetadata(new CornerRadius(8)));
    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string PlaceholderText { get => (string)GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
}
public sealed class ChoiceBox : System.Windows.Controls.ComboBox
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(string), typeof(ChoiceBox), new PropertyMetadata("", (d, e) => { if (e.NewValue is string { Length: > 0 } label) AutomationProperties.SetName(d, label); }));
    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string PlaceholderText { get; set; } = "Choose a device";
}
public sealed class Switch : CheckBox
{
    public object? OnContent { get; set; }
    public object? OffContent { get; set; }
    public object Header { get => Content; set => Content = value; }
    public bool IsOn { get => IsChecked == true; set => IsChecked = value; }
    public event RoutedEventHandler? Toggled;
    public Switch() { Checked += (s, e) => Toggled?.Invoke(s, e); Unchecked += (s, e) => Toggled?.Invoke(s, e); }
}
public sealed class GlyphIcon : System.Windows.Controls.TextBlock
{
    public string Glyph { get => Text; set => Text = value; }
    public GlyphIcon() { FontFamily = new FontFamily("Segoe MDL2 Assets"); VerticalAlignment = VerticalAlignment.Center; }
}
public enum NoticeSeverity { Informational, Success, Warning, Error }
public sealed class NoticeBar : Border
{
    private readonly System.Windows.Controls.TextBlock title = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly System.Windows.Controls.TextBlock message = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 0) };
    public string Title { get => title.Text; set { title.Text = value; title.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible; } }
    public string Message { get => message.Text; set => message.Text = value; }
    public bool IsOpen { get => Visibility == Visibility.Visible; set => Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
    public bool IsClosable { get; set; }
    public NoticeSeverity Severity { get; set; }
    public NoticeBar()
    {
        Visibility = Visibility.Collapsed; CornerRadius = new(10); Padding = new(16); BorderThickness = new(1);
        SetResourceReference(BackgroundProperty, "UnityCard"); SetResourceReference(BorderBrushProperty, "UnityStroke");
        var grid = new System.Windows.Controls.Grid(); grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var body = new System.Windows.Controls.StackPanel(); body.Children.Add(title); body.Children.Add(message); grid.Children.Add(body);
        var close = new ActionButton { Content = "×", Padding = new(8, 0, 8, 0), MinHeight = 28, Margin = new(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(close, "Dismiss notification"); close.Click += (_, _) => IsOpen = false; System.Windows.Controls.Grid.SetColumn(close, 1); grid.Children.Add(close); Child = grid;
    }
}
public enum PromptResult { None, Primary, Secondary }
public enum PromptButton { None, Primary, Secondary, Close }
public sealed class PromptDialog : ModernWindow
{
    public string PrimaryButtonText { get; set; } = "Continue";
    public string SecondaryButtonText { get; set; } = "";
    public string CloseButtonText { get; set; } = "Cancel";
    public PromptButton DefaultButton { get; set; } = PromptButton.Close;
    public PromptResult Result { get; private set; }
    public Task<PromptResult> ShowAsync()
    {
        Width = 480; Height = 420; MinWidth = 340; MinHeight = 260; ShowInTaskbar = false;
        Owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        WindowStartupLocation = Owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        var value = Content; Content = null;
        var grid = new System.Windows.Controls.Grid { Margin = new(24) };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new()); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(Ui.Text(Title, 23, true));
        UIElement body = value as UIElement ?? Ui.Text(value?.ToString() ?? "");
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 20, 0, 20) }; System.Windows.Controls.Grid.SetRow(scroll, 1); grid.Children.Add(scroll);
        var buttons = Ui.Stack(8, true); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Ui.Button(CloseButtonText, () => Close()));
        if (SecondaryButtonText.Length > 0) buttons.Children.Add(Ui.Button(SecondaryButtonText, () => { Result = PromptResult.Secondary; Close(); }));
        var primary = Ui.Button(PrimaryButtonText, () => { Result = PromptResult.Primary; Close(); }, true); primary.IsDefault = DefaultButton == PromptButton.Primary; buttons.Children.Add(primary);
        System.Windows.Controls.Grid.SetRow(buttons, 2); grid.Children.Add(buttons); Content = grid;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        ShowDialog(); return Task.FromResult(Result);
    }
}
