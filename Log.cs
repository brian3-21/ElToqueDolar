using System.Text;

namespace ElToqueDolar;

/// <summary>Registro mínimo en %LOCALAPPDATA%\ElToqueDolar\tray.log (nunca debe tumbar la app).</summary>
internal static class Log
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();
    private static readonly string LogDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ElToqueDolar");
    private static readonly string LogFile = Path.Combine(LogDirectory, "tray.log");

    public static string FilePath => LogFile;

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var info = new FileInfo(LogFile);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(LogFile, LogFile + ".old", overwrite: true);
                }

                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFile, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Un fallo al escribir el registro no debe afectar a la aplicación.
        }
    }
}
