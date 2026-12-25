using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ElToqueDolar;

internal sealed record RatesResult(
    double Usd,
    double? Eur,
    string? Fecha,
    string? Hora,
    string? ZonaHoraria,
    DateTimeOffset FetchedAt,
    bool Stale,
    string? Aviso,
    TimeSpan? RetryAfter = null);

internal sealed class ElToqueException : Exception
{
    public ElToqueException(string message, HttpStatusCode? statusCode = null, TimeSpan? retryAfter = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode? StatusCode { get; }

    public TimeSpan? RetryAfter { get; }
}

/// <summary>
/// Consulta https://tasas.eltoque.com/v2/tasas con la clave Bearer.
/// Si una consulta falla y ya había un valor válido, devuelve ese valor marcado como Stale.
/// </summary>
internal sealed class ElToqueClient : IDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly string? _apiKey;
    private readonly string _apiUrl;
    private RatesResult? _lastGood;

    public ElToqueClient(string? apiKey, string apiUrl)
    {
        _apiKey = apiKey;
        _apiUrl = apiUrl;

        _http = new HttpClient { Timeout = RequestTimeout };
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ElToqueDolarTray/1.0");
    }

    public bool HasApiKey => !string.IsNullOrWhiteSpace(_apiKey);

    public async Task<RatesResult> GetRatesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var fresh = await RequestRatesAsync(cancellationToken).ConfigureAwait(false);
            _lastGood = fresh;
            return fresh;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failure = ex as ElToqueException ?? new ElToqueException(ex.Message, inner: ex);
            if (_lastGood is not null)
            {
                return _lastGood with
                {
                    Stale = true,
                    Aviso = failure.Message,
                    RetryAfter = failure.RetryAfter,
                };
            }

            throw failure;
        }
    }

    private async Task<RatesResult> RequestRatesAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new ElToqueException("Falta ELTOQUE_API_KEY en el archivo .env o en las variables de entorno.");
        }

        if (!Uri.TryCreate(_apiUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ElToqueException($"La URL de la API no es válida: {_apiUrl}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }
        catch (FormatException ex)
        {
            throw new ElToqueException("ELTOQUE_API_KEY contiene caracteres no válidos.", inner: ex);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ElToqueException($"La API de elTOQUE tardó más de {RequestTimeout.TotalSeconds:0} s en responder.");
        }
        catch (HttpRequestException ex)
        {
            var detail = ex.InnerException?.Message;
            var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $": {detail}";
            throw new ElToqueException($"No se pudo conectar con la API de elTOQUE ({ex.Message}{suffix}).", inner: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                switch (response.StatusCode)
                {
                    case HttpStatusCode.Unauthorized or HttpStatusCode.UnprocessableEntity:
                        throw new ElToqueException("La API de elTOQUE rechazó la clave; revisa ELTOQUE_API_KEY.", response.StatusCode);
                    case HttpStatusCode.TooManyRequests:
                        throw new ElToqueException("Se alcanzó el límite de consultas de elTOQUE.", response.StatusCode, GetRetryAfter(response));
                    default:
                        throw new ElToqueException($"La API de elTOQUE respondió con error {(int)response.StatusCode}.", response.StatusCode);
                }
            }

            JsonDocument document;
            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ElToqueException($"La API de elTOQUE tardó más de {RequestTimeout.TotalSeconds:0} s en responder.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ElToqueException("La API de elTOQUE devolvió una respuesta que no es JSON válido.", inner: ex);
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("tasas", out var tasas) ||
                    tasas.ValueKind != JsonValueKind.Array)
                {
                    throw new ElToqueException("La API de elTOQUE devolvió una respuesta inesperada.");
                }

                double? usd = null;
                double? eur = null;
                foreach (var tasa in tasas.EnumerateArray())
                {
                    if (tasa.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var moneda = GetString(tasa, "moneda");
                    var valor = GetDouble(tasa, "valor");
                    if (valor is null)
                    {
                        continue;
                    }

                    if (moneda == "USD")
                    {
                        usd ??= valor;
                    }
                    else if (moneda == "EUR")
                    {
                        eur ??= valor;
                    }
                }

                if (usd is null)
                {
                    throw new ElToqueException("La API de elTOQUE no incluyó la tasa del dólar (USD).");
                }

                return new RatesResult(
                    Usd: usd.Value,
                    Eur: eur,
                    Fecha: GetString(root, "fecha"),
                    Hora: GetString(root, "hora"),
                    ZonaHoraria: GetString(root, "zona_horaria") ?? "America/Havana",
                    FetchedAt: DateTimeOffset.Now,
                    Stale: false,
                    Aviso: null);
            }
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? GetDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
            ? number
            : null;

    private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter is null)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }

        if (retryAfter.Date is { } date)
        {
            var remaining = date - DateTimeOffset.UtcNow;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        return null;
    }
}
