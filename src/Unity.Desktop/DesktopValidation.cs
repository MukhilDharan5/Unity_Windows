using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.Json;
using Unity.Core;

namespace Unity.Desktop;

/// <summary>Opt-in actual-window validation against the disconnected fixtures.</summary>
internal static class DesktopValidation
{
    private static readonly List<string> checks = [];
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(object value, string name) => (T)value.GetType().GetField(name, Flags)!.GetValue(value)!;
    private static object? Call(object value, string name, params object?[] args) => value.GetType().GetMethod(name, Flags)!.Invoke(value, args);
    private static void Check(bool success, string description) { if (!success) throw new InvalidOperationException(description); checks.Add(description); }
    private static async Task Settle() { await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); await Task.Delay(60); }
    public static async Task RunAsync(MainWindow window, string output)
    {
        output = Path.GetFullPath(output.Length == 0 ? Path.Combine(App.StateRoot, "previews") : output); Directory.CreateDirectory(output);
        try
        {
            Check(App.Demo, "UI validation uses disconnected sample data");
            Check(Ui.AccentForeground(Colors.White) == Colors.Black && Ui.AccentForeground(Colors.Black) == Colors.White, "Accent text contrasts with light and dark system colors");
            if (!SystemParameters.HighContrast)
            {
                var accent = Ui.SystemColors.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
                Check(Ui.Color("UnityAccent") == Color.FromRgb(accent.R, accent.G, accent.B), "Accent follows the Windows system color");
            }
            await CheckPhotoWindowAsync(window);
            CheckPhotoDrag();
            foreach (var theme in new[] { Appearance.Light, Appearance.Dark })
            {
                Ui.Palette = theme;
                foreach (var size in new[] { (1180d, 820d), (720d, 640d), (480d, 560d) })
                {
                    window.Width = size.Item1; window.Height = size.Item2;
                    foreach (var page in new[] { "Overview", "Notifications", "Files", "Photos", "Apps", "Devices", "WellBeing", "Connectivity", "Media", "Remote Control", "Firefox", "Settings" })
                    {
                        Call(window, "Navigate", page); await Settle(); window.UpdateLayout();
                        if (page == "Overview") CheckCaption(window);
                        Check(window.Content is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 }, $"Unity {page} renders at {size.Item1}×{size.Item2} in {theme}");
                        if (size.Item1 == 480 && page == "Apps")
                        {
                            var picker = Field<ComboBox>(window, "compactDevices");
                            Check(picker.IsVisible && picker.SelectedIndex == Field<ComboBox>(window, "devices").SelectedIndex, $"Compact phone selector remains available in {theme}");
                            var stop = Descendants((DependencyObject)window.Content).OfType<Button>().Single(b => Equals(b.Content, "Stop all app windows"));
                            var origin = stop.TranslatePoint(new Point(), (UIElement)window.Content);
                            Check(origin.X >= 0 && origin.X + stop.ActualWidth <= ((FrameworkElement)window.Content).ActualWidth + 1, $"Compact app actions fit the window in {theme}");
                        }
                        if (size.Item1 is 1180 or 480) Capture(window, Path.Combine(output, $"unity-{page.ToLowerInvariant().Replace(' ', '-')}-{(size.Item1 == 480 ? "compact-" : "")}{theme.ToString().ToLowerInvariant()}.png"));
                    }
                }
            }
            Ui.Palette = Appearance.Light;
            window.OpenApplication(Wire.Object(("app", "messages"), ("recipient", "+14155550142"))); await Settle();
            var messages = Application.Current.Windows.OfType<MessagesWindow>().Single();
            for (var i = 0; i < 10 && Field<System.Text.Json.Nodes.JsonObject?>(messages, "selected") == null; i++) await Settle();
            Check(Field<System.Text.Json.Nodes.JsonObject?>(messages, "selected") != null, "Messages loads the selected conversation");
            var composer = Field<TextBox>(messages, "composer");
            for (var i = 0; i < 50 && (!composer.IsEnabled || !Field<bool>(messages, "draftLoaded")); i++) await Settle();
            Check(composer.IsEnabled && Field<bool>(messages, "draftLoaded"), "The shared draft loads before editing is enabled");
            composer.Text = "A draft preserved while resizing — café 你好";
            foreach (var theme in new[] { Appearance.Light, Appearance.Dark })
            {
                Ui.Palette = theme;
                foreach (var size in new[] { (1080d, 760d), (640d, 560d), (380d, 500d) })
                {
                    messages.Width = size.Item1; messages.Height = size.Item2; await Settle(); messages.UpdateLayout();
                    CheckCaption(messages);
                    Check(composer.Text == "A draft preserved while resizing — café 你好", $"Messages draft survives {size.Item1}×{size.Item2} in {theme}");
                    var send = Field<Button>(messages, "send"); var origin = send.TranslatePoint(new Point(), (UIElement)messages.Content);
                    Capture(messages, Path.Combine(output, "messages-current.png"));
                    Check(origin.Y >= 0 && origin.Y + send.ActualHeight <= ((FrameworkElement)messages.Content).ActualHeight + 1, $"Message send control stays visible (top={origin.Y:0.0}, height={send.ActualHeight:0.0}, viewport={((FrameworkElement)messages.Content).ActualHeight:0.0})");
                    Capture(messages, Path.Combine(output, $"messages-{(size.Item1 < 650 ? "compact" : "wide")}-{theme.ToString().ToLowerInvariant()}.png"));
                }
            }
            await (Task)Call(messages, "FlushDraft")!;
            var back = Field<StackPanel>(messages, "conversationActions").Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Back to conversations");
            back.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); await Settle();
            Check(Field<System.Text.Json.Nodes.JsonObject?>(messages, "selected") == null, "Back returns to the narrow inbox");
            var inbox = Field<ListBox>(messages, "inbox"); inbox.SelectedItem = inbox.Items.OfType<ListBoxItem>().First(); await Settle();
            Check(Field<System.Text.Json.Nodes.JsonObject?>(messages, "selected") != null && composer.Text == "A draft preserved while resizing — café 你好", "The same conversation reopens with its saved draft");
            window.OpenApplication(Wire.Object(("app", "phone"))); await Settle();
            var phone = Application.Current.Windows.OfType<PhoneWindow>().Single();
            foreach (var theme in new[] { Appearance.Light, Appearance.Dark })
            {
                Ui.Palette = theme;
                foreach (var size in new[] { (980d, 760d), (640d, 560d), (380d, 500d) })
                {
                    phone.Width = size.Item1; phone.Height = size.Item2;
                    await Settle(); CheckCaption(phone);
                    foreach (var section in new[] { "Recents", "Contacts", "Favorites", "Keypad", "Settings" })
                    {
                        Field<Action<string>>(phone, "chooseSection")(section); await Settle(); phone.UpdateLayout();
                        Check(((FrameworkElement)phone.Content).ActualWidth > 0, $"Phone {section} renders at {size.Item1}×{size.Item2} in {theme}");
                        if (section == "Keypad")
                        {
                            var button = Descendants((DependencyObject)phone.Content).OfType<Button>().Single(b => b.Content is string text && text == "Call");
                            var origin = button.TranslatePoint(new Point(), (UIElement)phone.Content);
                            Check(origin.Y >= 0 && origin.Y + button.ActualHeight <= ((FrameworkElement)phone.Content).ActualHeight + 1, $"Keypad Call stays visible at {size.Item1}×{size.Item2}");
                        }
                        if (section is "Contacts" or "Keypad") Capture(phone, Path.Combine(output, $"phone-{section.ToLowerInvariant()}-{(size.Item1 < 700 ? "compact" : "wide")}-{theme.ToString().ToLowerInvariant()}.png"));
                    }
                }
            }
            Ui.Palette = Appearance.Light; phone.Width = 980; phone.Height = 760;
            Field<Action<string>>(phone, "chooseSection")("Contacts"); await Settle();
            await (Task)Call(phone, "OpenContact", "1")!; await Settle(); Capture(phone, Path.Combine(output, "phone-contact-light.png"));
            PreviewData.ShowActiveCall = true; phone.ShowCallWindow(); await Settle();
            var callWindow = Application.Current.Windows.OfType<Window>().Single(w => w.Title.Contains(" · Call"));
            var calls = Field<StackPanel>(phone, "popupCalls");
            calls.Children.Clear(); Call(phone, "RenderCallPanel", calls, PreviewData.ActiveCallState, true); await Settle(); Capture(callWindow, Path.Combine(output, "phone-call-light.png"));
            var end = Field<StackPanel>(phone, "popupEnd").Children.OfType<Button>().Single(b => (string)b.Content == "End call");
            callWindow.Height = 480; await Settle();
            var endOrigin = end.TranslatePoint(new Point(), (UIElement)callWindow.Content);
            Check(endOrigin.Y + end.ActualHeight <= ((FrameworkElement)callWindow.Content).ActualHeight + 1, "End call stays pinned in a short call window");
            foreach (var scale in new[] { 1d, 1.25, 1.5, 2d })
            {
                Capture(messages, Path.Combine(output, $"messages-scale-{scale:0.00}.png"), scale);
                Check(true, $"WPF vector render succeeds at {scale * 100:0}% raster scale");
            }
            Check(!System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>().Any(m => m.ModuleName.Contains("WebView", StringComparison.OrdinalIgnoreCase)), "WPF process has no WebView module");
            File.WriteAllText(Path.Combine(output, "validation.json"), JsonSerializer.Serialize(new { passed = true, checks, platform = Environment.OSVersion.ToString(), currentDpi = VisualTreeHelper.GetDpi(window).PixelsPerDip, limitation = "Raster-scale checks do not replace physical per-monitor DPI, Windows 11, or Android hardware tests." }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(0);
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "validation.json"), JsonSerializer.Serialize(new { passed = false, checks, error = error.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(1);
        }
    }
    private static async Task CheckPhotoWindowAsync(MainWindow window)
    {
        const int width = 1600, height = 1200;
        var pixels = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, new byte[width * height], width);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(pixels));
        using var encoded = new MemoryStream(); png.Save(encoded);
        Func<CancellationToken, Task<ArraySegment<byte>>> original = _ => Task.FromResult(new ArraySegment<byte>(encoded.ToArray()));
        var viewing = (Task)Call(window, "ShowOriginalPhotoAsync", "Original test photo.png", original)!;
        var popup = Application.Current.Windows.OfType<ModernWindow>().Single(w => w.Title == "Original test photo.png");
        await Settle();
        var image = Descendants((DependencyObject)popup.Content).OfType<Image>().Single();
        for (var attempt = 0; attempt < 30 && image.Source == null; attempt++) await Settle();
        Check(popup.Width < window.Width && image.Source is BitmapSource frame && frame.PixelWidth == width && frame.PixelHeight == height,
            "The small photo viewer decodes the full original dimensions");
        var zoom = Descendants((DependencyObject)popup.Content).OfType<Button>().Single(b => Equals(b.Content, "Actual size"));
        zoom.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(Equals(zoom.Content, "Fit to window") && Math.Abs(image.Width * VisualTreeHelper.GetDpi(popup).DpiScaleX - width) < 0.1,
            "Actual size exposes the original photo pixels");
        popup.Close(); await viewing;
        Check(image.Source == null && popup.Content == null, "Closing the original viewer releases its image");

        CancellationToken waiting = default;
        async Task<ArraySegment<byte>> Unfinished(CancellationToken ct)
        {
            waiting = ct;
            await Task.Delay(Timeout.Infinite, ct);
            return default;
        }
        var loading = (Task)Call(window, "ShowOriginalPhotoAsync", "Pending test photo.png", (Func<CancellationToken, Task<ArraySegment<byte>>>)Unfinished)!;
        Application.Current.Windows.OfType<ModernWindow>().Single(w => w.Title == "Pending test photo.png").Close();
        await loading;
        Check(waiting.IsCancellationRequested, "Closing a loading viewer cancels the original request");
    }

    private static void CheckPhotoDrag()
    {
        const string name = "Original café.png";
        var bytes = new byte[] { 4, 1, 7, 9 };
        var downloads = 0;
        PhotoDragData NewDrag() => new(name, () =>
        {
            Interlocked.Increment(ref downloads);
            return Task.FromResult(new ArraySegment<byte>(bytes));
        }, error => throw error);
        var drag = NewDrag();
        var formats = new FORMATETC[3];
        var fetched = new int[1];
        var enumeration = drag.EnumFormatEtc(DATADIR.DATADIR_GET);
        try { enumeration.Next(3, formats, fetched); }
        finally { Marshal.ReleaseComObject(enumeration); }
        Check(fetched[0] == 3 && drag.QueryGetData(ref formats[0]) == 0 && drag.QueryGetData(ref formats[1]) == 0, "The drag offers Windows file descriptor and content formats");
        drag.GetData(ref formats[0], out var descriptor);
        try
        {
            var address = PhotoDragData.GlobalLock(descriptor.unionmember);
            try { Check(Marshal.ReadInt32(address) == 1 && Marshal.PtrToStringUni(address + 76) == name && downloads == 0, "Drag metadata exposes the original name immediately"); }
            finally { PhotoDragData.GlobalUnlock(descriptor.unionmember); }
        }
        finally { PhotoDragData.ReleaseStgMedium(ref descriptor); }
        try { drag.GetData(ref formats[1], out _); throw new InvalidOperationException("Drag contents materialized before release"); }
        catch (COMException e) when (e.HResult == unchecked((int)0x8000000A)) { }
        var cancelled = NewDrag();
        Check(drag.QueryContinueDrag(false, 1) == 0 && cancelled.QueryContinueDrag(true, 1) == 0x00040101 && cancelled.QueryContinueDrag(false, 0) == 0x00040101 && downloads == 0,
            "Holding the mouse continues the drag and Escape cancels without a download");
        Check(drag.QueryContinueDrag(false, 0) == 0x00040100, "Releasing the mouse authorizes the drop");
        drag.GetData(ref formats[1], out var contents);
        try
        {
            var stream = (IStream)Marshal.GetObjectForIUnknown(contents.unionmember);
            try
            {
                var copied = new byte[bytes.Length]; stream.Read(copied, copied.Length, IntPtr.Zero);
                Check(copied.SequenceEqual(bytes) && downloads == 1, "The Windows drop stream carries the exact original bytes");
            }
            finally { Marshal.ReleaseComObject(stream); }
        }
        finally { PhotoDragData.ReleaseStgMedium(ref contents); }
    }
    private static void Capture(Window window, string path, double scale = 1)
    {
        var content = (FrameworkElement)window.Content; content.UpdateLayout();
        var target = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(content.ActualWidth * scale)), Math.Max(1, (int)Math.Ceiling(content.ActualHeight * scale)), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        target.Render(content); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target)); using var stream = File.Create(path); encoder.Save(stream);
    }
    private static void CheckCaption(Window window)
    {
        Check(window.WindowStyle == WindowStyle.SingleBorderWindow && !window.AllowsTransparency && System.Windows.Shell.WindowChrome.GetWindowChrome(window) == null,
            $"{window.Title}: Windows owns the standard title bar");
        Check(!Descendants((DependencyObject)window.Content).OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b).StartsWith("Window", StringComparison.Ordinal)),
            $"{window.Title}: client content has no custom caption buttons");
        var handle = Ui.Handle(window);
        var style = GetWindowLongPtr(handle, -16).ToInt64();
        const long caption = 0x00C00000, systemMenu = 0x00080000, minimize = 0x00020000, maximize = 0x00010000, resize = 0x00040000;
        Check((style & (caption | systemMenu | minimize | maximize | resize)) == (caption | systemMenu | minimize | maximize | resize),
            $"{window.Title}: native caption, window menu, minimize, maximize, and resize styles are enabled");
        var info = new NativeTitleBar { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeTitleBar>(), States = new uint[6], Buttons = new NativeRect[6] };
        SendMessage(handle, 0x033F, IntPtr.Zero, ref info);
        foreach (var (index, name) in new[] { (2, "Minimize"), (3, "Maximize"), (5, "Close") })
        {
            var bounds = info.Buttons[index];
            Check(bounds.Right > bounds.Left && bounds.Bottom > bounds.Top && (info.States[index] & 0x8000) == 0,
                $"{window.Title}: Windows renders the {name} button");
        }
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeTitleBar
    {
        public int Size;
        public NativeRect Bounds;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValArray, SizeConst = 6)] public uint[] States;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValArray, SizeConst = 6)] public NativeRect[] Buttons;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, ref NativeTitleBar info);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}

