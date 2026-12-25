using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using Microsoft.Win32;

namespace ElToqueDolar;

/// <summary>Aplicación de bandeja (sin ventana): icono + tooltip al pasar el cursor + menú contextual.</summary>
internal sealed class TrayAppContext : ApplicationContext
{
    private const int MaxTooltipLength = 127;
    private const string WindowTitle = "ElToque Dólar";
    private const string ElToqueUrl = "https://eltoque.com/";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ElToqueDolar";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxRetryInterval = TimeSpan.FromMinutes(15);

    private static readonly string[] MonthAbbreviations =
        ["ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic"];

    // Formato cubano: coma para miles, punto para decimales (970.00 / 1,010.00).
    private static readonly NumberFormatInfo RateFormat = new()
    {
        NumberDecimalSeparator = ".",
        NumberGroupSeparator = ",",
        NumberGroupSizes = [3],
        NumberDecimalDigits = 2,
    };

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Font _boldFont;
    private readonly ToolStripMenuItem _priceItem;
    private readonly ToolStripMenuItem _detailItem;
    private readonly ToolStripMenuItem _updatedItem;
    private readonly ToolStripMenuItem _refreshItem;
    private readonly ToolStripMenuItem _copyItem;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Icon _trayIcon;
    private readonly ElToqueClient _client;

    private RatesResult? _rates;
    private bool _refreshing;
    private bool _firstTick = true;
    private bool _disposed;
    private string? _lastLoggedError;
    private double? _lastLoggedUsd;
    private double? _lastLoggedEur;

    public TrayAppContext()
    {
        Config.LoadEnvFile();
        _client = new ElToqueClient(Config.ApiKey, Config.ApiUrl);
        _trayIcon = LoadTrayIcon();

        _menu = new ContextMenuStrip();
        _boldFont = new Font(_menu.Font, FontStyle.Bold);

        _priceItem = new ToolStripMenuItem("Dólar elTOQUE: —") { Enabled = false, Font = _boldFont };
        _detailItem = new ToolStripMenuItem("Euro: —") { Enabled = false };
        _updatedItem = new ToolStripMenuItem("Consultando el precio…") { Enabled = false };

        _refreshItem = new ToolStripMenuItem("Actualizar ahora");
        _copyItem = new ToolStripMenuItem("Copiar precio del dólar") { Enabled = false };
        _openItem = new ToolStripMenuItem("Abrir elTOQUE en el navegador");
        _autostartItem = new ToolStripMenuItem("Iniciar con Windows");
        _exitItem = new ToolStripMenuItem("Salir");

        _menu.Items.AddRange(new ToolStripItem[]
        {
            _priceItem,
            _detailItem,
            _updatedItem,
            new ToolStripSeparator(),
            _refreshItem,
            _copyItem,
            _openItem,
            new ToolStripSeparator(),
            _autostartItem,
            new ToolStripSeparator(),
            _exitItem,
        });

        _refreshItem.Click += async (_, _) => await RefreshAsync();
        _copyItem.Click += (_, _) => CopyPrice();
        _openItem.Click += (_, _) => OpenWebsite();
        _autostartItem.Click += (_, _) => SetAutostart(!IsAutostartEnabled());
        _exitItem.Click += (_, _) => ExitApplication();
        _menu.Opening += (_, _) => UpdateMenuState();

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Dólar elTOQUE\nConsultando el precio…",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += OnIconMouseClick;

        // El primer tick espera a que el bucle de mensajes esté activo; luego pasa a 60 s.
        _timer = new System.Windows.Forms.Timer { Interval = 350 };
        _timer.Tick += async (_, _) =>
        {
            if (_firstTick)
            {
                _firstTick = false;
                _timer.Interval = ToTimerInterval(PollInterval);
            }

            await RefreshAsync();
        };
        _timer.Start();

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        Log.Info($"Inicio de {WindowTitle} v{version}. API: {Config.ApiUrl}. Clave: {(_client.HasApiKey ? "configurada" : "FALTANTE")}.");
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ElToqueDolar.dolar.ico");
            if (stream is not null)
            {
                return new Icon(stream, SystemInformation.SmallIconSize);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo cargar el icono embebido: {ex.Message}");
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _disposed)
        {
            return;
        }

        _refreshing = true;
        _refreshItem.Enabled = false;
        _refreshItem.Text = "Actualizando…";

        try
        {
            var result = await _client.GetRatesAsync();
            if (_disposed)
            {
                return;
            }

            ShowRates(result);

            if (result.Stale)
            {
                LogErrorOnce(result.Aviso ?? "Sin conexión con la API de elTOQUE.");
                _timer.Interval = ToTimerInterval(ClampRetry(result.RetryAfter));
            }
            else
            {
                NoteSuccess(result);
                _timer.Interval = ToTimerInterval(PollInterval);
            }
        }
        catch (Exception ex)
        {
            if (_disposed)
            {
                return;
            }

            ShowError();
            LogErrorOnce(ex.Message);
            _timer.Interval = ToTimerInterval(ClampRetry((ex as ElToqueException)?.RetryAfter));
        }
        finally
        {
            _refreshing = false;
            if (!_disposed)
            {
                _refreshItem.Enabled = true;
                _refreshItem.Text = "Actualizar ahora";
            }
        }
    }

