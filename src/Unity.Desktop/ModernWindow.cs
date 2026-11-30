using System.Windows.Interop;
using System.Windows.Shell;

namespace Unity.Desktop;

public class ModernWindow : Window
{
    public UiDispatcher DispatcherQueue { get; }
    public ModernWindow()
    {
        DispatcherQueue = new(Dispatcher); FontFamily = new("Segoe UI"); FontSize = 14;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        AllowsTransparency = false;
        // Leave the entire non-client frame, caption buttons, hit testing,
        // system menu, dragging, and Snap behavior to Windows.
        WindowChrome.SetWindowChrome(this, null);
        if (Environment.GetCommandLineArgs().Any(arg => arg is "--ui-check" or "--offscreen")) { ShowActivated = false; Left = -12000; Top = -12000; WindowStartupLocation = WindowStartupLocation.Manual; }
        SetResourceReference(BackgroundProperty, "UnityBackground"); SetResourceReference(ForegroundProperty, "UnityForeground");
        Icon = BitmapFrame.Create(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Unity.ico")));
        SourceInitialized += (_, _) => Ui.CaptionColors(this);
    }
    public void BringToFront() { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Show(); Activate(); }
}
public sealed class UiDispatcher(Dispatcher dispatcher)
{
    public bool TryEnqueue(Action action)
    {
        if (dispatcher.HasShutdownStarted) return false;
        dispatcher.BeginInvoke(action, DispatcherPriority.Background); return true;
    }
}
