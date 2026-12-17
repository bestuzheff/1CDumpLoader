using System.Globalization;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

/// <summary>Восстановление дампа официальными утилитами PostgreSQL как дочерними процессами.</summary>
public sealed class DumpRestorer
{
    private readonly AppSettings _settings;

    public DumpRestorer(AppSettings settings)
    {
        _settings = settings;
    }

    public string PgRestoreExe => Path.Combine(_settings.PgBin, "pg_restore.exe");
    public string PsqlExe => Path.Combine(_settings.PgBin, "psql.exe");

    private Dictionary<string, string> BuildEnvironment()
    {
        return new Dictionary<string, string>
        {
            ["PGPASSWORD"] = _settings.PgPassword,
            ["LC_MESSAGES"] = "C",
            ["LANGUAGE"] = "C",
            ["PGCONNECT_TIMEOUT"] = "10"
        };
    }

    /// <summary>Проверяет читаемость архива pg_dump до выполнения необратимых шагов.</summary>
    public async Task ValidateArchiveAsync(string backupPath, CancellationToken cancellationToken = default)
    {
        var result = await ProcessRunner.RunAsync(
            PgRestoreExe,
            ["--list", backupPath],
            workingDirectory: _settings.PgBin,
            environment: BuildEnvironment(),
            encoding: ProcessRunner.Utf8,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                "Архив дампа не читается утилитой pg_restore: " + result.ErrorText, new Exception(result.ErrorText));
        }
    }

    /// <summary>Восстанавливает дамп в указанную (уже созданную и пустую) БД.</summary>
    public async Task<string?> RestoreAsync(
        DumpFormat format, string backupPath, string databaseName, CancellationToken cancellationToken = default)
    {
        var port = _settings.PgPort.ToString(CultureInfo.InvariantCulture);
        ProcessResult result;

        if (format == DumpFormat.PgDumpArchive)
        {
            var args = new List<string>
            {
                "--exit-on-error",
                "--no-owner",
                "--no-privileges",
                "--no-password",
                "-h", _settings.PgHost,
                "-p", port,
                "-U", _settings.PgUser,
                "-d", databaseName,
                backupPath
            };

            result = await ProcessRunner.RunAsync(
                PgRestoreExe,
                args,
                workingDirectory: _settings.PgBin,
                environment: BuildEnvironment(),
                encoding: ProcessRunner.Utf8,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "pg_restore завершился с ошибкой: " + result.ErrorText, new Exception(result.ErrorText));
            }
        }
        else
        {
            var args = new List<string>
            {
                "-X",
                "--quiet",
                "--no-password",
                "-h", _settings.PgHost,
                "-p", port,
                "-U", _settings.PgUser,
                "-d", databaseName,
                "-v", "ON_ERROR_STOP=1",
                "-f", backupPath
            };

            result = await ProcessRunner.RunAsync(
                PsqlExe,
                args,
                workingDirectory: _settings.PgBin,
                environment: BuildEnvironment(),
                encoding: ProcessRunner.Utf8,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "psql завершился с ошибкой: " + result.ErrorText, new Exception(result.ErrorText));
            }
        }

        var warning = !string.IsNullOrWhiteSpace(result.StandardError)
            ? RacOutputParser.TrimForMessage(result.StandardError)
            : null;
        return string.IsNullOrWhiteSpace(warning) ? null : warning;
    }
}
