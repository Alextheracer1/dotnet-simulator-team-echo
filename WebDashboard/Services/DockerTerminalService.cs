using System.Buffers.Binary;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace WebDashboard.Services;

/// <summary>
/// Streams interactive bidirectional terminal sessions between browser WebSockets and
/// managed Energy Twin Docker containers over the mounted Docker Engine Unix socket.
/// Supports both container attach (App Console / Spectre.Console TUI) and exec (/bin/sh).
/// </summary>
public sealed class DockerTerminalService
{
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    private readonly DockerContainerService _docker;
    private readonly ILogger<DockerTerminalService> _logger;

    public DockerTerminalService(
        DockerContainerService docker,
        ILogger<DockerTerminalService> logger)
    {
        _docker = docker;
        _logger = logger;
    }

    public async Task HandleTerminalWebSocketAsync(
        WebSocket webSocket,
        string idOrName,
        string mode,
        int initialCols,
        int initialRows,
        CancellationToken requestAborted)
    {
        var normalizedMode = string.Equals(mode, "exec", StringComparison.OrdinalIgnoreCase)
            ? "exec"
            : "attach";

        var target = await _docker.ResolveManagedContainerAsync(idOrName, requestAborted).ConfigureAwait(false);
        if (target is null)
        {
            await SendMetaAndCloseAsync(
                webSocket,
                error: $"Managed container '{idOrName}' was not found.",
                closeReason: "Container not found",
                requestAborted).ConfigureAwait(false);
            return;
        }

        if (target.State != "running" || string.IsNullOrWhiteSpace(target.Id))
        {
            await SendMetaAndCloseAsync(
                webSocket,
                error: $"Container '{target.DisplayName}' is currently {target.State}. Activate or start it first.",
                closeReason: "Container not running",
                requestAborted).ConfigureAwait(false);
            return;
        }

        if (!File.Exists(_docker.SocketPath))
        {
            await SendMetaAndCloseAsync(
                webSocket,
                error: $"Docker socket not found at '{_docker.SocketPath}'.",
                closeReason: "Docker unavailable",
                requestAborted).ConfigureAwait(false);
            return;
        }

        string? execId = null;
        bool isTty;
        bool canWriteStdin;

        if (normalizedMode == "exec")
        {
            execId = await _docker.CreateExecSessionAsync(target.Id, ["/bin/sh"], requestAborted).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(execId))
            {
                await SendMetaAndCloseAsync(
                    webSocket,
                    error: $"Could not start '/bin/sh' inside '{target.DisplayName}'. The container image may not include a POSIX shell.",
                    closeReason: "Exec unavailable",
                    requestAborted).ConfigureAwait(false);
                return;
            }

            isTty = true;
            canWriteStdin = true;
        }
        else
        {
            var ttyInfo = await _docker.InspectContainerTtyAsync(target.Id, requestAborted).ConfigureAwait(false);
            isTty = ttyInfo?.Tty ?? target.HasTty;
            canWriteStdin = ttyInfo?.OpenStdin ?? isTty;
        }

        using var unixSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await unixSocket.ConnectAsync(new UnixDomainSocketEndPoint(_docker.SocketPath), requestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await SendMetaAndCloseAsync(
                webSocket,
                error: $"Failed to connect to Docker socket: {ex.Message}",
                closeReason: "Docker socket error",
                requestAborted).ConfigureAwait(false);
            return;
        }

        await using var dockerStream = new NetworkStream(unixSocket, ownsSocket: false);

