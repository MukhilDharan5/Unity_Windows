using System.Runtime.InteropServices;

namespace Unity.Desktop;

internal sealed record TrayAction(string Title, Action Run, bool Enabled = true);

internal sealed class TrayIcon : IDisposable
{
    private readonly IntPtr window;
    private readonly Action show, quit;
    private readonly SubclassProc callback;
    private const uint CallbackMessage = 0x8000 + 73;
    private NotifyData data;
    private readonly IntPtr icon;
    private Action? notificationAction;
    public Func<TrayAction[]> Actions { get; set; } = () => [];
    public TrayIcon(IntPtr window, Action show, Action quit)
    {
        this.window = window; this.show = show; this.quit = quit; callback = WindowProc;
        if (!SetWindowSubclass(window, callback, 73, 0)) throw new System.ComponentModel.Win32Exception();
        icon = LoadImage(IntPtr.Zero, Path.Combine(AppContext.BaseDirectory, "Assets", "Unity.ico"), 1, 32, 32, 0x10);
        data = new() { Size = (uint)Marshal.SizeOf<NotifyData>(), Window = window, Id = 1, Flags = 1 | 2 | 4,
            Callback = CallbackMessage, Icon = icon, Tip = "Unity · Phone companion", Info = "", InfoTitle = "" };
        if (!Shell_NotifyIcon(0, ref data)) { RemoveWindowSubclass(window, callback, 73); throw new IOException("Could not create the Unity notification-area icon"); }
    }
    public void Notify(string title, string message, Action? activate = null)
    {
        notificationAction = activate;
        data.Flags = 16; data.InfoTitle = title[..Math.Min(title.Length, 63)]; data.Info = message[..Math.Min(message.Length, 255)]; data.InfoFlags = 1; Shell_NotifyIcon(1, ref data);
    }
    private IntPtr WindowProc(IntPtr h, uint message, UIntPtr w, IntPtr l, UIntPtr id, UIntPtr reference)
    {
        if (message == CallbackMessage)
        {
            if (l.ToInt64() is 0x0202 or 0x0203) show();
            if (l.ToInt64() == 0x0405) { if (notificationAction != null) notificationAction(); else show(); }
            if (l.ToInt64() == 0x0205)
            {
                var menu = CreatePopupMenu();
                try
                {
                    AppendMenu(menu, 0, 1, "Open Unity"); AppendMenu(menu, 0x800, 0, "");
                    var actions = Actions();
                    for (var i = 0; i < actions.Length; i++) AppendMenu(menu, actions[i].Enabled ? 0u : 1u, (uint)(3 + i), actions[i].Title);
                    AppendMenu(menu, 0x800, 0, ""); AppendMenu(menu, 0, 2, "Quit Unity"); GetCursorPos(out var point); SetForegroundWindow(window);
                    var selected = TrackPopupMenu(menu, 0x0100 | 0x0002, point.X, point.Y, 0, window, IntPtr.Zero);
                    if (selected == 1) show(); if (selected == 2) quit();
                    if (selected >= 3 && selected - 3 < actions.Length && actions[selected - 3].Enabled) actions[selected - 3].Run();
                }
                finally { DestroyMenu(menu); }
            }
        }
        return DefSubclassProc(h, message, w, l);
    }
    public void Dispose() { Shell_NotifyIcon(2, ref data); RemoveWindowSubclass(window, callback, 73); if (icon != IntPtr.Zero) DestroyIcon(icon); }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct NotifyData
    {
        public uint Size; public IntPtr Window; public uint Id, Flags, Callback; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    private delegate IntPtr SubclassProc(IntPtr h, uint m, UIntPtr w, IntPtr l, UIntPtr id, UIntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(uint action, ref NotifyData data);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr h, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr h, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr h, uint m, UIntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, uint id, string title);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}