    /// <summary>Muestra una tarifa (fresca o el último dato conocido si no hay conexión).</summary>
    private void ShowRates(RatesResult result)
    {
        _rates = result;

        var usd = FormatRate(result.Usd);
        var updated = FormatUpdated(result);

        var tooltip = $"Dólar elTOQUE: {usd} CUP";
        if (result.Eur is double eur)
        {
            tooltip += $"\nEuro: {FormatRate(eur)} CUP";
        }

        tooltip += $"\nActualizado: {updated} (La Habana)";
        if (result.Stale)
        {
            tooltip += "\nSin conexión. Reintentando…";
        }

        SetTooltip(tooltip);

        _priceItem.Text = $"Dólar elTOQUE: {usd} CUP";
        _detailItem.Text = result.Eur is double euro ? $"Euro: {FormatRate(euro)} CUP" : "Euro: —";
        _updatedItem.Text = result.Stale
            ? $"Sin conexión; dato anterior ({updated})"
            : $"Actualizado: {updated} (La Habana)";
    }

    /// <summary>Solo se llega aquí cuando no hay ningún dato previo que mostrar.</summary>
    private void ShowError()
    {
        if (_rates is not null)
        {
            var usd = FormatRate(_rates.Usd);
            var tooltip = $"Dólar elTOQUE: {usd} CUP";
            if (_rates.Eur is double eur)
            {
                tooltip += $"\nEuro: {FormatRate(eur)} CUP";
            }

            tooltip += $"\nActualizado: {FormatUpdated(_rates)} (La Habana)\nSin conexión. Reintentando…";
            SetTooltip(tooltip);

            _priceItem.Text = $"Dólar elTOQUE: {usd} CUP";
            _detailItem.Text = _rates.Eur is double euro ? $"Euro: {FormatRate(euro)} CUP" : "Euro: —";
            _updatedItem.Text = "Sin conexión; dato anterior";
            return;
        }

        SetTooltip("Dólar elTOQUE\nSin conexión con la API\nReintentando…");
        _priceItem.Text = "Dólar elTOQUE: —";
        _detailItem.Text = "Euro: —";
        _updatedItem.Text = "Sin conexión. Reintentando…";
    }

    private void SetTooltip(string text)
    {
        if (text.Length > MaxTooltipLength)
        {
            text = text[..(MaxTooltipLength - 1)] + "…";
        }

        _notifyIcon.Text = text;
    }

    private void NoteSuccess(RatesResult result)
    {
        if (_lastLoggedError is not null)
        {
            Log.Info("Conexión con la API restablecida.");
            _lastLoggedError = null;
        }

        if (_lastLoggedUsd == result.Usd && _lastLoggedEur == result.Eur)
        {
            return;
        }

        var eur = result.Eur is double value ? $"{FormatRate(value)} CUP" : "—";
        Log.Info($"Tasa actualizada: USD {FormatRate(result.Usd)} CUP · EUR {eur} · {result.Fecha} {result.Hora}");
        _lastLoggedUsd = result.Usd;
        _lastLoggedEur = result.Eur;
    }

    private void LogErrorOnce(string message)
    {
        if (string.Equals(_lastLoggedError, message, StringComparison.Ordinal))
        {
            return;
        }

        _lastLoggedError = message;
        Log.Error(message);
    }

