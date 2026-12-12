using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinGovernor.Diagnostics;

bool windows = OperatingSystem.IsWindows();
string usage = windows
    ? "Usage: WinGovernor.Diagnostics memory --json | hangs [--limit 1-100] --json | mcp"
    : "Usage: WinGovernor.Diagnostics memory --json";
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

switch (args)
{
    case ["--help"] or ["-h"]:
        Console.WriteLine(usage);
        return 0;
    case ["memory", "--json"] when windows:
        Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.GetMemoryStatus(), jsonOptions));
        return 0;
    case ["memory", "--json"] when OperatingSystem.IsLinux():
        Console.WriteLine(JsonSerializer.Serialize(LinuxMemoryReader.Read(), jsonOptions));
        return 0;
    case ["memory", "--json"] when OperatingSystem.IsMacOSVersionAtLeast(15) &&
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64:
        Console.WriteLine(JsonSerializer.Serialize(MacMemoryReader.Read(), jsonOptions));
        return 0;
    case ["memory", "--json"]:
        Console.Error.WriteLine("Memory diagnostics are unavailable on this operating system.");
        return 2;
    case ["hangs", "--json"] when windows:
        Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.ListRecentHangs(), jsonOptions));
        return 0;
    case ["hangs", "--limit", _, "--json"] when windows:
    case ["hangs", "--json", "--limit", _] when windows:
        var value = args[1] == "--limit" ? args[2] : args[3];
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int limit)
            && DiagnosticsReader.IsValidHangLimit(limit))
        {
            Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.ListRecentHangs(limit), jsonOptions));
            return 0;
        }
        break;
    case ["mcp"] when windows:
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "wingovernor-diagnostics", Version = "1.0.0" };
            })
            .WithStdioServerTransport()
            .WithTools<DiagnosticsTools>();
        await builder.Build().RunAsync();
        return 0;
}

Console.Error.WriteLine(usage);
return 2;
