using System.Globalization;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

public sealed record DumpCreationResult(string FilePath, long SizeBytes, string? Warnings);

/// <summary>Ручное создание дампа базы PostgreSQL через pg_dump.exe.</summary>
public sealed class DumpCreator
{
    private readonly AppSettings _settings;

    public DumpCreator(AppSettings settings)
    {
        _settings = settings;
    }

    public string PgDumpExe => Path.Combine(_settings.PgBin, "pg_dump.exe");

    private static Dictionary<string, string> BuildEnvironment(string password)
    {
        return new Dictionary<string, string>
        {
            ["PGPASSWORD"] = password,
            ["LC_MESSAGES"] = "C",
            ["LANGUAGE"] = "C",
            ["PGCONNECT_TIMEOUT"] = "10"
        };
    }

    /// <summary>
    /// Снимает полный дамп базы: custom-архив (pg_restore) или plain SQL (psql).
    /// Пишет во временный файл рядом с целевым и переименовывает только после успеха,
    /// поэтому существующий файл не портится при ошибке или отмене.
    /// </summary>
    public async Task<DumpCreationResult> CreateAsync(
        string databaseName,
        string outputPath,
        DumpFormat format,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
            throw new ArgumentException("Не указано имя базы данных для дампа.", nameof(databaseName));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Не указан путь к файлу дампа.", nameof(outputPath));
        if (!File.Exists(PgDumpExe))
            throw new FileNotFoundException($"Не найден pg_dump.exe: {PgDumpExe}", PgDumpExe);

        var finalPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(finalPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Папка для дампа не найдена: {directory}");

        var tempPath = finalPath + ".part-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var port = _settings.PgPort.ToString(CultureInfo.InvariantCulture);
            var args = new List<string>
            {
                "-h", _settings.PgHost,
                "-p", port,
                "-U", _settings.PgUser,
                "--no-password",
                format == DumpFormat.PgDumpArchive ? "--format=custom" : "--format=plain",
                "--file", tempPath,
                databaseName
            };

            ProcessResult result;
            try
            {
                result = await ProcessRunner.RunAsync(
                    PgDumpExe,
                    args,
                    workingDirectory: _settings.PgBin,
                    environment: BuildEnvironment(_settings.PgPassword),
                    encoding: ProcessRunner.Utf8,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }

            if (result.ExitCode != 0)
            {
                TryDelete(tempPath);
                throw new InvalidOperationException(
                    "pg_dump завершился с ошибкой: " + result.ErrorText, new Exception(result.ErrorText));
            }

            var tempInfo = new FileInfo(tempPath);
            if (!tempInfo.Exists || tempInfo.Length == 0)
            {
                TryDelete(tempPath);
                throw new InvalidOperationException(
                    "pg_dump завершился без ошибки, но файл дампа пуст или не создан.");
            }

            try
            {
                File.Move(tempPath, finalPath, overwrite: true);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }

            var warnings = string.IsNullOrWhiteSpace(result.StandardError)
                ? null
                : RacOutputParser.TrimForMessage(result.StandardError);
            return new DumpCreationResult(finalPath, new FileInfo(finalPath).Length, warnings);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Временный файл не должен маскировать исходную ошибку.
        }
    }
}
