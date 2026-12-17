using System.Net.Sockets;
using System.Text;
using Npgsql;
using OneCDumpLoader.Core.Models;
using OneCDumpLoader.Core.Services;

namespace OneCDumpLoader.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static readonly List<string> Failures = [];

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        Run("RacOutputParser", TestRacParser);
        Run("DumpFormatDetector", TestDumpFormat);
        Run("DatabaseSqlBuilder", TestSqlBuilder);
        Run("DumpNaming", TestDumpNaming);
        Run("SettingsStore", TestSettingsStore);
        Run("ToolLocator", TestToolLocator);

        if (args.Contains("--live", StringComparer.OrdinalIgnoreCase))
        {
            await RunAsync("LIVE: RAS + rac (read-only)", TestLiveRac);
        }

        var pgLiveIndex = Array.FindIndex(args, a => a.Equals("--pg-live", StringComparison.OrdinalIgnoreCase));
        if (pgLiveIndex >= 0 && pgLiveIndex + 2 < args.Length)
        {
            var port = int.Parse(args[pgLiveIndex + 1], System.Globalization.CultureInfo.InvariantCulture);
            var directory = args[pgLiveIndex + 2];
            await RunAsync("LIVE: PostgreSQL (изолированный тестовый кластер)", () => TestLivePostgres(port, directory));
        }

        var pgDumpLiveIndex = Array.FindIndex(args, a => a.Equals("--pg-dump-live", StringComparison.OrdinalIgnoreCase));
        if (pgDumpLiveIndex >= 0 && pgDumpLiveIndex + 2 < args.Length)
        {
            var port = int.Parse(args[pgDumpLiveIndex + 1], System.Globalization.CultureInfo.InvariantCulture);
            var directory = args[pgDumpLiveIndex + 2];
            await RunAsync("LIVE: pg_dump (изолированный тестовый кластер)", () => TestLivePgDump(port, directory));
        }

        Console.WriteLine();
        Console.WriteLine($"Пройдено проверок: {_passed}; ошибок: {Failures.Count}");
        foreach (var failure in Failures)
            Console.WriteLine("FAIL: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("OK   " + name);
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            Console.WriteLine("OK   " + name);
        }
        catch (Exception ex)
        {
            Failures.Add($"{name}: {ex.Message}");
            Console.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
        _passed++;
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{message}: ожидалось «{expected}», получено «{actual}»");
        _passed++;
    }

    private static void TestRacParser()
    {
        const string clusters =
            "cluster                                   : a4a76f36-13ca-4cd2-bc90-c76accc0ff02\r\n" +
            "host                                      : myDesktop\r\n" +
            "port                                      : 1541\r\n" +
            "name                                      : \"Локальный кластер\"\r\n" +
            "expiration-timeout                        : 60\r\n" +
            "\r\n" +
            "cluster                                   : 11111111-2222-3333-4444-555555555555\r\n" +
            "name                                      : \"Второй: кластер\"\r\n" +
            "port                                      : 1542\r\n";

        var records = RacOutputParser.ParseRecords(clusters);
        Equal(2, records.Count, "число кластеров");
        Equal("a4a76f36-13ca-4cd2-bc90-c76accc0ff02", RacOutputParser.Get(records[0], "cluster"), "uuid кластера");
        Equal("Локальный кластер", RacOutputParser.Get(records[0], "name"), "имя кластера без кавычек");
        Equal("Второй: кластер", RacOutputParser.Get(records[1], "name"), "двоеточие внутри значения");
        Equal("1542", RacOutputParser.Get(records[1], "port"), "порт второго кластера");

        const string infobases =
            "infobase : af57eff5-891e-4c2c-8b3b-ab9cf46eae11\n" +
            "name     : mytask_dev\n" +
            "descr    : \n" +
            "\n" +
            "infobase : ddcbf47b-4508-4b65-beee-f8effbea490e\n" +
            "name     : ltsd\n" +
            "descr    : \"ltsd\"\n";
        var ibs = RacOutputParser.ParseRecords(infobases);
        Equal(2, ibs.Count, "число ИБ");
        Equal("mytask_dev", RacOutputParser.Get(ibs[0], "name"), "имя ИБ 1");
        Equal("", RacOutputParser.Get(ibs[0], "descr"), "пустое описание");
        Equal("ltsd", RacOutputParser.Get(ibs[1], "descr"), "описание в кавычках");

        var info = RacOutputParser.ParseRecords(
            "infobase : af57eff5-891e-4c2c-8b3b-ab9cf46eae11\n" +
            "name : mytask_dev\n" +
            "dbms : PostgreSQL\n" +
            "db-server : localhost\n" +
            "db-name : mytask_db\n" +
            "db-user : postgres\n" +
            "locale : ru_RU\n" +
            "descr : \"Тестовая \\\"база\\\"\"\n");
        Equal("PostgreSQL", RacOutputParser.Get(info[0], "dbms"), "dbms");
        Equal("mytask_db", RacOutputParser.Get(info[0], "db-name"), "db-name");
        Equal("ru_RU", RacOutputParser.Get(info[0], "locale"), "locale");
        Equal("Тестовая \\\"база\\\"", RacOutputParser.Get(info[0], "descr"), "экранированные кавычки");

        Equal("", RacOutputParser.Unquote("\"\""), "пустая строка в кавычках");
        Equal("\"", RacOutputParser.Unquote("\"\"\"\""), "удвоенная кавычка внутри кавычек");
        Equal("просто текст", RacOutputParser.Unquote("просто текст"), "без кавычек");
        Check(RacOutputParser.ParseRecords(null).Count == 0, "null → пусто");
        Check(RacOutputParser.ParseRecords("   \n\n").Count == 0, "пустой вывод → пусто");
    }

    private static void TestDumpFormat()
    {
        var dir = Path.Combine(Path.GetTempPath(), "1CDumpLoader.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var custom = Path.Combine(dir, "backup.dump");
            File.WriteAllBytes(custom, Encoding.ASCII.GetBytes("PGDMP\u0001\u000e\u0000binary"));
            Equal(DumpFormat.PgDumpArchive, DumpFormatDetector.Detect(custom), "custom dump");

            var sql = Path.Combine(dir, "backup.sql");
            File.WriteAllText(sql,
                "--\n-- PostgreSQL database dump\n--\nSET statement_timeout = 0;\n", new UTF8Encoding(true));
            Equal(DumpFormat.PlainSql, DumpFormatDetector.Detect(sql), "plain SQL");

            var utf8Sql = Path.Combine(dir, "backup-utf8.sql");
            File.WriteAllText(utf8Sql, "CREATE TABLE \"Тест\" (id integer);", new UTF8Encoding(false));
            Equal(DumpFormat.PlainSql, DumpFormatDetector.Detect(utf8Sql), "SQL с кириллицей");

            var unknown = Path.Combine(dir, "unknown.bin");
            File.WriteAllBytes(unknown, [0x01, 0x02, 0x00, 0x03, 0x04, 0x05, 0x06]);
            Throws<InvalidDataException>(() => DumpFormatDetector.Detect(unknown), "бинарный неизвестный файл");

            var empty = Path.Combine(dir, "empty.dump");
            File.WriteAllBytes(empty, []);
            Throws<InvalidDataException>(() => DumpFormatDetector.Detect(empty), "пустой файл");

            var missing = Path.Combine(dir, "nope.dump");
            Throws<FileNotFoundException>(() => DumpFormatDetector.Detect(missing), "отсутствующий файл");

            var dirDump = Path.Combine(dir, "dir.dump");
            Directory.CreateDirectory(dirDump);
            File.WriteAllText(Path.Combine(dirDump, "toc.dat"), "dummy");
            Equal(DumpFormat.PgDumpArchive, DumpFormatDetector.Detect(dirDump), "directory format");

            Check(DumpFormatDetector.Describe(DumpFormat.PlainSql).Contains("psql"), "описание plain");
            Check(DumpFormatDetector.Describe(DumpFormat.PgDumpArchive).Contains("pg_restore"), "описание archive");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestSqlBuilder()
    {
        Equal("\"my_db\"", DatabaseSqlBuilder.QuoteIdentifier("my_db"), "quote identifier");
        Equal("\"a\"\"b\"", DatabaseSqlBuilder.QuoteIdentifier("a\"b"), "экранирование кавычки");
        Equal("'o''brien'", DatabaseSqlBuilder.QuoteLiteral("o'brien"), "экранированиеLiteral");

        var libc = new DbMetadata("old", "UTF8", "Russian_Russia.1251", "Russian_Russia.1251", "c", null, null, "postgres");
        var sql = DatabaseSqlBuilder.BuildCreateDatabase("1c_\"test'", "postgres", libc);
        Check(sql.StartsWith("CREATE DATABASE \"1c_\"\"test'\" WITH TEMPLATE template0 OWNER \"postgres\""), "заголовок CREATE");
        Check(sql.Contains("ENCODING 'UTF8'"), "кодировка");
        Check(sql.Contains("LOCALE_PROVIDER 'libc'"), "libc provider");
        Check(sql.Contains("LC_COLLATE 'Russian_Russia.1251'"), "collate");
        Check(sql.Contains("LC_CTYPE 'Russian_Russia.1251'"), "ctype");
        Check(!sql.Contains("ICU_LOCALE"), "без ICU");

        var icu = new DbMetadata("old", "UTF8", "C.UTF-8", "C.UTF-8", "i", "ru-RU", "und-u-kc=1", "postgres");
        var icuSql = DatabaseSqlBuilder.BuildCreateDatabase("db", "u", icu);
        Check(icuSql.Contains("LOCALE_PROVIDER 'icu'"), "ICU provider");
        Check(icuSql.Contains("ICU_LOCALE 'ru-RU'"), "ICU locale");
        Check(icuSql.Contains("ICU_RULES 'und-u-kc=1'"), "ICU rules");

        var noSource = DatabaseSqlBuilder.BuildCreateDatabase("db", "u", null);
        Check(noSource.Contains("ENCODING 'UTF8'"), "кодировка по умолчанию");
        Check(!noSource.Contains("LOCALE_PROVIDER"), "без provider по умолчанию");
    }

    private static void TestDumpNaming()
    {
        var date = new DateTime(2026, 12, 17, 15, 30, 0);
        Equal("ltsd_2026-12-17.dump",
            DumpNaming.BuildDefaultFileName("ltsd", DumpFormat.PgDumpArchive, date), "custom dump name");
        Equal("mytask_dev_2026-12-17.sql",
            DumpNaming.BuildDefaultFileName("mytask_dev", DumpFormat.PlainSql, date), "SQL dump name");
        Equal("my base_2026-12-17.dump",
            DumpNaming.BuildDefaultFileName("my base", DumpFormat.PgDumpArchive, date), "пробел в имени БД допустим");
        Equal("a_b_c_2026-12-17.dump",
            DumpNaming.BuildDefaultFileName("a/b:c", DumpFormat.PgDumpArchive, date),
            "недопустимые символы заменяются");
        Equal("name_2026-12-17.dump",
            DumpNaming.BuildDefaultFileName("name...", DumpFormat.PgDumpArchive, date),
            "точки в конце отбрасываются");
        Equal("database_2026-12-17.dump",
            DumpNaming.BuildDefaultFileName("   ", DumpFormat.PgDumpArchive, date),
            "пустое имя заменяется на database");
        Equal("ltsd_2027-01-05.dump",
            DumpNaming.BuildDefaultFileName("ltsd", DumpFormat.PgDumpArchive, new DateTime(2027, 1, 5)),
            "дата в формате ГГГГ-ММ-ДД");
    }

    private static void TestSettingsStore()
    {
        var dir = Path.Combine(Path.GetTempPath(), "1CDumpLoader.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(path);
            Check(!store.Exists, "файл ещё не создан");
            Check(store.Load() == null, "Load без файла");

            var settings = new AppSettings
            {
                PlatformBin = @"C:\Program Files\1cv8\8.5.1.1529\bin",
                ClusterAgent = "localhost:1540",
                RasPort = 1545,
                ClusterUser = "cluster-admin",
                ClusterPassword = "секрет кластера!",
                InfobaseUser = "Администратор",
                InfobasePassword = "пароль ИБ \"quote\"",
                PgBin = @"C:\Program Files\PostgreSQL 1C\17\bin",
                PgHost = "localhost",
                PgPort = 5432,
                PgUser = "postgres",
                PgPassword = "p@ssw0rd-ПГ",
                MaintenanceDatabase = "postgres",
                LastClusterId = "cluster-uuid",
                LastInfobaseName = "mytask_dev",
                LastDatabaseName = "mytask_db",
                LastDbServer = "localhost",
                LastLocale = "ru_RU",
                LastDescription = "Тестовая база",
                LastBackupPath = @"D:\dumps\dump.sql",
                LastSecurityLevel = "0",
                LastLicenseDistribution = "allow",
                LastScheduledJobsDeny = "on",
                LastDateOffset = "2000",
                LastDumpDirectory = @"D:\dumps",
                LastDumpFormat = "sql"
            };

            store.Save(settings);
            Check(store.Exists, "файл создан");
            var json = File.ReadAllText(path);
            Check(!json.Contains(settings.ClusterPassword), "пароль кластера не в открытом виде");
            Check(!json.Contains(settings.InfobasePassword), "пароль ИБ не в открытом виде");
            Check(!json.Contains(settings.PgPassword), "пароль PG не в открытом виде");
            Check(json.Contains("mytask_db"), "несекретные поля сохраняются");

            var loaded = store.Load();
            Check(loaded != null, "Load после Save");
            Equal(settings.PlatformBin, loaded!.PlatformBin, "PlatformBin");
            Equal(settings.ClusterAgent, loaded.ClusterAgent, "ClusterAgent");
            Equal(settings.RasPort, loaded.RasPort, "RasPort");
            Equal(settings.ClusterUser, loaded.ClusterUser, "ClusterUser");
            Equal(settings.ClusterPassword, loaded.ClusterPassword, "ClusterPassword расшифрован");
            Equal(settings.InfobaseUser, loaded.InfobaseUser, "InfobaseUser");
            Equal(settings.InfobasePassword, loaded.InfobasePassword, "InfobasePassword расшифрован");
            Equal(settings.PgPassword, loaded.PgPassword, "PgPassword расшифрован");
            Equal(settings.PgPort, loaded.PgPort, "PgPort");
            Equal(settings.LastInfobaseName, loaded.LastInfobaseName, "LastInfobaseName");
            Equal(settings.LastBackupPath, loaded.LastBackupPath, "LastBackupPath");
            Equal(settings.LastSecurityLevel, loaded.LastSecurityLevel, "LastSecurityLevel");
            Equal(settings.LastLicenseDistribution, loaded.LastLicenseDistribution, "LastLicenseDistribution");
            Equal(settings.LastScheduledJobsDeny, loaded.LastScheduledJobsDeny, "LastScheduledJobsDeny");
            Equal(settings.LastDateOffset, loaded.LastDateOffset, "LastDateOffset");
            Equal(settings.LastDumpDirectory, loaded.LastDumpDirectory, "LastDumpDirectory");
            Equal(settings.LastDumpFormat, loaded.LastDumpFormat, "LastDumpFormat");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestToolLocator()
    {
        var platform = ToolLocator.DetectPlatformBin();
        var pg = ToolLocator.DetectPostgresBin();
        Console.WriteLine("     platform bin = " + (platform ?? "<не найдено>"));
        Console.WriteLine("     pg bin       = " + (pg ?? "<не найдено>"));
        if (platform != null)
        {
            Check(File.Exists(Path.Combine(platform, "rac.exe")), "rac.exe в найденной папке платформы");
            Check(File.Exists(Path.Combine(platform, "ras.exe")), "ras.exe в найденной папке платформы");
        }
        if (pg != null)
        {
            Check(File.Exists(Path.Combine(pg, "pg_restore.exe")), "pg_restore.exe в найденной папке PG");
            Check(File.Exists(Path.Combine(pg, "psql.exe")), "psql.exe в найденной папке PG");
            Check(File.Exists(Path.Combine(pg, "pg_dump.exe")), "pg_dump.exe в найденной папке PG");
        }
    }

    private static async Task TestLiveRac()
    {
        var platform = ToolLocator.DetectPlatformBin()
                       ?? throw new Exception("Не найдена платформа 1С с rac.exe/ras.exe");
        var settings = new AppSettings
        {
            PlatformBin = platform,
            ClusterAgent = "localhost:1540",
            RasPort = 1545
        };

        var log = new List<string>();
        using var ras = new RasHost(platform, settings.ClusterAgent, settings.RasPort,
            message => { lock (log) log.Add(message); });
        var rac = new RacClient(ras, settings);

        var clusters = await rac.ListClustersAsync();
        Console.WriteLine($"     кластеров: {clusters.Count}");
        Check(clusters.Count >= 1, "кластеры получены");
        foreach (var c in clusters)
        {
            Console.WriteLine($"     «{c.Name}» {c.Id} host={c.Host} port={c.Port}");
            var infobases = await rac.ListInfobasesAsync(c.Id);
            Console.WriteLine($"     ИБ: {infobases.Count}: {string.Join(", ", infobases.Select(i => i.Name))}");
            Check(infobases.Count >= 1, "информационные базы получены");
            Check(infobases.All(i => i.Id.Length == 36), "uuid ИБ имеет длину 36");
        }

        foreach (var line in log)
            Console.WriteLine("     log: " + line);
    }

    private static NpgsqlConnection MakePgConnection(AppSettings settings, string database)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = settings.PgHost,
            Port = settings.PgPort,
            Username = settings.PgUser,
            Password = settings.PgPassword,
            Database = database,
            Pooling = false,
            Timeout = 10
        };
        return new NpgsqlConnection(builder.ConnectionString);
    }

    private static async Task TestLivePostgres(int port, string dumpDirectory)
    {
        var pgBin = ToolLocator.DetectPostgresBin() ?? throw new Exception("Не найдена папка PostgreSQL");
        var settings = new AppSettings
        {
            PgBin = pgBin,
            PgHost = "127.0.0.1",
            PgPort = port,
            PgUser = "postgres",
            PgPassword = "",
            MaintenanceDatabase = "postgres"
        };
        var admin = new PostgresAdmin(settings);
        var version = await admin.CheckConnectionAsync();
        Console.WriteLine("     " + version.Version);
        Check(version.Version.Contains("17."), "подключение к тестовому PostgreSQL 17");

        var databases = await admin.ListDatabasesAsync();
        Check(databases.Contains("postgres"), "список БД содержит postgres");

        var sourceMeta = await admin.GetMetadataAsync("pglive_src")
                         ?? throw new Exception("Тестовая БД pglive_src не найдена");
        Console.WriteLine($"     metadata: enc={sourceMeta.Encoding}, collate={sourceMeta.Collate}, ctype={sourceMeta.CType}, provider={sourceMeta.LocProvider}");

        var customDump = Path.Combine(dumpDirectory, "pglive_custom.dump");
        var plainDump = Path.Combine(dumpDirectory, "pglive_plain.sql");
        Equal(DumpFormat.PgDumpArchive, DumpFormatDetector.Detect(customDump), "формат custom");
        Equal(DumpFormat.PlainSql, DumpFormatDetector.Detect(plainDump), "формат plain");

        var restorer = new DumpRestorer(settings);
        await restorer.ValidateArchiveAsync(customDump);
        _passed++;

        foreach (var (targetName, format, dumpFile) in new[]
                 {
                     ("pglive_restored_custom", DumpFormat.PgDumpArchive, customDump),
                     ("pglive_restored_plain", DumpFormat.PlainSql, plainDump)
                 })
        {
            Console.WriteLine($"     --- {format}: {targetName} ---");
            var existing = await admin.DropDatabaseAsync(targetName);
            if (existing.Existed)
                Console.WriteLine($"     убрана оставшаяся с прошлого запуска БД {targetName}");

            await admin.CreateDatabaseAsync(targetName, sourceMeta);
            var restoredMeta = await admin.GetMetadataAsync(targetName)
                               ?? throw new Exception("БД не найдена после CREATE DATABASE");
            Equal(sourceMeta.Encoding, restoredMeta.Encoding, "кодировка после пересоздания");
            Equal(sourceMeta.Collate, restoredMeta.Collate, "collate после пересоздания");
            Equal(sourceMeta.CType, restoredMeta.CType, "ctype после пересоздания");
            Equal(sourceMeta.LocProvider, restoredMeta.LocProvider, "locale provider после пересоздания");

            var warnings = await restorer.RestoreAsync(format, dumpFile, targetName);
            if (!string.IsNullOrWhiteSpace(warnings))
                Console.WriteLine("     warnings: " + warnings);

            var tableCount = await admin.CountUserTablesAsync(targetName);
            Equal(2L, tableCount, "число пользовательских таблиц после восстановления");

            await using (var connection = MakePgConnection(settings, targetName))
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("SELECT count(*), max(name) FILTER (WHERE id = 3) FROM t_test", connection);
                await using var reader = await command.ExecuteReaderAsync();
                await reader.ReadAsync();
                Equal(3L, reader.GetInt64(0), "строк в t_test");
                Equal("1С:Предприятие", reader.GetString(1), "кириллические данные восстановлены");
            }

            await using (var countConnection = MakePgConnection(settings, targetName))
            {
                await countConnection.OpenAsync();
                await using var command = new NpgsqlCommand("SELECT count(*) FROM \"Таблица_кириллица\"", countConnection);
                Equal(1L, Convert.ToInt64(await command.ExecuteScalarAsync()), "данные в таблице с кириллическим именем");
            }

            // Проверяем DROP DATABASE ... WITH (FORCE) при живой сессии.
            await using (var blocker = MakePgConnection(settings, targetName))
            {
                await blocker.OpenAsync();
                var drop = await admin.DropDatabaseAsync(targetName);
                Check(drop.Existed, "БД существовала перед удалением");
                Check(drop.TerminatedSessions >= 1, "живая сессия завершена при удалении");
            }

            Check(await admin.GetMetadataAsync(targetName) == null, "БД исчезла после удаления");
            _passed++;
        }
    }

    private static async Task TestLivePgDump(int port, string dumpDirectory)
    {
        var pgBin = ToolLocator.DetectPostgresBin() ?? throw new Exception("Не найдена папка PostgreSQL");
        var settings = new AppSettings
        {
            PgBin = pgBin,
            PgHost = "127.0.0.1",
            PgPort = port,
            PgUser = "postgres",
            PgPassword = "",
            MaintenanceDatabase = "postgres"
        };

        var admin = new PostgresAdmin(settings);
        var version = await admin.CheckConnectionAsync();
        Check(version.Version.Contains("17."), "подключение к тестовому PostgreSQL 17");

        Directory.CreateDirectory(dumpDirectory);
        const string sourceDb = "pglive_dump_src";

        await admin.DropDatabaseAsync(sourceDb);
        await admin.CreateDatabaseAsync(sourceDb, null);
        await using (var connection = MakePgConnection(settings, sourceDb))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "CREATE TABLE s_test (id integer PRIMARY KEY, name text NOT NULL);" +
                "INSERT INTO s_test VALUES (1, 'Привет'), (2, 'Мир'), (3, '1С:Предприятие');",
                connection);
            await command.ExecuteNonQueryAsync();
        }

        var creator = new DumpCreator(settings);
        var customPath = Path.Combine(dumpDirectory, "pglive_created_custom.dump");
        var plainPath = Path.Combine(dumpDirectory, "pglive_created_plain.sql");
        foreach (var p in new[] { customPath, plainPath })
        {
            if (File.Exists(p))
                File.Delete(p);
        }

        var customResult = await creator.CreateAsync(sourceDb, customPath, DumpFormat.PgDumpArchive);
        Check(File.Exists(customPath), "custom-дамп создан");
        Check(customResult.SizeBytes > 0 && customResult.SizeBytes == new FileInfo(customPath).Length,
            "размер custom-дампа");
        Equal(DumpFormat.PgDumpArchive, DumpFormatDetector.Detect(customPath), "формат созданного custom-дампа");
        _passed++;

        var plainResult = await creator.CreateAsync(sourceDb, plainPath, DumpFormat.PlainSql);
        Check(File.Exists(plainPath), "SQL-дамп создан");
        Check(plainResult.SizeBytes > 0 && plainResult.SizeBytes == new FileInfo(plainPath).Length,
            "размер SQL-дампа");
        Equal(DumpFormat.PlainSql, DumpFormatDetector.Detect(plainPath), "формат созданного SQL-дампа");
        _passed++;

        var sourceMeta = await admin.GetMetadataAsync(sourceDb) ?? throw new Exception("Исходная БД не найдена");
        var restorer = new DumpRestorer(settings);
        await restorer.ValidateArchiveAsync(customPath);
        _passed++;

        foreach (var (targetName, format, dumpFile) in new[]
                 {
                     ("pglive_restored_from_created_custom", DumpFormat.PgDumpArchive, customPath),
                     ("pglive_restored_from_created_plain", DumpFormat.PlainSql, plainPath)
                 })
        {
            await admin.DropDatabaseAsync(targetName);
            await admin.CreateDatabaseAsync(targetName, sourceMeta);
            var warnings = await restorer.RestoreAsync(format, dumpFile, targetName);
            if (!string.IsNullOrWhiteSpace(warnings))
                Console.WriteLine("     warnings: " + warnings);

            Equal(1L, await admin.CountUserTablesAsync(targetName), "таблица из созданного дампа восстановлена");
            await using var connection = MakePgConnection(settings, targetName);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*), max(name) FILTER (WHERE id = 3) FROM s_test", connection);
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            Equal(3L, reader.GetInt64(0), "строк в восстановленном s_test");
            Equal("1С:Предприятие", reader.GetString(1), "кириллица из созданного дампа");
            await reader.CloseAsync();
            await admin.DropDatabaseAsync(targetName);
            _passed++;
        }

        // При ошибке существующий целевой файл не должен портиться.
        var guardPath = Path.Combine(dumpDirectory, "pglive_guard.bin");
        File.WriteAllText(guardPath, "sentinel");
        var failedAsExpected = false;
        try
        {
            await creator.CreateAsync("pglive_missing_db_for_dump_test", guardPath, DumpFormat.PgDumpArchive);
        }
        catch (InvalidOperationException)
        {
            failedAsExpected = true;
            _passed++;
        }
        Check(failedAsExpected, "pg_dump должен вернуть ошибку для отсутствующей БД");
        Equal("sentinel", File.ReadAllText(guardPath), "существующий файл не испорчен при ошибке pg_dump");
        Check(Directory.GetFiles(dumpDirectory, "pglive_guard.bin.part-*").Length == 0,
            "временный файл дампа удалён после ошибки");

        await admin.DropDatabaseAsync(sourceDb);
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            _passed++;
            return;
        }
        throw new Exception($"{message}: ожидалось исключение {typeof(T).Name}");
    }
}
