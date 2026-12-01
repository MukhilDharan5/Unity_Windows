using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Windows.UI.ViewManagement;

namespace Unity.Desktop;

public enum Appearance { Default, Light, Dark }
internal static class Ui
{
    public const double CardRadius = 14, MediaRadius = 12, ControlRadius = 8;
    private static Appearance palette;
    internal static readonly UISettings SystemColors = new();
    public static bool HighContrast { get; set; }
    public static bool IsDark => palette == Appearance.Dark || (palette == Appearance.Default && (int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0);
    public static Appearance Palette { get => palette; set { palette = value; ApplyColors(); } }
    private static readonly Dictionary<string, SolidColorBrush> brushes = [];
    private static readonly Dictionary<string, PaletteColor> colors = [];
    private sealed class PaletteColor(Color color) : System.ComponentModel.INotifyPropertyChanged
    {
        public Color Value { get; private set; } = color;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void Update(Color value) { Value = value; PropertyChanged?.Invoke(this, new(nameof(Value))); }
    }
    public static Color Color(string key)
    {
        if (HighContrast || SystemParameters.HighContrast) return key switch { "UnityForeground" or "UnitySecondary" or "UnityStroke" or "UnityDanger" => System.Windows.SystemColors.WindowTextColor, "UnityAccent" or "UnitySelection" => System.Windows.SystemColors.HighlightColor, "UnityOnAccent" => System.Windows.SystemColors.HighlightTextColor, _ => System.Windows.SystemColors.WindowColor };
        var dark = IsDark;
        var systemAccent = SystemColors.GetColorValue(UIColorType.Accent);
        var accent = System.Windows.Media.Color.FromRgb(systemAccent.R, systemAccent.G, systemAccent.B);
        if (key == "UnityAccent") return accent;
        if (key == "UnityOnAccent") return AccentForeground(accent);
        if (key == "UnitySelection") return Mix(dark ? ColorFromHex("#22272F") : ColorFromHex("#EDEFF3"), accent, dark ? 0.28 : 0.16);
        var value = key switch
        {
            "UnityBackground" => dark ? "#1C2026" : "#F5F7FA",
            "UnitySidebar" => dark ? "#22272F" : "#EDEFF3",
            "UnityCard" => dark ? "#292F38" : "#FFFFFF",
            "UnityInset" => dark ? "#353D48" : "#E9EDF2",
            "UnityStroke" => dark ? "#414A57" : "#DCE2E9",
            "UnitySecondary" => dark ? "#B7C0CC" : "#596575",
            "UnityForeground" => dark ? "#F1F4F8" : "#202A36",
            "UnityOutgoing" => dark ? "#245339" : "#D6EEDD",
            "UnityDanger" => dark ? "#FC9A9A" : "#BA303B",
            "UnityDangerBackground" => dark ? "#542C32" : "#F8E2E5",
            _ => dark ? "#F3F3F5" : "#23252B"
        };
        return (Color)ColorConverter.ConvertFromString(value);
    }
    private static Color ColorFromHex(string value) => (Color)ColorConverter.ConvertFromString(value);
    private static Color Mix(Color background, Color foreground, double amount) => System.Windows.Media.Color.FromRgb(
        (byte)Math.Round(background.R + (foreground.R - background.R) * amount),
        (byte)Math.Round(background.G + (foreground.G - background.G) * amount),
        (byte)Math.Round(background.B + (foreground.B - background.B) * amount));
    internal static Color AccentForeground(Color accent)
    {
        static double Linear(byte value) { var c = value / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        var luminance = 0.2126 * Linear(accent.R) + 0.7152 * Linear(accent.G) + 0.0722 * Linear(accent.B);
        return luminance > 0.179 ? Colors.Black : Colors.White;
    }
    public static Brush Brush(string key)
    {
        if (!brushes.TryGetValue(key, out var brush))
        {
            var color = new PaletteColor(Color(key)); colors[key] = color; brushes[key] = brush = new SolidColorBrush();
            System.Windows.Data.BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new System.Windows.Data.Binding(nameof(PaletteColor.Value)) { Source = color });
        }
        return brush;
    }
    public static void ApplyColors()
    {
        // .NET 10 still annotates this theme selector as experimental. All
        // application surfaces remain opaque and independent of DWM backdrops.
#pragma warning disable WPF0001
        var theme = IsDark ? ThemeMode.Dark : ThemeMode.Light;
        if (Application.Current.ThemeMode != theme) Application.Current.ThemeMode = theme;
#pragma warning restore WPF0001
        foreach (var key in new[] { "UnityBackground", "UnitySidebar", "UnityCard", "UnityInset", "UnityStroke", "UnitySecondary", "UnityForeground", "UnityAccent", "UnitySelection", "UnityOnAccent", "UnityOutgoing", "UnityDanger", "UnityDangerBackground" })
        {
            _ = Brush(key); colors[key].Update(Color(key)); Application.Current.Resources[key] = brushes[key];
        }
        foreach (Window window in Application.Current.Windows) CaptionColors(window);
    }
    public static IntPtr Handle(Window window) => new WindowInteropHelper(window).EnsureHandle();
    public static void ConfigureWindow(Window window) { window.MinWidth = 360; window.MinHeight = 460; }
    public static void CaptionColors(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle; if (handle == IntPtr.Zero) return;
        var dark = IsDark ? 1 : 0; _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    public static TextBlock Text(string text, double size = 14, bool bold = false, bool dim = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, dim ? "UnitySecondary" : "UnityForeground"); return t;
    }
    public static TextBox Selectable(string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0), MinWidth = 0, Style = (Style)Application.Current.Resources["SelectableTextStyle"] };
        AutomationProperties.SetName(box, text); return box;
    }
    public static StackPanel Stack(double spacing = 12, bool horizontal = false) => new() { Spacing = spacing, Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical };
    public static Border Card(UIElement child, double padding = 0) => new() { Child = child, Background = Brush("UnityCard"), BorderBrush = Brush("UnityStroke"), BorderThickness = new(1), CornerRadius = new(CardRadius), Padding = new(padding) };
    public static Border MediaFrame(UIElement child)
    {
        var frame = new Border { Child = child, Background = Brush("UnityInset"), CornerRadius = new(MediaRadius), ClipToBounds = true };
        frame.SizeChanged += (_, _) => frame.Clip = new RectangleGeometry(new Rect(0, 0, frame.ActualWidth, frame.ActualHeight), MediaRadius, MediaRadius); return frame;
    }
    public static Button Button(string label, Action action, bool accent = false)
    {
        var button = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, label); if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => action(); return button;
    }
    public static Grid Row(string title, string subtitle = "", FrameworkElement? suffix = null)
    {
        var grid = new Grid { Padding = new(16, 13, 16, 13), ColumnSpacing = 16, MinHeight = 36 };
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var text = Stack(4); text.Children.Add(Text(title)); if (subtitle.Length > 0) text.Children.Add(Text(subtitle, 12, dim: true)); grid.Children.Add(text);
        if (suffix != null)
        {
            Grid.SetColumn(suffix, 1); grid.Children.Add(suffix);
            if (suffix is not ToggleSwitch)
            {
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                grid.SizeChanged += (_, _) =>
                {
                    var narrow = grid.ActualWidth < 500;
                    grid.ColumnDefinitions[1].Width = narrow ? new(0) : GridLength.Auto;
                    Grid.SetColumn(suffix, narrow ? 0 : 1); Grid.SetRow(suffix, narrow ? 1 : 0);
                    suffix.MaxWidth = Math.Max(0, grid.ActualWidth - 32);
                    grid.RowSpacing = narrow ? 12 : 0; grid.InvalidateMeasure(); suffix.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
                };
            }
        }
        return grid;
    }
    public static StackPanel Group(StackPanel page, string title, string description = "")
    {
        var group = Stack(10); group.Children.Add(Text(title, 15, true)); if (description.Length > 0) group.Children.Add(Text(description, 13, dim: true));
        var rows = Stack(0); group.Children.Add(Card(rows)); page.Children.Add(group); return rows;
    }
    public static void AddRow(StackPanel rows, UIElement row)
    {
        if (rows.Children.Count > 0) rows.Children.Add(new Border { Height = 1, Margin = new(16, 0, 16, 0), Background = Brush("UnityStroke"), Opacity = 0.65, IsHitTestVisible = false });
        rows.Children.Add(row);
    }
    public static TextBox Entry(string placeholder, double width = double.NaN)
    {
        var entry = new TextBox { PlaceholderText = placeholder, Width = width, MinWidth = 100, MinHeight = 40, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(entry, placeholder); return entry;
    }
    public static void Heading(StackPanel page, string title, string description = "")
    {
        var heading = Stack(6); heading.Children.Add(Text(title, 24, true)); if (description.Length > 0) heading.Children.Add(Text(description, 14, dim: true)); page.Children.Add(heading);
    }
    public static void Empty(StackPanel page, string glyph, string title, string detail)
    {
        var box = Stack(16); box.Margin = new(16, 48, 16, 48); box.HorizontalAlignment = HorizontalAlignment.Center; box.MaxWidth = 460;
        box.Children.Add(new FontIcon { Glyph = glyph, FontSize = 42, Foreground = Brush("UnitySecondary"), HorizontalAlignment = HorizontalAlignment.Center });
        var t = Text(title, 23, true); t.TextAlignment = TextAlignment.Center; box.Children.Add(t);
        var d = Text(detail, 14, dim: true); d.TextAlignment = TextAlignment.Center; box.Children.Add(d); page.Children.Add(box);
    }
    public static Task<bool> LaunchAsync(Uri uri) { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); return Task.FromResult(true); }
    public static void Shortcut(UIElement element, Key key, Action action) => element.InputBindings.Add(new KeyBinding(new DelegateCommand(action), new KeyGesture(key, ModifierKeys.Control)));
    public static Task<BitmapImage> BitmapAsync(byte[] bytes, int width = 0) => Task.Run(() =>
    {
        var image = new BitmapImage(); using var stream = new MemoryStream(bytes); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        if (width > 0) image.DecodePixelWidth = width; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
    });
    public static void Menu(ContextMenu menu, string label, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled }; item.Click += (_, _) => action(); menu.Items.Add(item);
    }
    public static Grid PersonRow(string name, string detail, bool unread = false, bool pinned = false)
    {
        var grid = new Grid { ColumnSpacing = 12 }; grid.ColumnDefinitions.Add(new() { Width = new(52) }); grid.ColumnDefinitions.Add(new());
        var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(s => char.ToUpperInvariant(s[0])));
        var avatar = new Border { Width = 38, Height = 38, CornerRadius = new(19), Background = Brush("UnityInset"), VerticalAlignment = VerticalAlignment.Center };
        var letters = Text(initials.Length > 0 ? initials : "#", 13, true); letters.HorizontalAlignment = HorizontalAlignment.Center; avatar.Child = letters; grid.Children.Add(avatar);
        var words = Stack(4); var title = Text((unread ? "● " : "") + name + (pinned ? "  •" : ""), 14, true); title.TextTrimming = TextTrimming.CharacterEllipsis; title.TextWrapping = TextWrapping.NoWrap; words.Children.Add(title);
        var preview = Text(detail, 12, dim: true); preview.TextTrimming = TextTrimming.CharacterEllipsis; preview.TextWrapping = TextWrapping.NoWrap; words.Children.Add(preview); Grid.SetColumn(words, 1); grid.Children.Add(words);
        return grid;
    }
    public static Border Avatar(string name, Image image, double size)
    {
        var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(s => char.ToUpperInvariant(s[0])));
        var letters = Text(initials.Length == 0 ? "#" : initials, size * .31, true); letters.HorizontalAlignment = HorizontalAlignment.Center;
        var grid = new Grid { Width = size, Height = size }; grid.Children.Add(letters); grid.Children.Add(image);
        var frame = new Border { Width = size, Height = size, CornerRadius = new(size / 2), Background = Brush("UnityInset"), Child = grid };
        frame.Clip = new EllipseGeometry(new Point(size / 2, size / 2), size / 2, size / 2); return frame;
    }
}
internal sealed class DelegateCommand(Action execute) : ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
    public event EventHandler? CanExecuteChanged { add { } remove { } }
}
