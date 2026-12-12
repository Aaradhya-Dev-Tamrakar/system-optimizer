using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinGovernor.Diagnostics;

const string usage = "Usage: WinGovernor.Diagnostics memory --json | hangs [--limit 1-100] --json | mcp";
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

switch (args)
{
    case ["--help"] or ["-h"]:
        Console.WriteLine(usage);
        return 0;
    case ["memory", "--json"]:
        Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.GetMemoryStatus(), jsonOptions));
        return 0;
    case ["hangs", "--json"]:
        Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.ListRecentHangs(), jsonOptions));
        return 0;
    case ["hangs", "--limit", _, "--json"]:
    case ["hangs", "--json", "--limit", _]:
        var value = args[1] == "--limit" ? args[2] : args[3];
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int limit)
            && DiagnosticsReader.IsValidHangLimit(limit))
        {
            Console.WriteLine(JsonSerializer.Serialize(DiagnosticsReader.ListRecentHangs(limit), jsonOptions));
            return 0;
        }
        break;
    case ["mcp"]:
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
