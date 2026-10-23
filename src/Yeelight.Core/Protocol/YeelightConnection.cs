using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Yeelight.Core.Protocol;

public sealed record YeelightConnectionOptions
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Yeelight allows 60 commands/minute per device (outside music mode).</summary>
    public int MaxCommandsPerMinute { get; init; } = 60;
}

public sealed class YeelightException : Exception
{
    public int Code { get; }
    public YeelightException(int code, string message) : base(message) => Code = code;
    public YeelightException(string message, Exception? inner = null) : base(message, inner) { }
}

public interface IYeelightConnection : IAsyncDisposable
{
    bool IsConnected { get; }
    event Action<IReadOnlyDictionary<string, string>>? PropertiesChanged;
    event Action? Disconnected;
    Task ConnectAsync(CancellationToken ct = default);
    Task<IReadOnlyList<string>> SendAsync(string method, IReadOnlyList<object> parameters, CancellationToken ct = default);
}

/// <summary>
/// Async line-based JSON client for the Yeelight LAN protocol. Correlates responses by id,
/// raises lamp notifications and throttles commands to the device rate limit.
/// </summary>
public sealed class YeelightConnection : IYeelightConnection
{
    private readonly string _host;
    private readonly int _port;
    private readonly YeelightConnectionOptions _options;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _pendingLock = new();
    private readonly Queue<DateTime> _sent = new();
    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _readCts;
    private int _nextId;

    public YeelightConnection(string host, int port = 55443, YeelightConnectionOptions? options = null, ILogger? logger = null)
    {
        _host = host;
        _port = port;
        _options = options ?? new YeelightConnectionOptions();
        _logger = logger ?? NullLogger.Instance;
    }

    public bool IsConnected => _client?.Connected == true && _stream is not null;
    public event Action<IReadOnlyDictionary<string, string>>? PropertiesChanged;
    public event Action? Disconnected;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected) return;
            Teardown();

            var client = new TcpClient { NoDelay = true };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.ConnectTimeout);
            try
            {
                await client.ConnectAsync(_host, _port, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                client.Dispose();
                throw new YeelightException($"Cannot connect to {_host}:{_port}", ex);
            }

            _client = client;
            _stream = client.GetStream();
            _readCts = new CancellationTokenSource();
            var stream = _stream;
            var token = _readCts.Token;
            _ = Task.Run(() => ReadLoopAsync(stream, token));
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task<IReadOnlyList<string>> SendAsync(string method, IReadOnlyList<object> parameters, CancellationToken ct = default)
    {
        if (!IsConnected) await ConnectAsync(ct).ConfigureAwait(false);

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock) _pending[id] = tcs;

        try
        {
            var payload = JsonSerializer.Serialize(new { id, method, @params = parameters }) + "\r\n";
            await ThrottleAsync(ct).ConfigureAwait(false);

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var stream = _stream ?? throw new YeelightException("Not connected");
                await stream.WriteAsync(Encoding.UTF8.GetBytes(payload), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                Teardown();
                throw new YeelightException("Send failed", ex);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.ResponseTimeout);
            JsonElement response;
            try
            {
                response = await tcs.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new YeelightException($"Timeout waiting for response to '{method}'");
            }

            if (response.TryGetProperty("error", out var err))
                throw new YeelightException(
                    err.TryGetProperty("code", out var c) ? c.GetInt32() : -1,
                    err.TryGetProperty("message", out var m) ? m.GetString() ?? "error" : "error");

            return response.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Array
                ? result.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.ToString()).ToList()
                : Array.Empty<string>();
        }
        finally
        {
            lock (_pendingLock) _pending.Remove(id);
        }
    }

    private async Task ThrottleAsync(CancellationToken ct)
    {
        if (_options.MaxCommandsPerMinute <= 0) return;
        while (true)
        {
            TimeSpan wait;
            lock (_sent)
            {
                var now = DateTime.UtcNow;
                while (_sent.Count > 0 && now - _sent.Peek() >= TimeSpan.FromMinutes(1)) _sent.Dequeue();
                if (_sent.Count < _options.MaxCommandsPerMinute)
                {
                    _sent.Enqueue(now);
                    return;
                }
                wait = _sent.Peek() + TimeSpan.FromMinutes(1) - now;
            }
            await Task.Delay(wait, ct).ConfigureAwait(false);
        }
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                HandleLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Read loop ended for {Host}", _host);
        }

        if (ReferenceEquals(_stream, stream))
        {
            Teardown();
            Disconnected?.Invoke();
        }
    }

    private void HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id))
            {
                TaskCompletionSource<JsonElement>? tcs;
                lock (_pendingLock) _pending.TryGetValue(id, out tcs);
                tcs?.TrySetResult(root.Clone());
            }
            else if (root.TryGetProperty("method", out var m) && m.GetString() == "props"
                     && root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                var props = p.EnumerateObject().ToDictionary(o => o.Name, o => o.Value.ToString());
                PropertiesChanged?.Invoke(props);
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Invalid JSON from {Host}: {Line}", _host, line);
        }
    }

    private void Teardown()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;
        _stream = null;
        _client?.Dispose();
        _client = null;

        List<TaskCompletionSource<JsonElement>> pending;
        lock (_pendingLock) pending = _pending.Values.ToList();
        foreach (var tcs in pending) tcs.TrySetException(new YeelightException("Connection closed"));
    }

    public ValueTask DisposeAsync()
    {
        Teardown();
        return ValueTask.CompletedTask;
    }
}
