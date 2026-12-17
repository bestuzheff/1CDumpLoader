using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OneCDumpLoader.Core.Services;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    public string ErrorText
    {
        get
        {
            var text = !string.IsNullOrWhiteSpace(StandardError) ? StandardError : StandardOutput;
            text = RacOutputParser.TrimForMessage(text);
            return text.Length > 0 ? text : $"процесс завершился с кодом {ExitCode}";
        }
    }
}

public static class ProcessRunner
{
    static ProcessRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Кодировка консольных утилит 1С на этой машине (OEM, для ru-RU — CP866).</summary>
    public static Encoding OemEncoding
    {
        get
        {
            try
            {
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            }
            catch
            {
                return Encoding.UTF8;
            }
        }
    }

    public static Encoding Utf8 => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null,
        Encoding? encoding = null,
        CancellationToken cancellationToken = default)
    {
        var enc = encoding ?? OemEncoding;

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = enc,
            StandardErrorEncoding = enc,
            WorkingDirectory = workingDirectory ?? ""
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        if (environment != null)
        {
            foreach (var kv in environment)
                psi.Environment[kv.Key] = kv.Value;
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                lock (stdout)
                    stdout.AppendLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                lock (stderr)
                    stderr.AppendLine(e.Data);
            }
        };

        process.Start();
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Процесс мог успеть завершиться — это не ошибка.
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            // Дать асинхронным обработчикам потока дочитать буферы.
            process.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // игнорируем — отменяем максимально мягко
            }
            throw;
        }

        string outText, errText;
        lock (stdout)
            outText = stdout.ToString();
        lock (stderr)
            errText = stderr.ToString();

        return new ProcessResult(process.ExitCode, outText, errText);
    }

    public static string QuoteForLog(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";
        return value.IndexOfAny([' ', '\t', '"']) >= 0 ? "\"" + value.Replace("\"", "\\\"") + "\"" : value;
    }
}
