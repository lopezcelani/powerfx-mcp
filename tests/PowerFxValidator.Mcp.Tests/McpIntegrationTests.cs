using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PowerFxValidator.Mcp.Tools;
using Xunit;

namespace PowerFxValidator.Mcp.Tests;

/// <summary>
/// End-to-end MCP integration tests: the server binary is launched as a real
/// subprocess over stdio, exactly like a coding assistant would launch it.
/// </summary>
public class McpIntegrationTests : IAsyncLifetime
{
    private McpClient? _client;
    private readonly List<string> _serverStderr = [];

    private static string FindServerAssembly()
    {
        // Prefer the server's own build output (guaranteed to contain deps.json).
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                var candidate = Path.Combine(
                    dir.FullName, "src", "PowerFxValidator.Mcp", "bin", configuration, "net10.0", "powerfx-validator.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            dir = dir.Parent;
        }

        // Fall back to the copied reference assembly if that carries its deps.json.
        var referenced = typeof(PowerFxValidationTool).Assembly.Location;
        var referencedDeps = Path.Combine(Path.GetDirectoryName(referenced)!, "powerfx-validator.deps.json");
        if (File.Exists(referencedDeps))
        {
            return referenced;
        }

        throw new InvalidOperationException(
            "powerfx-validator.dll was not found. Build the server project first: dotnet build src/PowerFxValidator.Mcp");
    }

