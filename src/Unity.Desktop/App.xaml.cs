using System.Text.Json.Nodes;
using Unity.Core;
using Microsoft.Win32;

namespace Unity.Desktop;

public partial class App : Application
{
    private MainWindow? window;
    private Mutex? singleton;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? activationWait;
    private CompanionActivation? companionActivation;
    public static bool Demo { get; private set; }
    public static string StateRoot { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWindows");
    public static string Argument(string flag) { var args = Environment.GetCommandLineArgs(); var i = Array.IndexOf(args, flag); return i >= 0 && i + 1 < args.Length ? args[i + 1] : ""; }
    public static void WriteLog(string message)
    {
        try { Directory.CreateDirectory(StateRoot); File.AppendAllText(Path.Combine(StateRoot, "unity.log"), $"{DateTimeOffset.Now:O} {message}\n"); } catch { }
    }
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args; Demo = args.Contains("--demo") || args.Contains("--ui-check");
        if (Argument("--state-dir") is { Length: > 0 } state) StateRoot = Path.GetFullPath(state);
        else if (Demo) StateRoot = Path.Combine(StateRoot, "WpfPreview");
        Directory.CreateDirectory(StateRoot);
        Ui.ApplyColors();
        DispatcherUnhandledException += (_, error) => { WriteLog(error.Exception.ToString()); };
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
        Ui.SystemColors.ColorValuesChanged += AccentColorsChanged;
        var name = "Local\\UnityWindows-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(StateRoot)))[..16];
        singleton = new Mutex(true, name, out var first);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
        var launch = Wire.Object(("app", args.Contains("--phone") ? "phone" : args.Contains("--messages") ? "messages" : "unity"), ("device", Argument("--device")), ("recipient", Argument("--recipient")));
        if (!first)
        {
            if (args.Contains("--background") && launch.Str("app") == "unity") { Shutdown(); return; }
            try { await CompanionActivation.SendAsync(StateRoot, launch); } catch (Exception ex) { WriteLog(ex.Message); activation.Set(); }
            Shutdown(); return;
        }
        try
        {
            var companion = launch.Str("app") != "unity";
            var port = Argument("--port") is { Length: > 0 } portText ? int.Parse(portText) : Wire.Port;
            Wire.Require(port is >= 0 and <= 65535, "Invalid listening port");
            window = new(new IdentityStore(StateRoot), Demo, args.Contains("--background") || companion, port, !args.Contains("--no-bluetooth"));
            MainWindow = window;
            companionActivation = new(StateRoot, request => window.DispatcherQueue.TryEnqueue(() => window.OpenApplication(request)));
            companionActivation.Start(); window.Show(); window.StartServices();
            if (companion) window.OpenApplication(launch);
            activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => window.DispatcherQueue.TryEnqueue(window.BringToFront), null, Timeout.Infinite, false);
            if (args.Contains("--ui-check")) _ = Dispatcher.BeginInvoke(async () => await DesktopValidation.RunAsync(window, Argument("--output")), DispatcherPriority.ApplicationIdle);
        }
        catch (Exception ex) { WriteLog(ex.ToString()); MessageBox.Show(ex.Message, "Unity could not start"); Shutdown(1); }
    }
    private void PreferencesChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(() => { Ui.HighContrast = SystemParameters.HighContrast; Ui.ApplyColors(); });
    private void AccentColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) => Dispatcher.BeginInvoke(Ui.ApplyColors);
    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= PreferencesChanged; Ui.SystemColors.ColorValuesChanged -= AccentColorsChanged; activationWait?.Unregister(null); activation?.Dispose(); singleton?.Dispose();
        if (companionActivation != null) _ = companionActivation.DisposeAsync(); base.OnExit(e);
    }
}