    private void UpdateMenuState()
    {
        _autostartItem.Checked = IsAutostartEnabled();
        _copyItem.Enabled = _rates is not null;
        _refreshItem.Enabled = !_refreshing;
        _refreshItem.Text = _refreshing ? "Actualizando…" : "Actualizar ahora";
    }

    private void OnIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (_rates is null)
        {
            _notifyIcon.ShowBalloonTip(4000, WindowTitle, "Sin conexión con la API de elTOQUE. Reintentando…", ToolTipIcon.Warning);
            return;
        }

        var body = $"Dólar: {FormatRate(_rates.Usd)} CUP";
        if (_rates.Eur is double eur)
        {
            body += $"\nEuro: {FormatRate(eur)} CUP";
        }

        body += $"\nActualizado: {FormatUpdated(_rates)} (La Habana)";
        if (_rates.Stale)
        {
            body += "\nSin conexión; dato anterior.";
        }

        _notifyIcon.ShowBalloonTip(6000, WindowTitle, body, ToolTipIcon.None);
    }

    private void CopyPrice()
    {
        if (_rates is null)
        {
            return;
        }

        try
        {
            Clipboard.SetDataObject($"Dólar elTOQUE: {FormatRate(_rates.Usd)} CUP", copy: true);
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo copiar al portapapeles: {ex.Message}");
        }
    }

    private void OpenWebsite()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ElToqueUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo abrir el navegador: {ex.Message}");
        }
    }

    private static string GetLaunchCommand()
    {
        var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
        // Si se ejecuta con "dotnet ElToqueDolar.dll", hay que incluir el dll en el comando de inicio.
        if (string.Equals(Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var assemblyPath = Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(assemblyPath))
            {
                return $"\"{exePath}\" \"{assemblyPath}\"";
            }
        }

        return $"\"{exePath}\"";
    }

    private static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string value &&
                   string.Equals(value.Trim(), GetLaunchCommand(), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo leer el inicio automático: {ex.Message}");
            return false;
        }
    }

    private void SetAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("No se pudo abrir la clave de inicio de Windows.");
            if (enable)
            {
                key.SetValue(RunValueName, GetLaunchCommand(), RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            Log.Info(enable ? "Inicio automático activado." : "Inicio automático desactivado.");
        }
        catch (Exception ex)
        {
            Log.Error($"No se pudo cambiar el inicio automático: {ex.Message}");
            MessageBox.Show(
                $"No se pudo cambiar el inicio automático:\n{ex.Message}",
                WindowTitle,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        _autostartItem.Checked = IsAutostartEnabled();
    }

    private void ExitApplication()
    {
        _timer.Stop();
        _notifyIcon.Visible = false;
        ExitThread();
    }

    private static TimeSpan ClampRetry(TimeSpan? retryAfter)
    {
        var delay = retryAfter ?? RetryInterval;
        if (delay < RetryInterval)
        {
            return RetryInterval;
        }

        return delay > MaxRetryInterval ? MaxRetryInterval : delay;
    }

    private static int ToTimerInterval(TimeSpan delay) =>
        (int)Math.Clamp(delay.TotalMilliseconds, 1, int.MaxValue);

    private static string FormatRate(double value) => value.ToString("N2", RateFormat);

    private static string FormatUpdated(RatesResult result)
    {
        string? time = null;
        if (!string.IsNullOrWhiteSpace(result.Hora))
        {
            time = TimeSpan.TryParse(result.Hora, CultureInfo.InvariantCulture, out var parsedTime)
                ? $"{(int)parsedTime.TotalHours:00}:{parsedTime.Minutes:00}"
                : result.Hora;
        }

        string? date = null;
        if (!string.IsNullOrWhiteSpace(result.Fecha) &&
            DateOnly.TryParseExact(result.Fecha, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) &&
            parsedDate.Month is >= 1 and <= 12)
        {
            date = $"{parsedDate.Day} {MonthAbbreviations[parsedDate.Month - 1]}";
        }

        return (time, date) switch
        {
            (not null, not null) => $"{time} · {date}",
            (not null, null) => time,
            (null, not null) => date,
            _ => "—",
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _timer.Stop();
            _timer.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _boldFont.Dispose();
            _trayIcon.Dispose();
            _client.Dispose();
        }

        base.Dispose(disposing);
    }
}
