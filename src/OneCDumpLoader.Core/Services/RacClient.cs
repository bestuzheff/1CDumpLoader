using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

/// <summary>Обёртка над rac.exe для операций с кластером 1С.</summary>
public sealed class RacClient
{
    private readonly RasHost _ras;
    private readonly AppSettings _settings;

    public RacClient(RasHost ras, AppSettings settings)
    {
        _ras = ras;
        _settings = settings;
    }

    private string RasAddress => $"localhost:{_settings.RasPort}";

    private async Task<string> RunAsync(IReadOnlyList<string> commandArguments, CancellationToken cancellationToken)
    {
        await _ras.EnsureRunningAsync(cancellationToken).ConfigureAwait(false);

        var racExe = Path.Combine(_settings.PlatformBin, "rac.exe");
        if (!File.Exists(racExe))
            throw new FileNotFoundException($"Не найден rac.exe: {racExe}", racExe);

        var args = new List<string>(commandArguments.Count + 1) { RasAddress };
        args.AddRange(commandArguments);

        var result = await ProcessRunner.RunAsync(
            racExe,
            args,
            workingDirectory: _settings.PlatformBin,
            encoding: ProcessRunner.OemEncoding,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
            throw new RacException(result.ErrorText, result.ExitCode);

        return result.StandardOutput;
    }

    private void AddClusterAuth(List<string> args)
    {
        if (string.IsNullOrEmpty(_settings.ClusterUser))
            return;
        args.Add("--cluster-user=" + _settings.ClusterUser);
        args.Add("--cluster-pwd=" + _settings.ClusterPassword);
    }

    private void AddInfobaseAuth(List<string> args)
    {
        if (string.IsNullOrEmpty(_settings.InfobaseUser))
            return;
        args.Add("--infobase-user=" + _settings.InfobaseUser);
        args.Add("--infobase-pwd=" + _settings.InfobasePassword);
    }

    public async Task<List<ClusterInfo>> ListClustersAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunAsync(["cluster", "list"], cancellationToken).ConfigureAwait(false);
        var records = RacOutputParser.ParseRecords(output);
        var result = new List<ClusterInfo>();

        foreach (var record in records)
        {
            var id = RacOutputParser.Get(record, "cluster");
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var name = RacOutputParser.Get(record, "name");
            result.Add(new ClusterInfo(
                id,
                string.IsNullOrWhiteSpace(name) ? id : name,
                RacOutputParser.Get(record, "host") ?? "",
                RacOutputParser.Get(record, "port") ?? ""));
        }
        return result;
    }

    public async Task<List<InfobaseSummary>> ListInfobasesAsync(string clusterId, CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "infobase", "summary", "list",
            "--cluster=" + clusterId
        };
        AddClusterAuth(args);

        var output = await RunAsync(args, cancellationToken).ConfigureAwait(false);
        var records = RacOutputParser.ParseRecords(output);
        var result = new List<InfobaseSummary>();

        foreach (var record in records)
        {
            var id = RacOutputParser.Get(record, "infobase");
            var name = RacOutputParser.Get(record, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;
            result.Add(new InfobaseSummary(id, name, RacOutputParser.Get(record, "descr") ?? ""));
        }
        return result;
    }

    public async Task<InfobaseDetails> GetInfobaseInfoAsync(
        string clusterId, string infobaseId, CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "infobase", "info",
            "--cluster=" + clusterId,
            "--infobase=" + infobaseId
        };
        AddClusterAuth(args);
        AddInfobaseAuth(args);

        var output = await RunAsync(args, cancellationToken).ConfigureAwait(false);
        var record = RacOutputParser.ParseRecords(output).FirstOrDefault();
        if (record == null)
            throw new RacException("1С не вернула параметры информационной базы.", 0);

        return new InfobaseDetails(
            infobaseId,
            RacOutputParser.Get(record, "name") ?? "",
            RacOutputParser.Get(record, "descr") ?? "",
            RacOutputParser.Get(record, "dbms") ?? "",
            RacOutputParser.Get(record, "db-server") ?? "",
            RacOutputParser.Get(record, "db-name") ?? "",
            RacOutputParser.Get(record, "db-user") ?? "",
            RacOutputParser.Get(record, "locale") ?? "")
        {
            SecurityLevel = RacOutputParser.Get(record, "security-level") ?? "",
            LicenseDistribution = RacOutputParser.Get(record, "license-distribution") ?? "",
            ScheduledJobsDeny = RacOutputParser.Get(record, "scheduled-jobs-deny") ?? "",
            DateOffset = RacOutputParser.Get(record, "date-offset") ?? ""
        };
    }

    /// <summary>Снимает регистрацию информационной базы, не удаляя физическую БД.</summary>
    public async Task DropInfobaseRegistrationAsync(
        string clusterId, string infobaseId, CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "infobase", "drop",
            "--cluster=" + clusterId,
            "--infobase=" + infobaseId
        };
        AddClusterAuth(args);
        AddInfobaseAuth(args);
        await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task<List<string>> ListSessionIdsAsync(
        string clusterId, string infobaseId, CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "session", "list",
            "--cluster=" + clusterId,
            "--infobase=" + infobaseId
        };
        AddClusterAuth(args);

        var output = await RunAsync(args, cancellationToken).ConfigureAwait(false);
        var records = RacOutputParser.ParseRecords(output);
        return records
            .Select(r => RacOutputParser.Get(r, "session"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task TerminateSessionAsync(
        string clusterId, string sessionId, string? errorMessage, CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "session", "terminate",
            "--cluster=" + clusterId,
            "--session=" + sessionId
        };
        AddClusterAuth(args);
        if (!string.IsNullOrWhiteSpace(errorMessage))
            args.Add("--error-message=" + errorMessage);
        await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateInfobaseAsync(
        string clusterId,
        string name,
        string dbServer,
        string dbName,
        string locale,
        string dbUser,
        string dbPassword,
        string? description,
        string? securityLevel,
        string? licenseDistribution,
        string? scheduledJobsDeny,
        string? dateOffset,
        CancellationToken cancellationToken = default)
    {
        var args = new List<string>
        {
            "infobase", "create",
            "--cluster=" + clusterId,
            "--name=" + name,
            "--dbms=PostgreSQL",
            "--db-server=" + dbServer,
            "--db-name=" + dbName,
            "--locale=" + locale,
            "--db-user=" + dbUser,
            "--db-pwd=" + dbPassword
        };
        if (!string.IsNullOrWhiteSpace(description))
            args.Add("--descr=" + description);
        if (!string.IsNullOrWhiteSpace(securityLevel))
            args.Add("--security-level=" + securityLevel);
        if (!string.IsNullOrWhiteSpace(licenseDistribution))
            args.Add("--license-distribution=" + licenseDistribution);
        if (!string.IsNullOrWhiteSpace(scheduledJobsDeny))
            args.Add("--scheduled-jobs-deny=" + scheduledJobsDeny);
        if (!string.IsNullOrWhiteSpace(dateOffset))
            args.Add("--date-offset=" + dateOffset);
        AddClusterAuth(args);
        await RunAsync(args, cancellationToken).ConfigureAwait(false);
    }
}
