using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace QwenLauncher.Tests;

/// <summary>
/// Локальная заглушка Basalt поверх TcpListener (HTTP.sys/HttpListener в изолированной
/// среде недоступен): GET /health, POST /v1/load, POST /v1/unload.
/// Состояние и поведение настраиваются полями; запросы записываются для проверок.
/// </summary>
sealed class StubServer : IDisposable
{
    TcpListener? _tcp;
    readonly CancellationTokenSource _cts = new();
    readonly List<string> _requestLog = new();
    readonly object _logLock = new();

    public int Port { get; private set; }

    // Состояние, которое отдаёт /health
    public volatile bool Loaded;
    public volatile bool Loading;
    public double? Percent;
    public long MaxContext = 500000;
    public volatile bool Images = true;
    public volatile string Service = "basalt";
    public volatile string Model = "qwen4-35b-a3b-nvfp4-win-500000-peer";

    // Поведение
    public int LoadStatus = 200;
    public int UnloadStatus = 200;
    public int LoadDurationMs = 1200;
    public bool LoadPercentEnabled = true;
    public int HealthStatus = 200;
    public string? HealthRawText;

    // Удержание ответа POST /v1/load: загрузка на сервере идёт, а ответ клиенту
    // не отправляется до ReleaseLoadResponse(). Проверка параллельного сценария
    // «прогресс виден до окончания POST».
    public volatile bool HoldLoadResponse;
    TaskCompletionSource<bool>? _loadRelease;
    int _healthSequenceIndex;

    /// <summary>Последовательность percent для /health во время загрузки; по исчерпании — loaded=true.</summary>
    public List<double?>? HealthPercentSequence;

    /// <summary>Ответ POST /v1/load ещё не отправлен клиенту.</summary>
    public bool LoadResponsePending => _loadRelease is { } tcs && !tcs.Task.IsCompleted;

    public int LoadResponseStatusCode;

    public void ReleaseLoadResponse() => _loadRelease?.TrySetResult(true);

    // Записи для проверок
    public int LoadCalls;
    public int UnloadCalls;
    public string? LastLoadBody;
    public string? LastUnloadBody;

    public List<string> RequestLog { get { lock (_logLock) return [.. _requestLog]; } }

    public StubServer()
    {
    }

    public void Start(int port)
    {
        Port = port;
        // Важно: слушатель создаётся сразу с нужным портом — TcpListener.Start(int)
        // не перебинживается, если конструктор уже задал endpoint.
        _tcp = new TcpListener(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
        _tcp.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    async Task AcceptLoopAsync()
    {
        var listener = _tcp;
        if (listener is null) return;
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break; // слушатель закрыт
            }

            _ = Task.Run(() => HandleClient(client));
        }
    }

