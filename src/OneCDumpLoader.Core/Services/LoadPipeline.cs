using System.Text;
using Npgsql;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

/// <summary>
/// Последовательность загрузки базы:
///   0. проверки и подготовка (ничего не изменяет);
///   1. удаление регистрации ИБ из кластера 1С (без удаления БД);
///   2. удаление БД в PostgreSQL, если она осталась;
///   3. создание БД и восстановление дампа;
///   4. регистрация ИБ в кластере 1С.
/// Каждый шаг идемпотентен по состоянию: если предыдущая попытка уже его выполнила,
/// шаг будет пропущен или повторён безопасно.
/// </summary>
public sealed class LoadPipeline
{
    private readonly AppSettings _settings;
    private readonly RacClient _rac;
    private readonly PostgresAdmin _pg;
    private readonly DumpRestorer _restorer;

    public LoadPipeline(AppSettings settings, RasHost rasHost)
    {
        _settings = settings;
        _rac = new RacClient(rasHost, settings);
        _pg = new PostgresAdmin(settings);
        _restorer = new DumpRestorer(settings);
    }

    public async Task<LoadResult> ExecuteAsync(
        LoadRequest request,
        IProgress<PipelineProgress> progress,
        IProgress<string> log,
        CancellationToken cancellationToken = default)
    {
        var currentStage = -1;

        void Report(int stage, StageState state, string? message = null)
            => progress.Report(new PipelineProgress(stage, state, message));

        try
        {
            // ---------------------------------------------------------------
            // 0. Проверка и подготовка
            // ---------------------------------------------------------------
            currentStage = StageIndex.Prepare;
            Report(currentStage, StageState.Running, "Проверка параметров и доступности сервисов…");

            ValidateSettings();
            ValidateRequest(request);

            var infobaseName = request.InfobaseName.Trim();
            var databaseName = request.DatabaseName.Trim();
            var backupPath = Path.GetFullPath(request.BackupPath.Trim());
            var dumpFormat = DumpFormatDetector.Detect(backupPath);
            log.Report($"Дамп: {backupPath} — {DumpFormatDetector.Describe(dumpFormat)}.");

            log.Report("Получаю список кластеров 1С…");
            var clusters = await _rac.ListClustersAsync(cancellationToken).ConfigureAwait(false);
            var cluster = clusters.FirstOrDefault(c =>
                string.Equals(c.Id, request.ClusterId, StringComparison.OrdinalIgnoreCase));
            if (cluster == null)
                throw new InvalidOperationException(
                    "Выбранный кластер 1С не найден. Обновите список баз в окне программы.");
            log.Report($"Кластер 1С: «{cluster.Name}» ({cluster.Id}).");

            var infobases = await _rac.ListInfobasesAsync(request.ClusterId, cancellationToken).ConfigureAwait(false);
            var matches = infobases
                .Where(ib => string.Equals(ib.Name, infobaseName, StringComparison.Ordinal))
                .ToList();
            if (matches.Count > 1)
                throw new InvalidOperationException(
                    $"В кластере найдено несколько информационных баз с именем «{infobaseName}». " +
                    "Автоматически выбрать одну невозможно.");

            var found = matches.SingleOrDefault();
            string? foundInfobaseId = null;
            var effectiveDbServer = request.DbServer.Trim();
            var effectiveLocale = request.Locale.Trim();
            var effectiveDescription = request.Description.Trim();
            var effectiveSecurityLevel = request.SecurityLevel.Trim();
            var effectiveLicenseDistribution = request.LicenseDistribution.Trim();
            var effectiveScheduledJobsDeny = request.ScheduledJobsDeny.Trim();
            var effectiveDateOffset = request.DateOffset.Trim();

            if (found != null)
            {
                InfobaseDetails details;
                try
                {
                    details = await _rac.GetInfobaseInfoAsync(request.ClusterId, found.Id, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (RacException ex)
                {
                    throw new InvalidOperationException(
                        $"Не удалось получить параметры информационной базы «{infobaseName}» из 1С. " +
                        "Проверьте в настройках администратора информационной базы 1С. " +
                        $"Ответ 1С: {ex.Message}", ex);
                }

                if (!string.Equals(details.Dbms, "PostgreSQL", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Информационная база «{infobaseName}» использует СУБД «{details.Dbms}», а не PostgreSQL.");
                if (string.IsNullOrWhiteSpace(details.DbName))
                    throw new InvalidOperationException(
                        $"1С не вернула имя базы данных PostgreSQL для «{infobaseName}».");
                if (!string.Equals(details.DbName, databaseName, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"Имя базы данных «{databaseName}» не совпадает с именем, зарегистрированным в 1С " +
                        $"для «{infobaseName}»: «{details.DbName}». Обновите выбор базы в списке.");

                if (!string.IsNullOrWhiteSpace(details.DbServer))
                {
                    if (!string.IsNullOrWhiteSpace(effectiveDbServer) &&
                        !string.Equals(effectiveDbServer, details.DbServer, StringComparison.OrdinalIgnoreCase))
                    {
                        log.Report(
                            $"Сервер БД взят из параметров 1С: «{details.DbServer}» (в поле было «{effectiveDbServer}»).");
                    }
                    effectiveDbServer = details.DbServer;
                }
                if (string.IsNullOrWhiteSpace(effectiveLocale))
                    effectiveLocale = details.Locale;
                if (string.IsNullOrWhiteSpace(effectiveDescription))
                    effectiveDescription = details.Description;
                if (!string.IsNullOrWhiteSpace(details.SecurityLevel))
                    effectiveSecurityLevel = details.SecurityLevel;
                if (!string.IsNullOrWhiteSpace(details.LicenseDistribution))
                    effectiveLicenseDistribution = details.LicenseDistribution;
                if (!string.IsNullOrWhiteSpace(details.ScheduledJobsDeny))
                    effectiveScheduledJobsDeny = details.ScheduledJobsDeny;
                if (!string.IsNullOrWhiteSpace(details.DateOffset))
                    effectiveDateOffset = details.DateOffset;

                foundInfobaseId = found.Id;
                log.Report(
                    $"В кластере найдена ИБ «{found.Name}» ({found.Id}): PostgreSQL {details.DbServer}/{details.DbName}, " +
                    $"локаль «{effectiveLocale}».");
                if (!string.IsNullOrWhiteSpace(effectiveScheduledJobsDeny))
                {
                    log.Report(
                        "Параметры регистрации ИБ: " +
                        $"scheduled-jobs-deny={effectiveScheduledJobsDeny}, " +
                        $"license-distribution={effectiveLicenseDistribution}, " +
                        $"security-level={effectiveSecurityLevel}" +
                        (string.IsNullOrWhiteSpace(effectiveDateOffset) ? "" : $", date-offset={effectiveDateOffset}") +
                        ".");
                }
            }
            else
            {
                log.Report(
                    $"ИБ «{infobaseName}» в кластере не найдена — удаление из 1С не требуется (база-«сирота»).");
            }

            if (string.IsNullOrWhiteSpace(effectiveDbServer))
                throw new InvalidOperationException(
                    "Не указан сервер БД (параметр «Сервер БД» в ручных параметрах) — он нужен для регистрации ИБ в 1С.");
            if (string.IsNullOrWhiteSpace(effectiveLocale))
                throw new InvalidOperationException(
                    "Не указана локаль информационной базы (параметр «Локаль» в ручных параметрах).");

            log.Report("Подключаюсь к PostgreSQL…");
            var pgInfo = await _pg.CheckConnectionAsync(cancellationToken).ConfigureAwait(false);
            log.Report(
                $"PostgreSQL {pgInfo.Version}; служебная БД «{pgInfo.CurrentDatabase}», пользователь «{pgInfo.CurrentUser}».");

            var originalDb = await _pg.GetMetadataAsync(databaseName, cancellationToken).ConfigureAwait(false);
            if (originalDb != null)
            {
                log.Report(
                    $"БД «{databaseName}» существует: кодировка {originalDb.Encoding}, " +
                    $"collate «{originalDb.Collate}», ctype «{originalDb.CType}», " +
                    $"locale provider «{originalDb.LocProvider}». Параметры будут воспроизведены.");
            }
            else
            {
                log.Report($"БД «{databaseName}» в PostgreSQL отсутствует — будет создана заново.");
            }

            if (dumpFormat == DumpFormat.PgDumpArchive)
            {
                log.Report("Проверяю читаемость архива дампа (pg_restore --list)…");
                await _restorer.ValidateArchiveAsync(backupPath, cancellationToken).ConfigureAwait(false);
            }

            Report(StageIndex.Prepare, StageState.Done, "Проверки пройдены.");
            log.Report("Подготовка завершена.");

            // ---------------------------------------------------------------
            // 1. Удаление из кластера 1С
            // ---------------------------------------------------------------
            currentStage = StageIndex.RemoveFromCluster;
            if (foundInfobaseId == null)
            {
                Report(currentStage, StageState.Skipped,
                    "Информационная база в кластере не найдена — удаление не требуется.");
            }
            else
            {
                Report(currentStage, StageState.Running,
                    "Завершение сеансов и удаление регистрации ИБ из кластера…");

                // Сеансы завершаем по возможности: если прав на это нет, удаление ИБ всё равно попробуем.
                try
                {
                    var sessions = await _rac.ListSessionIdsAsync(request.ClusterId, foundInfobaseId, cancellationToken)
                        .ConfigureAwait(false);
                    if (sessions.Count > 0)
                    {
                        log.Report($"Завершаю активные сеансы информационной базы: {sessions.Count}.");
                        foreach (var sessionId in sessions)
                        {
                            try
                            {
                                await _rac.TerminateSessionAsync(
                                    request.ClusterId, sessionId, "База перезаписывается из дампа", cancellationToken)
                                    .ConfigureAwait(false);
                            }
                            catch (RacException ex)
                            {
                                log.Report($"Не удалось завершить сеанс {sessionId}: {ex.Message}");
                            }
                        }
                        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (RacException ex)
                {
                    log.Report($"Не удалось получить список сеансов ИБ: {ex.Message}");
                }

                // Без --drop-database: снимаем только регистрацию, БД удаляем сами на следующем шаге.
                await _rac.DropInfobaseRegistrationAsync(request.ClusterId, foundInfobaseId, cancellationToken)
                    .ConfigureAwait(false);

                var afterDrop = await _rac.ListInfobasesAsync(request.ClusterId, cancellationToken).ConfigureAwait(false);
                if (afterDrop.Any(ib => string.Equals(ib.Id, foundInfobaseId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(
                        "Команда удаления выполнена, но информационная база всё ещё присутствует в кластере 1С.");

                Report(currentStage, StageState.Done, "Регистрация ИБ удалена из кластера 1С.");
                log.Report("Информационная база удалена из кластера 1С (физическая БД пока сохранена).");
            }

            // ---------------------------------------------------------------
            // 2. Удаление БД в PostgreSQL
            // ---------------------------------------------------------------
            currentStage = StageIndex.DropDatabase;
            Report(currentStage, StageState.Running, "Удаление базы данных из PostgreSQL…");
            var dropResult = await _pg.DropDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
            if (!dropResult.Existed)
            {
                Report(currentStage, StageState.Skipped, "Базы данных в PostgreSQL нет — удалять нечего.");
                log.Report($"База данных «{databaseName}» в PostgreSQL отсутствует.");
            }
            else
            {
                var detail = dropResult.TerminatedSessions > 0
                    ? $"БД «{databaseName}» удалена (завершено сеансов: {dropResult.TerminatedSessions})."
                    : $"БД «{databaseName}» удалена.";
                Report(currentStage, StageState.Done, detail);
                log.Report(detail);
            }

            // ---------------------------------------------------------------
            // 3. Создание БД и восстановление дампа
            // ---------------------------------------------------------------
            currentStage = StageIndex.Restore;
            Report(currentStage, StageState.Running, "Создание БД и восстановление дампа…");
            log.Report($"Создаю базу данных «{databaseName}»…");
            await _pg.CreateDatabaseAsync(databaseName, originalDb, cancellationToken).ConfigureAwait(false);
            log.Report("База данных создана. Запускаю восстановление дампа — это может занять время…");

            var warnings = await _restorer.RestoreAsync(dumpFormat, backupPath, databaseName, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(warnings))
                log.Report("Сообщения утилиты PostgreSQL: " + RacOutputParser.TrimForMessage(warnings));

            long tableCount;
            try
            {
                tableCount = await _pg.CountUserTablesAsync(databaseName, cancellationToken).ConfigureAwait(false);
                log.Report($"Проверка после восстановления: пользовательских таблиц — {tableCount}.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                tableCount = -1;
                log.Report("Не удалось проверить число таблиц после восстановления: " + ex.Message);
            }

            Report(currentStage, StageState.Done,
                tableCount >= 0 ? $"Дамп восстановлен. Таблиц в БД: {tableCount}." : "Дамп восстановлен.");

            // ---------------------------------------------------------------
            // 4. Регистрация в кластере 1С
            // ---------------------------------------------------------------
            currentStage = StageIndex.Register;
            Report(currentStage, StageState.Running, "Регистрация информационной базы в кластере 1С…");

            var currentInfobases = await _rac.ListInfobasesAsync(request.ClusterId, cancellationToken).ConfigureAwait(false);
            if (currentInfobases.Any(ib => string.Equals(ib.Name, infobaseName, StringComparison.Ordinal)))
                throw new InvalidOperationException(
                    $"Информационная база с именем «{infobaseName}» уже есть в кластере — регистрация отменена.");

            await _rac.CreateInfobaseAsync(
                request.ClusterId,
                infobaseName,
                effectiveDbServer,
                databaseName,
                effectiveLocale,
                _settings.PgUser,
                _settings.PgPassword,
                string.IsNullOrWhiteSpace(effectiveDescription) ? null : effectiveDescription,
                effectiveSecurityLevel,
                effectiveLicenseDistribution,
                effectiveScheduledJobsDeny,
                effectiveDateOffset,
                cancellationToken).ConfigureAwait(false);

            var afterRegister = await _rac.ListInfobasesAsync(request.ClusterId, cancellationToken).ConfigureAwait(false);
            var created = afterRegister.FirstOrDefault(ib =>
                string.Equals(ib.Name, infobaseName, StringComparison.Ordinal) &&
                currentInfobases.All(old => !string.Equals(old.Id, ib.Id, StringComparison.OrdinalIgnoreCase)));
            if (created == null)
                throw new InvalidOperationException(
                    "Команда регистрации выполнена, но новая информационная база не найдена в списке кластера 1С.");

            Report(currentStage, StageState.Done, "Информационная база зарегистрирована в кластере 1С.");
            log.Report(
                $"ГОТОВО: база «{databaseName}» восстановлена из дампа и зарегистрирована в 1С как «{infobaseName}» " +
                $"(id {created.Id}).");

            return new LoadResult(created.Id, infobaseName, databaseName);
        }
        catch (OperationCanceledException)
        {
            if (currentStage >= 0)
                Report(currentStage, StageState.Failed, "Операция отменена.");
            throw;
        }
        catch (Exception ex)
        {
            var message = ToFriendlyMessage(ex);
            if (currentStage >= 0)
                Report(currentStage, StageState.Failed, message);
            log.Report("ОШИБКА: " + message);
            throw new StageFailedException(currentStage, message, ex);
        }
    }

    private void ValidateSettings()
    {
        if (string.IsNullOrWhiteSpace(_settings.PlatformBin))
            throw new InvalidOperationException("В настройках не указана папка bin платформы 1С.");
        if (!File.Exists(Path.Combine(_settings.PlatformBin, "rac.exe")) ||
            !File.Exists(Path.Combine(_settings.PlatformBin, "ras.exe")))
            throw new InvalidOperationException(
                $"В папке платформы 1С «{_settings.PlatformBin}» не найдены rac.exe и ras.exe. Проверьте настройки.");

        if (string.IsNullOrWhiteSpace(_settings.PgBin))
            throw new InvalidOperationException("В настройках не указана папка утилит PostgreSQL.");
        if (!File.Exists(Path.Combine(_settings.PgBin, "pg_restore.exe")) ||
            !File.Exists(Path.Combine(_settings.PgBin, "psql.exe")))
            throw new InvalidOperationException(
                $"В папке «{_settings.PgBin}» не найдены pg_restore.exe и psql.exe. Проверьте настройки.");

        if (string.IsNullOrWhiteSpace(_settings.PgHost))
            throw new InvalidOperationException("В настройках не указан сервер PostgreSQL.");
        if (_settings.PgPort is < 1 or > 65535)
            throw new InvalidOperationException("Некорректный порт PostgreSQL.");
        if (string.IsNullOrWhiteSpace(_settings.PgUser))
            throw new InvalidOperationException("В настройках не указан пользователь PostgreSQL.");
        if (string.IsNullOrWhiteSpace(_settings.MaintenanceDatabase))
            throw new InvalidOperationException("В настройках не указана служебная база PostgreSQL.");
        if (string.IsNullOrWhiteSpace(_settings.ClusterAgent))
            throw new InvalidOperationException("В настройках не указан адрес агента кластера 1С.");
        if (_settings.RasPort is < 1 or > 65535)
            throw new InvalidOperationException("Некорректный порт RAS.");
    }

    private void ValidateRequest(LoadRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ClusterId))
            throw new InvalidOperationException("Не выбран кластер 1С. Нажмите «Обновить» и выберите базу.");
        if (string.IsNullOrWhiteSpace(request.InfobaseName))
            throw new InvalidOperationException("Не указано имя информационной базы 1С.");
        if (string.IsNullOrWhiteSpace(request.BackupPath))
            throw new InvalidOperationException("Не выбран файл дампа.");

        ValidateDatabaseName(request.DatabaseName);

        if (_settings.MaintenanceDatabase.Trim() == request.DatabaseName.Trim())
            throw new InvalidOperationException(
                "Целевая база данных совпадает со служебной базой PostgreSQL. Укажите другую служебную БД в настройках " +
                "или другую целевую базу.");
    }

    private static readonly string[] ReservedDatabaseNames = ["postgres", "template0", "template1"];

    private static void ValidateDatabaseName(string databaseName)
    {
        var name = (databaseName ?? "").Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Не указано имя базы данных PostgreSQL.");
        if (Encoding.UTF8.GetByteCount(name) > 63)
            throw new InvalidOperationException("Имя базы данных PostgreSQL длиннее 63 байт.");
        if (name.IndexOf('\0') >= 0)
            throw new InvalidOperationException("Имя базы данных содержит недопустимый символ.");
        if (ReservedDatabaseNames.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"База данных «{name}» является служебной — её удалять нельзя.");
    }

    private static string ToFriendlyMessage(Exception ex)
    {
        return ex switch
        {
            StageFailedException stage => stage.Message,
            RacException rac => "1С: " + rac.Message,
            PostgresException pg => "PostgreSQL: " + pg.MessageText +
                                    (string.IsNullOrWhiteSpace(pg.Detail) ? "" : " — " + pg.Detail),
            NpgsqlException npg => "PostgreSQL: " + npg.Message,
            FileNotFoundException fnf => fnf.Message,
            _ => string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message
        };
    }
}
