namespace OneCDumpLoader.Core.Services;

public enum DumpFormat
{
    /// <summary>Архив pg_dump (custom или tar), восстанавливается pg_restore.</summary>
    PgDumpArchive,

    /// <summary>Текстовый SQL-скрипт, восстанавливается psql.</summary>
    PlainSql
}

public static class DumpFormatDetector
{
    public static DumpFormat Detect(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Не указан путь к файлу дампа.");

        if (Directory.Exists(path))
        {
            if (File.Exists(Path.Combine(path, "toc.dat")))
                return DumpFormat.PgDumpArchive;
            throw new NotSupportedException(
                "Указан каталог, но это не архив pg_dump (в нём нет toc.dat).");
        }

        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException($"Файл дампа не найден: {path}", path);
        if (info.Length < 5)
            throw new InvalidDataException("Файл дампа пуст или слишком мал.");

        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[64];
        var read = stream.Read(header);

        if (read >= 5 && header[..5].SequenceEqual("PGDMP"u8))
            return DumpFormat.PgDumpArchive;

        // Не архив — ожидаем текстовый SQL. Проверяем, что начало файла не бинарное.
        var checkLength = (int)Math.Min(info.Length, 4096);
        var buffer = new byte[checkLength];
        stream.Position = 0;
        var got = 0;
        while (got < checkLength)
        {
            var n = stream.Read(buffer, got, checkLength - got);
            if (n <= 0)
                break;
            got += n;
        }

        for (var i = 0; i < got; i++)
        {
            if (buffer[i] == 0)
            {
                throw new InvalidDataException(
                    "Не удалось распознать формат дампа. Ожидается архив pg_dump (custom/tar) или текстовый SQL-скрипт.");
            }
        }

        return DumpFormat.PlainSql;
    }

    public static string Describe(DumpFormat format) => format switch
    {
        DumpFormat.PgDumpArchive => "архив pg_dump (custom/tar) → pg_restore",
        DumpFormat.PlainSql => "SQL-скрипт → psql",
        _ => "неизвестный формат"
    };
}
