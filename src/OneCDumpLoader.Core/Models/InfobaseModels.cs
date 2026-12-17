namespace OneCDumpLoader.Core.Models;

public sealed record ClusterInfo(string Id, string Name, string Host, string Port);

public sealed record InfobaseSummary(string Id, string Name, string Description);

public sealed record InfobaseDetails(
    string Id,
    string Name,
    string Description,
    string Dbms,
    string DbServer,
    string DbName,
    string DbUser,
    string Locale)
{
    // Дополнительные параметры регистрации, которые возвращает rac infobase info.
    public string SecurityLevel { get; init; } = "";
    public string LicenseDistribution { get; init; } = "";
    public string ScheduledJobsDeny { get; init; } = "";
    public string DateOffset { get; init; } = "";
}

public sealed record LoadRequest
{
    public string ClusterId { get; set; } = "";
    public string ClusterName { get; set; } = "";
    public string InfobaseName { get; set; } = "";
    public string DatabaseName { get; set; } = "";
    public string DbServer { get; set; } = "";
    public string Locale { get; set; } = "";
    public string Description { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public string SecurityLevel { get; set; } = "";
    public string LicenseDistribution { get; set; } = "";
    public string ScheduledJobsDeny { get; set; } = "";
    public string DateOffset { get; set; } = "";
}

public enum StageState
{
    Pending,
    Running,
    Done,
    Skipped,
    Failed
}

/// <summary>Индексы этапов конвейера.</summary>
public static class StageIndex
{
    public const int Prepare = 0;
    public const int RemoveFromCluster = 1;
    public const int DropDatabase = 2;
    public const int Restore = 3;
    public const int Register = 4;
    public const int Count = 5;
}

public sealed record PipelineProgress(int StageIndex, StageState State, string? Message = null);

public sealed record LoadResult(string InfobaseId, string InfobaseName, string DatabaseName);

public sealed class StageFailedException : Exception
{
    public int StageIndex { get; }

    public StageFailedException(int stageIndex, string message, Exception? inner = null)
        : base(message, inner)
    {
        StageIndex = stageIndex;
    }
}

public sealed class RacException : Exception
{
    public int ExitCode { get; }

    public RacException(string message, int exitCode) : base(message)
    {
        ExitCode = exitCode;
    }
}
