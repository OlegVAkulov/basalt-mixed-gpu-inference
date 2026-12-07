using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace QwenLauncher.Core;

public enum ProbeKind
{
    /// <summary>Сервер ответил корректным JSON /health.</summary>
    Ok,
    /// <summary>Сервер не отвечает (порт свободен, refused, таймаут соединения).</summary>
    Unreachable,
    /// <summary>Порт отвечает, но тело /health не похоже на ответ Basalt.</summary>
    InvalidPayload,
    /// <summary>Порт отвечает, но /health недоступен (например, чужой HTTP-сервис с кодом не-200).</summary>
    HttpError,
}

public sealed record ProbeResult(ProbeKind Kind, HealthSnapshot? Snapshot, int StatusCode, string? RawBody, string? Error);

public sealed record PostResult(bool Succeeded, int StatusCode, string? Body, string? Error)
{
    public bool IsConflict => StatusCode == 409;
}

/// <summary>
/// Локальный HTTP-клиент Basalt: GET /health, POST /v1/load, POST /v1/unload.
/// Таймауты задаются вызывающей стороной через CancellationToken;
/// на соединение отводится 3 секунды, общий таймаут клиента отключён.
/// </summary>
public sealed class BasaltClient : IDisposable
{
    readonly HttpClient _http;
    readonly BasaltProfile _profile;

    public BasaltClient(BasaltProfile profile)
    {
        _profile = profile;
        _http = new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(3),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("QwenLauncher/1.0");
    }

    public async Task<ProbeResult> ProbeHealthAsync(CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(_profile.HealthUri, ct).ConfigureAwait(false);
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                body = "";
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ProbeResult(ProbeKind.HttpError, null, (int)response.StatusCode, body,
                    $"HTTP {(int)response.StatusCode} на GET /health");
            }

            var snapshot = HealthSnapshot.TryParse(body, out var error);
            return snapshot is null
                ? new ProbeResult(ProbeKind.InvalidPayload, null, (int)response.StatusCode, body, error)
                : new ProbeResult(ProbeKind.Ok, snapshot, (int)response.StatusCode, body, null);
        }
        catch (OperationCanceledException)
        {
            // Сработал таймаут запроса, навешанный вызывающей стороной.
            return new ProbeResult(ProbeKind.Unreachable, null, 0, null, "Сервер не ответил вовремя.");
        }
        catch (Exception ex)
        {
            return new ProbeResult(ProbeKind.Unreachable, null, 0, null, ex.Message);
        }
    }

    public async Task<PostResult> PostJsonAsync(Uri uri, string jsonBody, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(uri, content, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new PostResult(response.IsSuccessStatusCode, (int)response.StatusCode, body, null);
        }
        catch (OperationCanceledException)
        {
            return new PostResult(false, 0, null, "Сервер не ответил вовремя.");
        }
        catch (Exception ex)
        {
            return new PostResult(false, 0, null, ex.Message);
        }
    }

    /// <summary>Проверяет, занят ли порт TCP-соединением (без HTTP-запроса).</summary>
    public static bool IsPortListening(int port, string host = "127.0.0.1", int timeoutMs = 700)
    {
        try
        {
            using var client = new TcpClient();
            var connect = client.ConnectAsync(host, port);
            if (!connect.Wait(timeoutMs)) return false;
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}
