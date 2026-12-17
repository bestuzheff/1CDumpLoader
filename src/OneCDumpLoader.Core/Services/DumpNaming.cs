using System.Globalization;
using System.Text;

namespace OneCDumpLoader.Core.Services;

public static class DumpNaming
{
    /// <summary>
    /// Имя файла дампа по умолчанию: «имя_базы_ГГГГ-ММ-ДД.dump» (или .sql для plain SQL).
    /// Недопустимые в именах файлов Windows символы заменяются на подчёркивание.
    /// </summary>
    public static string BuildDefaultFileName(string? databaseName, DumpFormat format, DateTime date)
    {
        var raw = (databaseName ?? "").Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
            sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);

        var safeName = sb.ToString().Trim().TrimEnd('.', ' ');
        if (safeName.Length == 0)
            safeName = "database";

        var extension = format == DumpFormat.PgDumpArchive ? "dump" : "sql";
        return $"{safeName}_{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.{extension}";
    }
}
