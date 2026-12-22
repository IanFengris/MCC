using System.Diagnostics;
using System.Text;

namespace MccDesktop.Core;

public sealed class MccProcessClient : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly SemaphoreSlim writer = new(1, 1);
    private volatile Process? active;
    private volatile bool stopping;
    private bool disposed;
    private Task completion = Task.CompletedTask;

    public event Action<string>? Output;
    public event Action<string>? Error;
    public event Action<int>? Exited;
    public string? ExecutablePath { get; set; }
    public string SessionId { get; private set; } = "";
    public bool IsRunning => active != null;

    public async Task StartAsync(string directory)
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (IsRunning) return;
            await completion.ConfigureAwait(false);
            directory = Path.GetFullPath(directory);
            var start = new ProcessStartInfo
            {
                FileName = MccFileLocator.FindExecutable(directory, ExecutablePath),
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(MccFileLocator.Configuration);
            start.ArgumentList.Add("BasicIO-NoColor");
            SessionId = Guid.NewGuid().ToString("N");
            start.Environment["MCC_GUI_SESSION"] = SessionId;
            var child = Process.Start(start) ?? throw new InvalidOperationException("MCC konnte nicht starten.");
            stopping = false;
            active = child;
            completion = Task.Run(() => MonitorAsync(child));
        }
        finally { lifecycle.Release(); }
    }

    private async Task MonitorAsync(Process child)
    {
        using var drain = new CancellationTokenSource();
        Task stdout = ReadAsync(child.StandardOutput, line => Output?.Invoke(line), drain.Token);
        Task stderr = ReadAsync(child.StandardError, line => Error?.Invoke(line), drain.Token);
        await child.WaitForExitAsync().ConfigureAwait(false);
        int code = child.ExitCode;
        // A browser launched by MCC might keep an inherited pipe open.
        drain.CancelAfter(TimeSpan.FromSeconds(1));
        try { await Task.WhenAll(stdout, stderr).ConfigureAwait(false); }
        catch (OperationCanceledException) when (drain.IsCancellationRequested) { }
        catch (IOException error) { Error?.Invoke(error.Message); }
        finally
        {
            active = null;
            child.Dispose();
            Exited?.Invoke(code);
        }
    }

    private static async Task ReadAsync(StreamReader stream, Action<string> publish, CancellationToken token)
    {
        char[] chunk = new char[4096];
        var buffer = new StringBuilder();
        while (await stream.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false) is int count && count > 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (chunk[i] is '\r' or '\n')
                {
                    if (buffer.Length > 0) publish(buffer.ToString());
                    buffer.Clear();
                }
                else if (buffer.Length < 65536) buffer.Append(chunk[i]);
            }
            // Some prompts wait for input without writing a newline.
            if (buffer.Length is > 0 and < 1024 && buffer[^1] is ':' or '.' or ' ' &&
                MccOutputParser.Parse(buffer.ToString()) is MccSignal.Prompt or MccSignal.Password)
            {
                publish(buffer.ToString());
                buffer.Clear();
            }
        }
        if (buffer.Length > 0) publish(buffer.ToString());
    }

    public Task SendAsync(string input)
    {
        if (input.IndexOfAny(['\r', '\n', '\0']) >= 0)
            throw new ArgumentException("Nur eine einzelne Eingabe ist erlaubt.", nameof(input));
        var child = active ?? throw new InvalidOperationException("MCC ist nicht gestartet.");
        return WriteAsync(child, input, false);
    }

    private async Task WriteAsync(Process child, string input, bool shutdown)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await writer.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            if (active != child || (stopping && !shutdown))
                throw new InvalidOperationException("Die MCC-Sitzung wurde beendet.");
            var pipe = child.StandardInput;
            await pipe.WriteLineAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            var child = active;
            if (child == null) return;
            stopping = true;
            try { await WriteAsync(child, "/exit", true).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                if (active == child) Error?.Invoke($"MCC reagiert nicht: {error.Message}");
            }
            try { await completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                // Only terminate the process we started, never the sign-in browser.
                try { child.Kill(); }
                catch (InvalidOperationException) when (active != child) { }
                await completion.ConfigureAwait(false);
            }
        }
        finally { lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        await StopAsync().ConfigureAwait(false);
    }
}
