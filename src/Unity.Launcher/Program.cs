using System.Diagnostics;

// Both launchers use the installed Unity host and its one paired connection.
var mode = string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "UnityMessages", StringComparison.OrdinalIgnoreCase) ? "--messages" : "--phone";
var executable = Path.Combine(AppContext.BaseDirectory, "Unity.exe");
if (!File.Exists(executable)) return;
var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
start.ArgumentList.Add(mode);
foreach (var arg in args) start.ArgumentList.Add(arg);
Process.Start(start);