    public async Task InitializeAsync()
    {
        var serverDll = FindServerAssembly();
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "PowerFxValidator.Mcp.Tests",
            Command = "dotnet",
            Arguments = ["exec", serverDll],
            StandardErrorLines = line => _serverStderr.Add(line),
        });
        _client = await McpClient.CreateAsync(transport);
    }

    public async Task DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Server_InitializesAndExposesExactlyOneTool()
    {
        var tools = await _client!.ListToolsAsync();
        var tool = Assert.Single(tools);
        Assert.Equal("powerfx_validate", tool.Name);
        Assert.Contains("formula", tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidFormula_ReturnsValidJsonResult()
    {
        var result = await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "1 + 2 * 3" });

        Assert.False(result.IsError == true);
        var json = ExtractJson(result);
        Assert.True(json.GetProperty("valid").GetBoolean());
        Assert.Equal("Decimal", json.GetProperty("returnType").GetString());
        Assert.Equal(0, json.GetProperty("diagnostics").GetArrayLength());
    }

    [Fact]
    public async Task InvalidFormula_ReturnsDiagnostics()
    {
        var result = await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "1 +" });

        Assert.False(result.IsError == true); // invalid formula is a normal result, not a transport failure
        var json = ExtractJson(result);
        Assert.False(json.GetProperty("valid").GetBoolean());
        // The MCP SDK's serializer omits null properties: returnType is absent when unknown.
        Assert.True(!json.TryGetProperty("returnType", out var returnType) || returnType.ValueKind == JsonValueKind.Null);
        Assert.True(json.GetProperty("diagnostics").GetArrayLength() > 0);
        var message = json.GetProperty("diagnostics")[0].GetProperty("message").GetString();
        Assert.Contains("operand", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SchemaJson_IsAcceptedOverTheWire()
    {
        var schemaJson = """{"symbols":{"Threshold":"Decimal"}}""";
        var result = await _client!.CallToolAsync("powerfx_validate", new Dictionary<string, object?>
        {
            ["formula"] = "Threshold > 100",
            ["schemaJson"] = schemaJson,
        });

        var json = ExtractJson(result);
        Assert.True(json.GetProperty("valid").GetBoolean());
        Assert.Equal("Boolean", json.GetProperty("returnType").GetString());
    }

    [Fact]
    public async Task RepeatedRequests_AllSucceed()
    {
        for (var i = 0; i < 5; i++)
        {
            var result = await _client!.CallToolAsync("powerfx_validate",
                new Dictionary<string, object?> { ["formula"] = $"Text({i})" });
            var json = ExtractJson(result);
            Assert.True(json.GetProperty("valid").GetBoolean());
        }
    }

    [Fact]
    public async Task StatusAndScope_AreReturnedOnValidAndInvalidResults()
    {
        var ok = ExtractJson(await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "1 + 1" }));
        Assert.True(ok.GetProperty("valid").GetBoolean());
        Assert.Equal("valid", ok.GetProperty("status").GetString());
        Assert.Equal("expression", ok.GetProperty("validationScope").GetString());

        var bad = ExtractJson(await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "1 +" }));
        Assert.False(bad.GetProperty("valid").GetBoolean());
        Assert.Equal("invalid", bad.GetProperty("status").GetString());
        Assert.Equal("expression", bad.GetProperty("validationScope").GetString());

        var unresolved = ExtractJson(await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "Ghost + 1" }));
        Assert.False(unresolved.GetProperty("valid").GetBoolean());
        Assert.Equal("unsupported", unresolved.GetProperty("status").GetString());
    }

    [Fact]
    public async Task BehaviorMode_IsAvailableOverTheWire()
    {
        var result = await _client!.CallToolAsync("powerfx_validate", new Dictionary<string, object?>
        {
            ["formula"] = "Set(Threshold, 100)",
            ["schemaJson"] = """{"symbols":{"Threshold":"Decimal"}}""",
            ["validationMode"] = "behavior",
        });

        var json = ExtractJson(result);
        Assert.True(json.GetProperty("valid").GetBoolean());
        Assert.Equal("valid", json.GetProperty("status").GetString());
        Assert.Equal("behavior", json.GetProperty("validationScope").GetString());

        // The same call without the mode keeps the restricted default.
        var defaultMode = ExtractJson(await _client!.CallToolAsync("powerfx_validate", new Dictionary<string, object?>
        {
            ["formula"] = "Set(Threshold, 100)",
            ["schemaJson"] = """{"symbols":{"Threshold":"Decimal"}}""",
        }));
        Assert.False(defaultMode.GetProperty("valid").GetBoolean());
        Assert.Equal("expression", defaultMode.GetProperty("validationScope").GetString());
    }

    [Fact]
    public async Task UnknownValidationMode_ReturnsInputErrorResult()
    {
        var json = ExtractJson(await _client!.CallToolAsync("powerfx_validate", new Dictionary<string, object?>
        {
            ["formula"] = "1 + 1",
            ["validationMode"] = "turbo",
        }));

        Assert.False(json.GetProperty("valid").GetBoolean());
        Assert.Equal("invalid", json.GetProperty("status").GetString());
        Assert.Equal("invalid-validation-mode", json.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void ServerInfo_DescribesActualCapabilities()
    {
        // The server's initialize metadata must reflect the running implementation:
        // Power Fx SDK version, validation modes and the supported schema types.
        var serverInfo = _client!.ServerInfo;
        Assert.NotNull(serverInfo);
        Assert.Contains("Power Fx SDK", serverInfo!.Description, StringComparison.Ordinal);
        Assert.Contains("behavior", serverInfo.Description, StringComparison.Ordinal);
        Assert.Contains("OptionSet", serverInfo.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingRequiredArgument_ReturnsProtocolErrorResult()
    {
        // 'formula' is required; the SDK validates arguments before invoking the tool
        // and reports the problem as an error result rather than an exception.
        var result = await _client!.CallToolAsync("powerfx_validate", new Dictionary<string, object?>());
        Assert.True(result.IsError == true);
        Assert.NotEmpty(result.Content.OfType<TextContentBlock>());
    }

    [Fact]
    public async Task UnknownTool_IsRejectedByProtocol()
    {
        await Assert.ThrowsAnyAsync<Exception>(() =>
            _client!.CallToolAsync("no_such_tool", new Dictionary<string, object?>()).AsTask());
    }

    [Fact]
    public async Task StdoutIsReservedForProtocol_StderrCarriesLogs()
    {
        // Trigger a server-side log (no schema configured message is logged on first tool use).
        await _client!.CallToolAsync("powerfx_validate",
            new Dictionary<string, object?> { ["formula"] = "1 + 1" });

        // The protocol kept working over stdout (all tests above rely on this), and
        // every captured stderr line is a log line, never JSON-RPC.
        Assert.Contains(_serverStderr, line => line.Contains("ModelContextProtocol", StringComparison.OrdinalIgnoreCase));
        Assert.All(_serverStderr, line => Assert.False(
            line.StartsWith("{\"jsonrpc\"", StringComparison.Ordinal),
            "JSON-RPC traffic must never appear on stderr"));
    }

    private static JsonElement ExtractJson(CallToolResult result)
    {
        var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
        return JsonDocument.Parse(text).RootElement;
    }
}
