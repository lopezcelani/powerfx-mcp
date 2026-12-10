using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerFxValidator.Mcp.Configuration;
using PowerFxValidator.Mcp.Models;

namespace PowerFxValidator.Mcp.Services;

/// <summary>
/// Loads the optional project-local <c>powerfx.schema.json</c> and keeps it cached,
/// read-only, for reuse by every validation request.
///
/// The file is re-read automatically when its last-write time changes, so edits to
/// <c>powerfx.schema.json</c> are picked up without restarting the server.
///
/// Rules:
/// - The path comes from <c>POWERFX_SCHEMA_PATH</c> (relative or absolute).
/// - The resolved file must live inside the current working directory, which is the
///   coding assistant's project scope. Paths outside it are rejected.
/// - A missing, malformed, or out-of-scope schema never aborts the server: the failure
///   is logged to stderr and the server starts without a base schema.
/// - The file is only read, never written.
/// </summary>
public sealed class PowerFxSchemaProvider
{
    private readonly PowerFxOptions? _options;
    private readonly ILogger<PowerFxSchemaProvider> _logger;
    private readonly IReadOnlyList<SymbolDefinition>? _injected;

    private IReadOnlyList<SymbolDefinition> _cached = [];
    private DateTime _cachedWriteTimeUtc = DateTime.MinValue;
    private bool _hasCached;
    private readonly object _lock = new();

    /// <summary>Creates a provider from configuration, loading the project schema file lazily.</summary>
    public PowerFxSchemaProvider(PowerFxOptions options, ILogger<PowerFxSchemaProvider> logger)
    {
        _options = options;
        _logger = logger;
    }

    /// <summary>Test constructor: injects pre-parsed base symbols without touching the file system.</summary>
    public PowerFxSchemaProvider(IReadOnlyList<SymbolDefinition> baseSymbols)
    {
        _logger = NullLogger<PowerFxSchemaProvider>.Instance;
        _injected = baseSymbols;
    }

    /// <summary>Base symbols from the project schema (empty when none is configured or loadable).</summary>
    public IReadOnlyList<SymbolDefinition> BaseSymbols
    {
        get
        {
            if (_injected is not null)
            {
                return _injected;
            }

            lock (_lock)
            {
                return EnsureLoaded();
            }
        }
    }

    private IReadOnlyList<SymbolDefinition> EnsureLoaded()
    {
        var options = _options!;
        var schemaPath = options.SchemaPath;
        if (string.IsNullOrWhiteSpace(schemaPath))
        {
            if (!_hasCached)
            {
                _logger.LogInformation("No POWERFX_SCHEMA_PATH configured; starting without a base schema.");
                _hasCached = true;
            }

            return _cached;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(schemaPath, Directory.GetCurrentDirectory());
        }
        catch (Exception ex)
        {
            _logger.LogError("POWERFX_SCHEMA_PATH '{SchemaPath}' cannot be resolved: {Message}", schemaPath, ex.Message);
            return _cached;
        }

        var projectRoot = Path.GetFullPath(Directory.GetCurrentDirectory());

        // Resolve symlinks so a link that points outside the project scope cannot
        // be used to escape it.
        var scopePath = fullPath;
        if (File.Exists(fullPath))
        {
            try
            {
                var resolved = new FileInfo(fullPath).ResolveLinkTarget(returnFinalTarget: true);
                if (resolved is not null)
                {
                    scopePath = resolved.FullName;
                }
            }
            catch
            {
                // Fall back to the lexical path if resolution fails.
            }
        }

        if (!IsWithinProjectScope(scopePath, projectRoot))
        {
            _logger.LogError(
                "POWERFX_SCHEMA_PATH '{SchemaPath}' resolves to '{FullPath}' which is outside the project scope '{ProjectRoot}'. Schema loading skipped.",
                schemaPath, fullPath, projectRoot);
            return _cached;
        }

        if (!File.Exists(fullPath))
        {
            if (!_hasCached)
            {
                _logger.LogError("POWERFX_SCHEMA_PATH '{SchemaPath}' resolves to '{FullPath}' which does not exist. Schema loading skipped.", schemaPath, fullPath);
                _hasCached = true;
            }

            return _cached;
        }

        try
        {
            var fileInfo = new FileInfo(fullPath);
            if (fileInfo.Length > options.MaxSchemaJsonSize)
            {
                _logger.LogError(
                    "Project schema '{FullPath}' is {Length:N0} bytes; the maximum is {Max:N0}. Schema loading skipped.",
                    fullPath, fileInfo.Length, options.MaxSchemaJsonSize);
                return _cached;
            }

            var writeTime = fileInfo.LastWriteTimeUtc;
            if (_hasCached && writeTime == _cachedWriteTimeUtc)
            {
                return _cached;
            }

            var json = File.ReadAllText(fullPath, System.Text.Encoding.UTF8);
            var result = new PowerFxSchemaBuilder(options).Parse(json, $"project schema '{schemaPath}'");

            if (result.Errors.Count > 0)
            {
                foreach (var error in result.Errors)
                {
                    _logger.LogError("Project schema error: {Code}: {Message}", error.Code, error.Message);
                }

                // Keep the last successfully loaded schema (if any) instead of wiping it.
                return _cached;
            }

            _cached = result.Symbols;
            _cachedWriteTimeUtc = writeTime;
            _hasCached = true;
            _logger.LogInformation("Project schema loaded: {Count} symbol(s) from '{FullPath}'.", result.Symbols.Count, fullPath);
            return _cached;
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to load project schema '{FullPath}': {Message}", fullPath, ex.Message);
            return _cached;
        }
    }

    /// <summary>
    /// The project scope is the directory tree rooted at the process working directory
    /// (the project the coding assistant launched the server from).
    /// </summary>
    public static bool IsWithinProjectScope(string fullPath, string projectRoot)
    {
        var full = Path.GetFullPath(fullPath);
        var root = Path.GetFullPath(projectRoot);

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!root.EndsWith(Path.DirectorySeparatorChar) && !root.EndsWith(Path.AltDirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        // The resolved file must sit strictly inside the project root directory tree.
        return full.StartsWith(root, comparison)
            && !string.Equals(full, Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), comparison);
    }
}