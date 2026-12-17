using System.Text;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

public static class DatabaseSqlBuilder
{
    public static string QuoteIdentifier(string identifier)
    {
        if (identifier == null)
            throw new ArgumentNullException(nameof(identifier));
        return "\"" + identifier.Replace("\"", "\"\"") + "\"";
    }

    public static string QuoteLiteral(string value)
        => "'" + value.Replace("'", "''") + "'";

    /// <summary>
    /// CREATE DATABASE с параметрами исходной БД (кодировка, collation, locale provider).
    /// Владельцем становится пользователь из настроек — под ним же база регистрируется в 1С.
    /// </summary>
    public static string BuildCreateDatabase(string databaseName, string owner, DbMetadata? source)
    {
        if (string.IsNullOrWhiteSpace(databaseName))
            throw new ArgumentException("Не задано имя базы данных.", nameof(databaseName));
        if (string.IsNullOrWhiteSpace(owner))
            throw new ArgumentException("Не задан владелец базы данных.", nameof(owner));

        var sb = new StringBuilder();
        sb.Append("CREATE DATABASE ").Append(QuoteIdentifier(databaseName));
        sb.Append(" WITH TEMPLATE template0 OWNER ").Append(QuoteIdentifier(owner));

        if (source == null)
        {
            sb.Append(" ENCODING 'UTF8'");
            return sb.ToString();
        }

        sb.Append(" ENCODING ").Append(QuoteLiteral(source.Encoding));

        var provider = (source.LocProvider ?? "").Trim().ToLowerInvariant();
        switch (provider)
        {
            case "i":
                sb.Append(" LOCALE_PROVIDER 'icu'");
                if (!string.IsNullOrWhiteSpace(source.IcuLocale))
                    sb.Append(" ICU_LOCALE ").Append(QuoteLiteral(source.IcuLocale));
                if (!string.IsNullOrWhiteSpace(source.IcuRules))
                    sb.Append(" ICU_RULES ").Append(QuoteLiteral(source.IcuRules));
                AppendLibcLocales(sb, source);
                break;

            case "b":
                sb.Append(" LOCALE_PROVIDER 'builtin'");
                if (!string.IsNullOrWhiteSpace(source.IcuLocale))
                    sb.Append(" BUILTIN_LOCALE ").Append(QuoteLiteral(source.IcuLocale));
                AppendLibcLocales(sb, source);
                break;

            default:
                if (provider == "c")
                    sb.Append(" LOCALE_PROVIDER 'libc'");
                AppendLibcLocales(sb, source);
                break;
        }

        return sb.ToString();
    }

    private static void AppendLibcLocales(StringBuilder sb, DbMetadata source)
    {
        if (!string.IsNullOrWhiteSpace(source.Collate))
            sb.Append(" LC_COLLATE ").Append(QuoteLiteral(source.Collate));
        if (!string.IsNullOrWhiteSpace(source.CType))
            sb.Append(" LC_CTYPE ").Append(QuoteLiteral(source.CType));
    }
}
