using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Caches fetched Android app PNG icons and pins Start Menu / Desktop shortcuts for phone apps.</summary>
public sealed class PhoneAppShortcuts
{
    private readonly string iconsDir;

    public PhoneAppShortcuts(string root)
    {
        iconsDir = Path.Combine(Path.GetFullPath(root), "phone-app-icons");
        Directory.CreateDirectory(iconsDir);
    }

    public string IconPath(string deviceId, string package)
    {
        Wire.Require(Wire.IsHex(deviceId, 32), "Invalid device ID");
        Wire.Require(IsSafePackage(package), "Invalid phone app package");
        return Path.Combine(iconsDir, deviceId + "-" + SanitizeFilePart(package) + ".png");
    }

    public string? GetCachedIcon(string deviceId, string package)
    {
        var path = IconPath(deviceId, package);
        return File.Exists(path) ? path : null;
    }

    public string SaveIconBase64(string deviceId, string package, string base64)
    {
        Wire.Require(base64.Length <= 360_000, "App icon exceeds limit");
        var bytes = Convert.FromBase64String(base64);
        Wire.Require(bytes.Length is >= 8 and <= 262_144 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47,
            "Phone app icon must be a bounded PNG");
        var path = IconPath(deviceId, package);
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, true);
        return path;
    }

    public static bool IsSafePackage(string package) =>
        package.Length is >= 2 and <= 256 &&
        package.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-');

    private static string SanitizeFilePart(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value) sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        return sb.ToString();
    }

    public static string StartMenuFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Unity Phone Apps");

    public static string ShortcutPath(string appName, string package, bool desktop = false)
    {
        var dir = desktop ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) : StartMenuFolder;
        var cleanName = string.Concat((appName.Length > 0 ? appName : package).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (cleanName.Length == 0) cleanName = "Phone App";
        return Path.Combine(dir, $"{cleanName}.lnk");
    }

    public static bool IsPinned(string appName, string package, bool desktop = false) =>
        File.Exists(ShortcutPath(appName, package, desktop));

    public static string Pin(string deviceId, string package, string appName, bool desktopMode = false, bool samsungDex = false, string? iconPngPath = null, bool desktopShortcut = false)
    {
        Wire.Require(Wire.IsHex(deviceId, 32) && IsSafePackage(package), "Invalid phone app shortcut identity");
        var exeDir = AppContext.BaseDirectory;
        var cli = Path.Combine(exeDir, "Unity.Cli.exe");
        var target = File.Exists(cli) ? cli : Environment.ProcessPath ?? throw new FileNotFoundException("Unity executable not found");
        var args = new StringBuilder($"phone-app {deviceId} {package}");
        if (samsungDex) args.Append(" --dex");
        else if (desktopMode) args.Append(" --desktop");
        if (!File.Exists(cli)) args.Insert(0, "--cli ");

        var lnkPath = ShortcutPath(appName, package, desktopShortcut);
        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
        var icoPath = EnsureIcoFromPng(iconPngPath) ?? Path.Combine(exeDir, "Assets", "Unity.ico");
        CreateShortcut(lnkPath, target, args.ToString(), $"Launch {appName} on your phone", File.Exists(icoPath) ? icoPath : target);
        return lnkPath;
    }

    public static void Unpin(string appName, string package, bool desktopShortcut = false)
    {
        var path = ShortcutPath(appName, package, desktopShortcut);
        if (File.Exists(path)) File.Delete(path);
    }

    private static string? EnsureIcoFromPng(string? pngPath)
    {
        if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath)) return null;
        try
        {
            var png = File.ReadAllBytes(pngPath);
            if (png.Length > 262_144) return null;
            var icoPath = Path.ChangeExtension(pngPath, ".ico");
            if (File.Exists(icoPath)) return icoPath;
            // Windows Vista+ natively supports PNG-compressed 256-entry ICO containers.
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write((ushort)0); // Reserved
            bw.Write((ushort)1); // Icon type
            bw.Write((ushort)1); // Image count
            bw.Write((byte)0);   // 0 => 256 or PNG dims inside payload
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1); // Planes
            bw.Write((ushort)32); // BPP
            bw.Write((uint)png.Length);
            bw.Write((uint)22);  // Offset (6 + 16)
            bw.Write(png);
            bw.Flush();
            File.WriteAllBytes(icoPath, ms.ToArray());
            return icoPath;
        }
        catch { return null; }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    public static void CreateShortcut(string shortcutPath, string targetPath, string arguments, string description, string? iconPath = null)
    {
        var link = (IShellLinkW)new ShellLinkCoClass();
        link.SetPath(targetPath);
        link.SetArguments(arguments);
        link.SetDescription(description);
        link.SetWorkingDirectory(Path.GetDirectoryName(targetPath) ?? "");
        if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, 0);
        ((IPersistFile)link).Save(shortcutPath, true);
    }
}
