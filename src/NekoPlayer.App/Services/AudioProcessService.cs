using Microsoft.Extensions.Logging;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace WinUIMusicPlayer.Services;

public sealed class AudioProcessService(ILogger<AudioProcessService> logger) : IDisposable
{
    private Process? _process;
    public void Start()
    {
        if (_process is not null) return;
        string path = Path.Combine(AppContext.BaseDirectory, "AudioPlayer.exe");
        var process = Process.Start(new ProcessStartInfo(path)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("Unable to start audio player");

        _process = process;
        try
        {
            process.ErrorDataReceived += OnErrorDataReceived;
            process.BeginErrorReadLine();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OnErrorDataReceived(object sender, DataReceivedEventArgs args)
    {
        if (ClassifyNetworkDiagnostic(args.Data) is { } diagnostic)
            logger.LogWarning("音频引擎网络诊断: {Issue}, HTTP 状态码={HttpStatus}", diagnostic.Issue, diagnostic.HttpStatus);
    }

    // FFmpeg 可能在原始诊断中附带签名 URL。只转录已识别的固定事件和数字状态码。
    internal static (string Issue, int? HttpStatus)? ClassifyNetworkDiagnostic(string? line)
    {
        if (line is null || !line.StartsWith('[')) return null;
        int end = line.IndexOf("] ", StringComparison.Ordinal);
        if (end < 0) return null;

        var component = line.AsSpan(0, end);
        if (!component.StartsWith("[http", StringComparison.Ordinal)
            && !component.StartsWith("[tls ", StringComparison.Ordinal)
            && !component.StartsWith("[tcp ", StringComparison.Ordinal)) return null;

        var message = line.AsSpan(end + 2);
        const string httpError = "HTTP error ";
        if (message.StartsWith(httpError, StringComparison.OrdinalIgnoreCase))
        {
            var status = message[httpError.Length..];
            int? code = status.Length >= 3
                && int.TryParse(status[..3], NumberStyles.None, CultureInfo.InvariantCulture, out int parsed)
                && parsed is >= 100 and <= 599 ? parsed : null;
            return ("HttpError", code);
        }
        if (message.StartsWith("Stream ends prematurely", StringComparison.OrdinalIgnoreCase))
            return ("PrematureHttpEnd", null);
        if (message.StartsWith("Will reconnect", StringComparison.OrdinalIgnoreCase))
            return ("HttpReconnect", null);
        if (message.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || message.Contains("timeout", StringComparison.OrdinalIgnoreCase))
            return ("NetworkTimeout", null);
        if (component.StartsWith("[tls ", StringComparison.Ordinal))
            return ("TlsError", null);
        if (message.StartsWith("Connection to ", StringComparison.OrdinalIgnoreCase)
            && message.Contains("failed", StringComparison.OrdinalIgnoreCase))
            return ("ConnectFailed", null);
        return null;
    }

    public void Dispose()
    {
        var process = _process;
        _process = null;
        if (process is null) return;
        process.ErrorDataReceived -= OnErrorDataReceived;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        finally { process.Dispose(); }
    }
}
