using System.Text;

namespace ElToqueDolar;

/// <summary>Lee ELTOQUE_API_KEY y ELTOQUE_API_URL del entorno o de un archivo .env.</summary>
internal static class Config
{
    public const string DefaultApiUrl = "https://tasas.eltoque.com/v2/tasas";

    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
    {
        "ELTOQUE_API_KEY",
        "ELTOQUE_API_URL",
    };

    public static string? ApiKey => Environment.GetEnvironmentVariable("ELTOQUE_API_KEY");

    public static string ApiUrl
    {
        get
        {
            var value = Environment.GetEnvironmentVariable("ELTOQUE_API_URL");
            return string.IsNullOrWhiteSpace(value) ? DefaultApiUrl : value.Trim();
        }
    }

    /// <summary>
    /// Busca archivos .env junto al ejecutable, en el directorio actual y en sus carpetas padre.
    /// Las variables de entorno reales siempre tienen prioridad sobre el archivo.
    /// </summary>
    public static void LoadEnvFile()
    {
        foreach (var candidate in GetEnvCandidates())
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                LoadEnvFile(candidate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error($"No se pudo leer {candidate}: {ex.Message}");
            }
        }
    }

    private static IEnumerable<string> GetEnvCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var baseDir = AppContext.BaseDirectory;

        var explicitPath = Environment.GetEnvironmentVariable("ELTOQUE_ENV_FILE");
        if (!string.IsNullOrWhiteSpace(explicitPath) && seen.Add(explicitPath))
        {
            yield return explicitPath;
        }

        foreach (var dir in WalkUp(baseDir).Concat(WalkUp(Environment.CurrentDirectory)))
        {
            var path = Path.Combine(dir, ".env");
            if (seen.Add(path))
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<string> WalkUp(string? directory)
    {
        var current = string.IsNullOrWhiteSpace(directory) ? null : new DirectoryInfo(directory);
        for (var depth = 0; current is not null && depth < 10; depth++, current = current.Parent)
        {
            yield return current.FullName;
        }
    }

    private static void LoadEnvFile(string path)
    {
        foreach (var rawLine in File.ReadAllLines(path, Encoding.UTF8))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            if (!AllowedKeys.Contains(key) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
            {
                continue;
            }

            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            Environment.SetEnvironmentVariable(key, value);
        }
    }
}