    void HandleClient(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                var stream = client.GetStream();

                var request = ReadRequest(stream);
                if (request is null) return;

                lock (_logLock) _requestLog.Add($"{request.Method} {request.Path}");
                var pending = Route(stream, request.Method, request.Path, request.Body);
                // Удержанный ответ POST /v1/load держит соединение открытым до отпускания.
                if (pending is not null) pending.GetAwaiter().GetResult();
            }
        }
        catch
        {
            // тестовая заглушка: ошибки соединения игнорируем
        }
    }

    sealed class StubRequest
    {
        public StubRequest(string method, string path, string body)
        {
            Method = method;
            Path = path;
            Body = body;
        }

        public string Method { get; }
        public string Path { get; }
        public string Body { get; }
    }

    StubRequest? ReadRequest(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var ms = new MemoryStream();
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            int read;
            try { read = stream.Read(buffer, 0, buffer.Length); }
            catch { return null; }
            if (read <= 0) return null;
            ms.Write(buffer, 0, read);
            if (ms.Length > 65536) return null;

            var all = ms.GetBuffer();
            for (var i = 0; i <= ms.Length - 4; i++)
            {
                if (all[i] == 13 && all[i + 1] == 10 && all[i + 2] == 13 && all[i + 3] == 10)
                {
                    headerEnd = i + 4;
                    break;
                }
            }
        }

        var headerText = Encoding.UTF8.GetString(ms.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        var requestParts = lines[0].Split(' ');
        if (requestParts.Length < 2) return null;

        var contentLength = 0;
        foreach (var line in lines)
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(line["Content-Length:".Length..].Trim(), out var cl))
            {
                contentLength = cl;
            }
        }

        var bodyBytes = new byte[contentLength];
        var bodyStart = headerEnd;
        var alreadyRead = Math.Min(contentLength, (int)ms.Length - headerEnd);
        if (alreadyRead > 0) Array.Copy(ms.GetBuffer(), bodyStart, bodyBytes, 0, alreadyRead);

        var totalRead = alreadyRead;
        while (totalRead < contentLength)
        {
            int read;
            try { read = stream.Read(bodyBytes, totalRead, contentLength - totalRead); }
            catch { break; }
            if (read <= 0) break;
            totalRead += read;
        }

        return new StubRequest(requestParts[0], requestParts[1], Encoding.UTF8.GetString(bodyBytes, 0, totalRead));
    }

    Task? Route(NetworkStream stream, string method, string path, string body)
    {
        if (method == "GET" && path == "/health")
        {
            HandleHealth(stream);
            return null;
        }
        if (method == "POST" && path == "/v1/load") return HandleLoad(stream, body);
        if (method == "POST" && path == "/v1/unload")
        {
            HandleUnload(stream, body);
            return null;
        }
        WriteResponse(stream, 404, "text/plain", "not found");
        return null;
    }

    void HandleHealth(NetworkStream stream)
    {
        if (HealthStatus != 200)
        {
            WriteResponse(stream, HealthStatus, "text/plain", $"stub: /health unavailable ({HealthStatus})");
            return;
        }

        if (HealthRawText is not null)
        {
            WriteResponse(stream, 200, "text/plain", HealthRawText);
            return;
        }

        // Последовательность percent: каждое обращение во время загрузки получает
        // следующее значение; по исчерпании сервер сообщает loaded=true.
        var sequence = HealthPercentSequence;
        if (sequence is not null && !Loaded && Loading)
        {
            var index = Interlocked.Increment(ref _healthSequenceIndex) - 1;
            if (index >= sequence.Count)
            {
                Loaded = true;
                Loading = false;
                Percent = null;
            }
            else
            {
                Percent = sequence[index];
            }
        }

        var percent = Loaded ? null : (Loading ? Percent : null);
        var maxContext = Loaded ? MaxContext : 0;
        var obj = new Dictionary<string, object?>
        {
            ["status"] = "ok",
            ["service"] = Service,
            ["model"] = Model,
            ["loaded"] = Loaded,
            ["loading"] = Loading,
            ["percent"] = percent,
            ["max_context"] = maxContext,
            ["images"] = Images,
            ["api_key"] = false,
            ["swap"] = null,
        };
        WriteResponse(stream, 200, "application/json", JsonSerializer.Serialize(obj));
    }

    Task? HandleLoad(NetworkStream stream, string body)
    {
        Interlocked.Increment(ref LoadCalls);
        LastLoadBody = body;

        if (LoadStatus != 200)
        {
            WriteResponse(stream, LoadStatus, "application/json", "{\"error\":\"busy\"}");
            return null;
        }

        // Симуляция загрузки: состояние меняется до ответа, чтобы контроллер
        // гарантированно увидел loading=true при первом же опросе.
        Loading = true;
        Percent = LoadPercentEnabled ? 0 : null;

        if (HoldLoadResponse)
        {
            // Загрузка на сервере идёт, а ответ POST /v1/load удерживается до
            // явного ReleaseLoadResponse() — прогресс должен обновляться параллельно.
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _loadRelease = tcs;
            _ = Task.Run(SimulateLoadAsync);
            return Task.Run(async () =>
            {
                await tcs.Task.ConfigureAwait(false);
                LoadResponseStatusCode = 200;
                WriteResponse(stream, 200, "application/json", "{\"accepted\":true}");
            });
        }

        WriteResponse(stream, 200, "application/json", "{\"accepted\":true}");
        _ = Task.Run(SimulateLoadAsync);
        return null;
    }

    async Task SimulateLoadAsync()
    {
        var steps = 5;
        var stepMs = Math.Max(40, LoadDurationMs / steps);
        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(stepMs);
            if (_cts.IsCancellationRequested) return;
            Percent = LoadPercentEnabled ? i * 100.0 / steps : null;
        }

        Loading = false;
        Loaded = true;
        Percent = null;
    }

    void HandleUnload(NetworkStream stream, string body)
    {
        Interlocked.Increment(ref UnloadCalls);
        LastUnloadBody = body;

        if (UnloadStatus != 200)
        {
            WriteResponse(stream, UnloadStatus, "application/json", "{\"error\":\"request in progress\"}");
            return;
        }

        WriteResponse(stream, 200, "application/json", "{\"accepted\":true}");
        _ = Task.Run(async () =>
        {
            await Task.Delay(120);
            if (_cts.IsCancellationRequested) return;
            Loaded = false;
            Loading = false;
            Percent = null;
        });
    }

    static void WriteResponse(NetworkStream stream, int status, string contentType, string body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var statusText = status switch
        {
            200 => "OK",
            404 => "Not Found",
            409 => "Conflict",
            503 => "Service Unavailable",
            _ => "OK",
        };
        var header =
            $"HTTP/1.1 {status} {statusText}\r\n" +
            $"Content-Type: {contentType}; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        stream.Write(headerBytes, 0, headerBytes.Length);
        stream.Write(bodyBytes, 0, bodyBytes.Length);
        stream.Flush();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _tcp?.Stop(); } catch { }
        _cts.Dispose();
    }
}
