using Microsoft.UI.Xaml;
using Unity.Core;

namespace Unity.Windows;

public partial class App : Application
{
    private MainWindow? window;
    private Mutex? singleton;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? activationWait;
    private CompanionActivation? companionActivation;
    public static string StateRoot { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWindows");
    public App() { InitializeComponent(); UnhandledException += (_, e) => { WriteLog(e.Exception.ToString()); }; }
    public static void WriteLog(string message)
    {
        try { Directory.CreateDirectory(StateRoot); File.AppendAllText(Path.Combine(StateRoot, "unity.log"), $"{DateTimeOffset.Now:O} {message}\n"); } catch { }
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = Environment.GetCommandLineArgs(); var state = Array.IndexOf(arguments, "--state-dir");
        if (state >= 0 && state + 1 < arguments.Length) StateRoot = Path.GetFullPath(arguments[state + 1]);
        var demo = arguments.Contains("--demo");
        string Value(string flag) { var index = Array.IndexOf(arguments, flag); return index >= 0 && index + 1 < arguments.Length ? arguments[index + 1] : ""; }
        var launch = Wire.Object(("app", arguments.Contains("--phone") ? "phone" : arguments.Contains("--messages") ? "messages" : "unity"), ("device", Value("--device")), ("recipient", Value("--recipient")));
        if (demo && state < 0) StateRoot = Path.Combine(StateRoot, "Demo");
        var mutexName = "Local\\UnityWindows-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(StateRoot)))[..16];
        singleton = new Mutex(true, mutexName, out var first);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, mutexName + "-activate");
        if (!first)
        {
            try { await CompanionActivation.SendAsync(StateRoot, launch); }
            catch (Exception e) { WriteLog("Window activation failed: " + e.Message); activation.Set(); }
            Exit(); return;
        }
        try
        {
            var companion = launch.Str("app") != "unity";
            var portText = Value("--port"); var port = portText.Length == 0 ? Wire.Port : int.Parse(portText);
            Wire.Require(port is >= 0 and <= 65535, "Invalid listening port");
            window = new MainWindow(new IdentityStore(StateRoot), demo, arguments.Contains("--background") || companion, port, !arguments.Contains("--no-bluetooth")); WriteLog("UI constructed"); window.Activate(); WriteLog("UI activated");
            companionActivation = new(StateRoot, request => window.DispatcherQueue.TryEnqueue(() => window.OpenApplication(request)));
            companionActivation.Start();
            if (companion) window.OpenApplication(launch);
            activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => window.DispatcherQueue.TryEnqueue(() => { window.AppWindow.Show(); window.Activate(); }), null, Timeout.Infinite, false);
            window.Closed += async (_, _) => { activationWait?.Unregister(null); activation?.Dispose(); if (companionActivation != null) await companionActivation.DisposeAsync(); };
        }
        catch (Exception e) { WriteLog(e.ToString()); throw; }
    }
}
