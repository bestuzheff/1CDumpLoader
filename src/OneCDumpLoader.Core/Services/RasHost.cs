using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace OneCDumpLoader.Core.Services;

/// <summary>
/// Локальный сервер администрирования 1С (RAS). В платформе 8.5 он запускается в режиме
/// приложения командой: ras.exe cluster --port=1545 localhost:1540.
/// Если порт уже занят работающим RAS, программа использует его и не останавливает.
/// </summary>
public sealed class RasHost : IDisposable
{
    private readonly string _binDir;
    private readonly string _agentAddress;
    private readonly int _port;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Process? _process;
    private StringBuilder? _processOutput;
    private bool _disposed;

    public RasHost(string binDir, string agentAddress, int port, Action<string>? log = null)
    {
        _binDir = binDir;
        _agentAddress = agentAddress;
        _port = port;
        _log = log;
    }

    /// <summary>true, если процесс RAS запущен этой программой.</summary>
    public bool OwnsProcess => _process is { HasExited: false };

    /// <summary>Гарантирует, что RAS принимает подключения на localhost:_port.</summary>
    public async Task<bool> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await IsPortOpenAsync(_port, 400, cancellationToken).ConfigureAwait(false))
                return false;

            if (_process is { HasExited: false } alreadyStarted)
            {
                // Процесс уже запущен, просто ждём открытия порта.
                if (await WaitForPortAsync(alreadyStarted, TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false))
                    return true;
            }

            if (_process != null)
            {
                try { _process.Dispose(); } catch { }
                _process = null;
            }

            var exe = Path.Combine(_binDir, "ras.exe");
            if (!File.Exists(exe))
                throw new FileNotFoundException($"Не найден ras.exe: {exe}", exe);

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = _binDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = ProcessRunner.OemEncoding,
                StandardErrorEncoding = ProcessRunner.OemEncoding
            };
            // Синтаксис платформы 8.5: ras cluster --port=<port> <адрес агента кластера>.
            psi.ArgumentList.Add("cluster");
            psi.ArgumentList.Add($"--port={_port}");
            psi.ArgumentList.Add(_agentAddress);

            var output = new StringBuilder();
            var process = new Process { StartInfo = psi };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    AppendOutput(output, e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    AppendOutput(output, e.Data);
            };

            _processOutput = output;
            _log?.Invoke($"Запуск RAS: ras.exe cluster --port={_port} {_agentAddress}");
            process.Start();
            _process = process;

            try { process.StandardInput.Close(); } catch { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (await WaitForPortAsync(process, TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false))
            {
                _log?.Invoke($"RAS запущен и слушает порт {_port} (PID {process.Id}).");
                return true;
            }

            var tail = GetOutputTail(output);
            var exited = process.HasExited;
            var exitText = exited ? $" Процесс завершился с кодом {process.ExitCode}." : "";
            await StopOwnedProcessAsync().ConfigureAwait(false);
            throw new InvalidOperationException(
                exited
                    ? $"Не удалось запустить RAS.{exitText} {tail}".Trim()
                    : $"RAS не начал принимать подключения на порту {_port} за 20 секунд. {tail}".Trim());
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitForPortAsync(Process process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                // Дождаться вычитывания потоков вывода.
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                process.WaitForExit();
                return false;
            }

            if (await IsPortOpenAsync(_port, 300, cancellationToken).ConfigureAwait(false))
                return true;

            await Task.Delay(180, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    private static void AppendOutput(StringBuilder sb, string line)
    {
        lock (sb)
        {
            sb.AppendLine(line);
            if (sb.Length > 24000)
                sb.Remove(0, sb.Length - 16000);
        }
    }

    private static string GetOutputTail(StringBuilder? sb)
    {
        if (sb == null)
            return "";
        string text;
        lock (sb)
            text = sb.ToString().Trim();
        if (text.Length == 0)
            return "";
        return text.Length <= 1200 ? text : "…" + text[^1200..];
    }

    private async Task StopOwnedProcessAsync()
    {
        var process = _process;
        _process = null;
        if (process == null)
            return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // процесс мог уже завершиться
        }
        finally
        {
            process.Dispose();
        }
    }

    private static async Task<bool> IsPortOpenAsync(int port, int timeoutMs, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutMs);
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        var process = _process;
        _process = null;
        if (process != null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
            }
            catch
            {
                // игнорируем ошибки остановки при выходе
            }
            finally
            {
                process.Dispose();
            }
        }
        _gate.Dispose();
    }
}
