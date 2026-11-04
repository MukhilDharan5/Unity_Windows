using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Unity.Core;

try
{
    var bootstrap = Environment.GetEnvironmentVariable("UNITY_SCRCPY_BOOTSTRAP");
    if (bootstrap == null) { await FirefoxHost.RunAsync(args); return 0; }
    var serial = Environment.GetEnvironmentVariable("UNITY_SCRCPY_SERIAL") ?? "";
    if (args.SequenceEqual(new[] { "start-server" })) return 0;
    if (args.SequenceEqual(new[] { "devices", "-l" })) { Console.WriteLine($"List of devices attached\n{serial}\tdevice product:unity model:Unity device:unity transport_id:1\n"); return 0; }
    Wire.Require(args.Length >= 3 && args[0] == "-s" && args[1] == serial, "Unexpected scrcpy device");
    var command = args[2..];
    if (command.Length == 3 && command[0] == "push" && command[2] == "/data/local/tmp/scrcpy-server.jar")
    {
        Wire.Require(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(command[1]))) == ScrcpyBootstrap.ServerHash, "scrcpy server checksum mismatch"); return 0;
    }
    if (command.Length == 3 && command[0] == "forward" &&
        (command[1] == "--remove" && Regex.IsMatch(command[2], @"^tcp:\d{1,5}$") ||
         Regex.IsMatch(command[1], @"^tcp:\d{1,5}$") && Regex.IsMatch(command[2], "^localabstract:scrcpy_[0-7][0-9a-f]{7}$"))) return 0;
    var request = ScrcpyBootstrap.Validate(command, Environment.GetEnvironmentVariable("UNITY_SCRCPY_CONTROL") == "true");
    using var pipe = new NamedPipeClientStream(".", bootstrap, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    await pipe.ConnectAsync(10000);
    await Wire.WriteAsync(pipe, request);
    var b = new byte[1]; while (await pipe.ReadAsync(b) > 0) { }
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
