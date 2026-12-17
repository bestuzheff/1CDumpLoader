using System.Diagnostics;

namespace OneCDumpLoader.Core.Services;

/// <summary>Поиск установленных утилит 1С и PostgreSQL.</summary>
public static class ToolLocator
{
    public static string? DetectPlatformBin()
    {
        var found = new List<(Version Version, string Path)>();

        foreach (var programFiles in new[]
                 {
                     Environment.GetEnvironmentVariable("ProgramFiles"),
                     Environment.GetEnvironmentVariable("ProgramFiles(x86)")
                 })
        {
            if (string.IsNullOrWhiteSpace(programFiles))
                continue;

            var root = Path.Combine(programFiles, "1cv8");
            if (!Directory.Exists(root))
                continue;

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (!Version.TryParse(Path.GetFileName(dir), out var version))
                        continue;

                    var bin = Path.Combine(dir, "bin");
                    if (File.Exists(Path.Combine(bin, "rac.exe")) &&
                        File.Exists(Path.Combine(bin, "ras.exe")))
                    {
                        found.Add((version, bin));
                    }
                }
            }
            catch
            {
                // Нет доступа к части каталогов — не критично.
            }
        }

        return found.OrderByDescending(x => x.Version).Select(x => x.Path).FirstOrDefault();
    }

    public static string? DetectPostgresBin()
    {
        var found = new List<(Version Version, string Path)>();

        void Consider(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                return;
            try
            {
                var restore = Path.Combine(dir, "pg_restore.exe");
                var psql = Path.Combine(dir, "psql.exe");
                var dump = Path.Combine(dir, "pg_dump.exe");
                if (File.Exists(restore) && File.Exists(psql) && File.Exists(dump))
                {
                    found.Add((GetFileVersion(restore), Path.GetFullPath(dir)));
                }
            }
            catch
            {
                // игнорируем
            }
        }

        foreach (var segment in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Consider(segment.Trim('"'));
        }

        var programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        if (!string.IsNullOrWhiteSpace(programFiles) && Directory.Exists(programFiles))
        {
            try
            {
                foreach (var top in Directory.EnumerateDirectories(programFiles))
                {
                    var name = Path.GetFileName(top);
                    if (!name.Contains("PostgreSQL", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        foreach (var exe in Directory.EnumerateFiles(
                                     top, "pg_restore.exe",
                                     new EnumerationOptions
                                     {
                                         RecurseSubdirectories = true,
                                         IgnoreInaccessible = true,
                                         MaxRecursionDepth = 4
                                     }))
                        {
                            Consider(Path.GetDirectoryName(exe));
                        }
                    }
                    catch
                    {
                        // игнорируем недоступные каталоги
                    }
                }
            }
            catch
            {
                // игнорируем
            }
        }

        return found
            .OrderByDescending(x => x.Version)
            .Select(x => x.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static Version GetFileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return new Version(
                Math.Max(0, info.FileMajorPart),
                Math.Max(0, info.FileMinorPart),
                Math.Max(0, info.FileBuildPart));
        }
        catch
        {
            return new Version(0, 0, 0);
        }
    }
}