        try
        {
            var (statusCode, statusLine, leftover) = normalizedMode == "exec"
                ? await SendExecStartUpgradeAsync(dockerStream, execId!, requestAborted).ConfigureAwait(false)
                : await SendAttachUpgradeAsync(dockerStream, target.Id, canWriteStdin, requestAborted).ConfigureAwait(false);

            if (statusCode is not (101 or 200))
            {
                var bodyHint = leftover.Length > 0 ? $" ({Encoding.UTF8.GetString(leftover).Trim()})" : string.Empty;
                await SendMetaAndCloseAsync(
                    webSocket,
                    error: $"Docker {normalizedMode} failed: {statusLine}{bodyHint}",
                    closeReason: "Docker upgrade rejected",
                    requestAborted).ConfigureAwait(false);
                return;
            }

            // Notify client about negotiated session capabilities
            await SendJsonAsync(webSocket, new
            {
                type = "meta",
                containerId = target.Id,
                containerName = target.DisplayName,
                serviceName = target.ServiceName,
                category = target.Category,
                mode = normalizedMode,
                tty = isTty,
                openStdin = canWriteStdin
            }, requestAborted).ConfigureAwait(false);

            // Resize TTY right away so Spectre.Console / shell gets accurate terminal dimensions
            if (isTty && initialCols > 0 && initialRows > 0)
            {
                if (normalizedMode == "exec")
                    await _docker.ResizeExecTtyAsync(execId!, initialCols, initialRows, requestAborted).ConfigureAwait(false);
                else
                    await _docker.ResizeContainerTtyAsync(target.Id, initialCols, initialRows, requestAborted).ConfigureAwait(false);
            }

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            var ct = sessionCts.Token;

            var dockerToWs = PumpDockerToWebSocketAsync(dockerStream, webSocket, isTty, leftover, ct);
            var wsToDocker = PumpWebSocketToDockerAsync(
                webSocket,
                dockerStream,
                target.Id,
                execId,
                normalizedMode,
                isTty,
                canWriteStdin,
                ct);

            await Task.WhenAny(dockerToWs, wsToDocker).ConfigureAwait(false);
            sessionCts.Cancel();

            try { unixSocket.Shutdown(SocketShutdown.Both); } catch { }
            try { await Task.WhenAll(dockerToWs, wsToDocker).ConfigureAwait(false); } catch { }

            if (webSocket.State == WebSocketState.Open)
            {
                await webSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Session ended",
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException ex)
        {
            _logger.LogDebug(ex, "Terminal WebSocket closed unexpectedly for {Container}.", target.Name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Terminal session error for {Container}.", target.Name);
            await SendMetaAndCloseAsync(webSocket, error: ex.Message, closeReason: "Terminal error", CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<(int StatusCode, string StatusLine, byte[] Leftover)> SendAttachUpgradeAsync(
        Stream stream,
        string containerId,
        bool attachStdin,
        CancellationToken ct)
    {
        var stdinFlag = attachStdin ? "1" : "0";
        var request =
            $"POST /containers/{Uri.EscapeDataString(containerId)}/attach?stream=1&stdin={stdinFlag}&stdout=1&stderr=1&logs=1 HTTP/1.1\r\n" +
            "Host: localhost\r\n" +
            "Connection: Upgrade\r\n" +
            "Upgrade: tcp\r\n" +
            "Content-Length: 0\r\n" +
            "\r\n";

        var bytes = Encoding.ASCII.GetBytes(request);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        return await ReadHttpUpgradeResponseAsync(stream, ct).ConfigureAwait(false);
    }

    private static async Task<(int StatusCode, string StatusLine, byte[] Leftover)> SendExecStartUpgradeAsync(
        Stream stream,
        string execId,
        CancellationToken ct)
    {
        const string body = "{\"Detach\":false,\"Tty\":true}";
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var request =
            $"POST /exec/{Uri.EscapeDataString(execId)}/start HTTP/1.1\r\n" +
            "Host: localhost\r\n" +
            "Connection: Upgrade\r\n" +
            "Upgrade: tcp\r\n" +
            "Content-Type: application/json\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "\r\n";

        var headerBytes = Encoding.ASCII.GetBytes(request);
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        return await ReadHttpUpgradeResponseAsync(stream, ct).ConfigureAwait(false);
    }

    private static async Task<(int StatusCode, string StatusLine, byte[] Leftover)> ReadHttpUpgradeResponseAsync(
        Stream stream,
        CancellationToken ct)
    {
        var headerBuffer = new List<byte>(1024);
        var chunk = new byte[1024];

        while (headerBuffer.Count < 16384)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                break;

            for (var i = 0; i < read; i++)
                headerBuffer.Add(chunk[i]);

            var arr = headerBuffer.ToArray();
            if (TryParseHttpUpgradeHeader(arr, out var headerEndOffset, out var statusCode, out var statusLine))
            {
                var leftoverLen = arr.Length - headerEndOffset;
                var leftover = leftoverLen > 0 ? arr.AsSpan(headerEndOffset, leftoverLen).ToArray() : [];
                return (statusCode, statusLine, leftover);
            }
        }

        return (0, "Incomplete HTTP upgrade response from Docker Engine", []);
    }

    /// <summary>
    /// Parses an HTTP/1.1 upgrade response header and locates the first byte of the hijacked stream payload.
    /// </summary>
    public static bool TryParseHttpUpgradeHeader(
        ReadOnlySpan<byte> buffer,
        out int headerEndOffset,
        out int statusCode,
        out string statusLine)
    {
        headerEndOffset = -1;
        statusCode = 0;
        statusLine = string.Empty;

        var idx = buffer.IndexOf(HeaderTerminator);
        if (idx < 0)
            return false;

        headerEndOffset = idx + HeaderTerminator.Length;
        var headerText = Encoding.ASCII.GetString(buffer[..idx]);
        var firstCrLf = headerText.IndexOf("\r\n", StringComparison.Ordinal);
        statusLine = firstCrLf >= 0 ? headerText[..firstCrLf] : headerText;

        var parts = statusLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && int.TryParse(parts[1], out var parsedCode))
        {
            statusCode = parsedCode;
        }

        return true;
    }

    private static async Task PumpDockerToWebSocketAsync(
        Stream dockerStream,
        WebSocket webSocket,
        bool isTty,
        byte[] initialLeftover,
        CancellationToken ct)
    {
        var demuxer = isTty ? null : new DockerStreamDemuxer();

        if (initialLeftover.Length > 0)
        {
            await ForwardDockerChunkAsync(webSocket, initialLeftover, initialLeftover.Length, demuxer, ct).ConfigureAwait(false);
        }

        var buffer = new byte[8192];
        while (!ct.IsCancellationRequested && webSocket.State == WebSocketState.Open)
        {
            int read;
            try
            {
                read = await dockerStream.ReadAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (read == 0)
                break;

            await ForwardDockerChunkAsync(webSocket, buffer, read, demuxer, ct).ConfigureAwait(false);
        }
    }

    private static async Task ForwardDockerChunkAsync(
        WebSocket webSocket,
        byte[] rawBuffer,
        int length,
        DockerStreamDemuxer? demuxer,
        CancellationToken ct)
    {
        if (webSocket.State != WebSocketState.Open || length <= 0)
            return;

        if (demuxer is null)
        {
            await webSocket.SendAsync(
                new ArraySegment<byte>(rawBuffer, 0, length),
                WebSocketMessageType.Binary,
                endOfMessage: true,
                ct).ConfigureAwait(false);
            return;
        }

        var output = demuxer.Feed(rawBuffer.AsSpan(0, length));
        if (output.Length > 0)
        {
            var normalized = NormalizeBareNewlinesForTerminal(output);
            await webSocket.SendAsync(
                new ArraySegment<byte>(normalized),
                WebSocketMessageType.Binary,
                endOfMessage: true,
                ct).ConfigureAwait(false);
        }
    }

    private async Task PumpWebSocketToDockerAsync(
        WebSocket webSocket,
        Stream dockerStream,
        string containerId,
        string? execId,
        string mode,
        bool isTty,
        bool canWriteStdin,
        CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var messageBuffer = new MemoryStream();

        while (!ct.IsCancellationRequested && webSocket.State == WebSocketState.Open)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await webSocket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (WebSocketException)
            {
                break;
            }

            if (result.MessageType == WebSocketMessageType.Close)
                break;

            messageBuffer.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
                continue;

            var payload = messageBuffer.ToArray();
            messageBuffer.SetLength(0);

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                if (canWriteStdin && payload.Length > 0)
                {
                    await dockerStream.WriteAsync(payload, ct).ConfigureAwait(false);
                    await dockerStream.FlushAsync(ct).ConfigureAwait(false);
                }
                continue;
            }

            if (result.MessageType == WebSocketMessageType.Text)
            {
                await HandleClientTextMessageAsync(
                    payload,
                    dockerStream,
                    containerId,
                    execId,
                    mode,
                    isTty,
                    canWriteStdin,
                    ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientTextMessageAsync(
        byte[] payload,
        Stream dockerStream,
        string containerId,
        string? execId,
        string mode,
        bool isTty,
        bool canWriteStdin,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;

            if (string.Equals(type, "input", StringComparison.OrdinalIgnoreCase))
            {
                if (!canWriteStdin)
                    return;

                var data = root.TryGetProperty("data", out var dProp) ? dProp.GetString() : null;
                if (!string.IsNullOrEmpty(data))
                {
                    var bytes = Encoding.UTF8.GetBytes(data);
                    await dockerStream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await dockerStream.FlushAsync(ct).ConfigureAwait(false);
                }
            }
            else if (string.Equals(type, "resize", StringComparison.OrdinalIgnoreCase) && isTty)
            {
                var cols = root.TryGetProperty("cols", out var cProp) ? cProp.GetInt32() : 0;
                var rows = root.TryGetProperty("rows", out var rProp) ? rProp.GetInt32() : 0;
                if (cols > 0 && rows > 0)
                {
                    if (mode == "exec" && !string.IsNullOrWhiteSpace(execId))
                        await _docker.ResizeExecTtyAsync(execId, cols, rows, ct).ConfigureAwait(false);
                    else
                        await _docker.ResizeContainerTtyAsync(containerId, cols, rows, ct).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // Ignore malformed client control frames
        }
    }

    private static async Task SendJsonAsync(WebSocket webSocket, object payload, CancellationToken ct)
    {
        if (webSocket.State != WebSocketState.Open)
            return;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await webSocket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    private static async Task SendMetaAndCloseAsync(WebSocket webSocket, string error, string closeReason, CancellationToken ct)
    {
        try
        {
            if (webSocket.State == WebSocketState.Open)
            {
                await SendJsonAsync(webSocket, new { type = "error", message = error }, ct).ConfigureAwait(false);
                await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, closeReason, ct).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// Converts bare LF (\n) to CRLF (\r\n) for non-TTY container streams so xterm.js renders lines cleanly.
    /// </summary>
    public static byte[] NormalizeBareNewlinesForTerminal(ReadOnlySpan<byte> input)
    {
        using var ms = new MemoryStream(input.Length + 32);
        byte prev = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var b = input[i];
            if (b == (byte)'\n' && prev != (byte)'\r')
            {
                ms.WriteByte((byte)'\r');
            }
            ms.WriteByte(b);
            prev = b;
        }
        return ms.ToArray();
    }

    /// <summary>
    /// Incremental demultiplexer for Docker Engine non-TTY 8-byte framed stdout/stderr streams.
    /// </summary>
    public sealed class DockerStreamDemuxer
    {
        private readonly List<byte> _pending = [];

        public byte[] Feed(ReadOnlySpan<byte> chunk)
        {
            for (var i = 0; i < chunk.Length; i++)
                _pending.Add(chunk[i]);

            using var output = new MemoryStream();
            Span<byte> lenBytes = stackalloc byte[4];
            var offset = 0;

            while (offset + 8 <= _pending.Count)
            {
                var streamType = _pending[offset];
                var validHeader = streamType is 0 or 1 or 2 &&
                                  _pending[offset + 1] == 0 &&
                                  _pending[offset + 2] == 0 &&
                                  _pending[offset + 3] == 0;

                if (!validHeader)
                {
                    // Fallback: raw passthrough if container emitted unframed bytes
                    for (var i = offset; i < _pending.Count; i++)
                        output.WriteByte(_pending[i]);
                    offset = _pending.Count;
                    break;
                }

                lenBytes[0] = _pending[offset + 4];
                lenBytes[1] = _pending[offset + 5];
                lenBytes[2] = _pending[offset + 6];
                lenBytes[3] = _pending[offset + 7];
                var frameLen = (int)BinaryPrimitives.ReadUInt32BigEndian(lenBytes);
                if (frameLen < 0 || offset + 8 + frameLen > _pending.Count)
                {
                    // Wait for more bytes to complete the current frame
                    break;
                }

                offset += 8;
                for (var i = 0; i < frameLen; i++)
                    output.WriteByte(_pending[offset + i]);
                offset += frameLen;
            }

            if (offset > 0)
            {
                _pending.RemoveRange(0, offset);
            }

            return output.ToArray();
        }
    }
}
