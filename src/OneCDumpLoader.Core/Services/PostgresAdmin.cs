using System.Data;
using System.Globalization;
using System.Net.Sockets;
using Npgsql;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

public sealed record PgServerInfo(string Version, string CurrentDatabase, string CurrentUser);

public sealed record DropDatabaseResult(bool Existed, int TerminatedSessions);

/// <summary>Административные операции над базами PostgreSQL через Npgsql.</summary>
public sealed class PostgresAdmin
{
    private readonly AppSettings _settings;

    public PostgresAdmin(AppSettings settings)
    {
        _settings = settings;
    }

    private NpgsqlConnectionStringBuilder Builder(string database)
    {
        return new NpgsqlConnectionStringBuilder
        {
            Host = _settings.PgHost,
            Port = _settings.PgPort,
            Username = _settings.PgUser,
            Password = _settings.PgPassword,
            Database = database,
            Pooling = false,
            Timeout = 10,
            CommandTimeout = 0,
            ApplicationName = "1CDumpLoader"
        };
    }

    private string ConnectionString(string database) => Builder(database).ConnectionString;

    public async Task<PgServerInfo> CheckConnectionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(ConnectionString(_settings.MaintenanceDatabase));
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT current_setting('server_version'), current_database(), current_user", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return new PgServerInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }
        catch (Exception ex) when (ex is NpgsqlException or SocketException or TimeoutException)
        {
            throw new InvalidOperationException(
                $"Не удалось подключиться к PostgreSQL {_settings.PgHost}:{_settings.PgPort} " +
                $"(служебная БД «{_settings.MaintenanceDatabase}», пользователь «{_settings.PgUser}»): {ex.Message}", ex);
        }
    }

    public async Task<List<string>> ListDatabasesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(_settings.MaintenanceDatabase));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT datname FROM pg_database WHERE datallowconn AND NOT datistemplate ORDER BY datname", connection);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(reader.GetString(0));
        return result;
    }

    public async Task<DbMetadata?> GetMetadataAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(_settings.MaintenanceDatabase));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = new NpgsqlCommand(
            "SELECT d.*, pg_encoding_to_char(d.encoding) AS encoding_name, " +
            "pg_get_userbyid(d.datdba) AS owner_name FROM pg_database d WHERE d.datname = @name", connection);
        command.Parameters.AddWithValue("name", databaseName);
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;

        string? Get(string column)
        {
            try
            {
                var ordinal = reader.GetOrdinal(column);
                if (reader.IsDBNull(ordinal))
                    return null;
                return Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
        }

        return new DbMetadata(
            databaseName,
            Get("encoding_name") ?? "UTF8",
            Get("datcollate") ?? "",
            Get("datctype") ?? "",
            (Get("datlocprovider") ?? "").Trim().ToLowerInvariant(),
            Get("daticulocale"),
            Get("daticurules"),
            Get("owner_name") ?? "");
    }

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection connection, string databaseName, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)", connection);
        command.Parameters.AddWithValue("name", databaseName);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is bool b && b;
    }

    /// <summary>
    /// Завершает сессии целевой БД и удаляет её (DROP DATABASE ... WITH (FORCE)).
    /// Служебная БД, к которой подключён сам инструмент, никогда не выбирается целью.
    /// </summary>
    public async Task<DropDatabaseResult> DropDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(_settings.MaintenanceDatabase));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        if (!await ExistsAsync(connection, databaseName, cancellationToken).ConfigureAwait(false))
            return new DropDatabaseResult(false, 0);

        var terminated = 0;
        await using (var terminate = new NpgsqlCommand(
                         "SELECT count(*) FROM (SELECT pg_terminate_backend(pid) FROM pg_stat_activity " +
                         "WHERE datname = @name AND pid <> pg_backend_pid()) AS terminated", connection))
        {
            terminate.Parameters.AddWithValue("name", databaseName);
            var value = await terminate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            terminated = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        // Дать серверу завершить освобождение слотов; FORCE дополнительно страхует от гонки.
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        await using (var drop = new NpgsqlCommand(
                         "DROP DATABASE " + DatabaseSqlBuilder.QuoteIdentifier(databaseName) + " WITH (FORCE)", connection))
        {
            await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (await ExistsAsync(connection, databaseName, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"База данных «{databaseName}» всё ещё существует после DROP DATABASE.");

        return new DropDatabaseResult(true, terminated);
    }

    public async Task CreateDatabaseAsync(
        string databaseName, DbMetadata? sourceMetadata, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(_settings.MaintenanceDatabase));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        if (await ExistsAsync(connection, databaseName, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"База данных «{databaseName}» уже существует — создание отменено.");

        var sql = DatabaseSqlBuilder.BuildCreateDatabase(databaseName, _settings.PgUser, sourceMetadata);
        await using (var create = new NpgsqlCommand(sql, connection))
        {
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!await ExistsAsync(connection, databaseName, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException($"База данных «{databaseName}» не появилась после CREATE DATABASE.");
    }

    public async Task<long> CountUserTablesAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(databaseName));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT count(*)::bigint FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE c.relkind IN ('r','p') AND n.nspname NOT IN ('pg_catalog','information_schema') " +
            "AND n.nspname NOT LIKE 'pg_toast%' AND n.nspname NOT LIKE 'pg_temp_%'", connection);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }
}
