using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.PowerFx;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Services;

// PowerFxValidator.Mcp — a local, read-only Power Fx validation MCP server over stdio.
//
// stdout is reserved exclusively for the MCP protocol: every log line goes to stderr
// (see the console logger configuration below). No expression is ever evaluated.

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.AddConsole(consoleOptions =>
{
    consoleOptions.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddSingleton(PowerFxOptions.FromEnvironment());
builder.Services.AddSingleton<PowerFxSchemaProvider>();
builder.Services.AddSingleton<PowerFxValidationService>();

// Capability description built from the actual running implementation (SDK version and
// the schema types this build supports), so it cannot silently drift after an upgrade.
var powerFxSdkVersion = typeof(Engine).Assembly.GetName().Version?.ToString() ?? "unknown";
var capabilityDescription =
    "Read-only Microsoft Power Fx expression validator (parse + type check; never executes). " +
    $"Power Fx SDK {powerFxSdkVersion}. " +
    "Modes: expression (default), behavior (static behavior-function checks). " +
    $"Schema types: {string.Join(", ", PowerFxSchemaBuilder.SupportedTypeNames)}.";

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new ModelContextProtocol.Protocol.Implementation
        {
            Name = "powerfx-validator",
            Version = typeof(PowerFxValidator.Mcp.Tools.PowerFxValidationTool).Assembly.GetName().Version?.ToString() ?? "1.0.0",
            Title = "Power Fx MCP validator",
            Description = capabilityDescription,
        };
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
