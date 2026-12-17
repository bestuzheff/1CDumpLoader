using System.Text;

namespace OneCDumpLoader.Core.Services;

/// <summary>
/// Разбор вывода rac.exe. Формат — записи «ключ : значение», разделённые пустыми строками.
/// Значения-строки 1С обычно заключает в двойные кавычки (кавычки внутри удваиваются).
/// </summary>
public static class RacOutputParser
{
    public static List<Dictionary<string, string>> ParseRecords(string? output)
    {
        var result = new List<Dictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(output))
            return result;

        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = output.Replace("\r\n", "\n").Replace('\r', '\n');

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (current.Count > 0)
                {
                    result.Add(current);
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }

            var idx = line.IndexOf(':');
            if (idx <= 0)
                continue;

            var key = line[..idx].Trim().ToLowerInvariant();
            var value = line[(idx + 1)..].Trim();
            current[key] = Unquote(value);
        }

        if (current.Count > 0)
            result.Add(current);

        return result;
    }

    public static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            var inner = value[1..^1];
            // 1С экранирует кавычки их удвоением.
            return inner.Replace("\"\"", "\"");
        }
        return value;
    }

    public static string? Get(IReadOnlyDictionary<string, string> record, string key)
        => record.TryGetValue(key, out var value) ? value : null;

    public static string TrimForMessage(string? text, int maxLength = 1800)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var t = text.Trim();
        var sb = new StringBuilder();
        foreach (var line in t.Split('\n'))
        {
            var l = line.Trim();
            if (l.Length == 0)
                continue;
            if (sb.Length > 0)
                sb.Append(" | ");
            sb.Append(l);
        }
        var s = sb.ToString();
        return s.Length <= maxLength ? s : s[..maxLength] + "…";
    }
}
