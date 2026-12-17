namespace OneCDumpLoader.Core.Models;

/// <summary>
/// Настройки программы. Пароли хранятся в памяти в открытом виде,
/// а на диск сохраняются зашифрованными через DPAPI (см. SettingsStore).
/// </summary>
public sealed class AppSettings
{
    public string PlatformBin { get; set; } = "";
    public string ClusterAgent { get; set; } = "localhost:1540";
    public int RasPort { get; set; } = 1545;
    public string ClusterUser { get; set; } = "";
    public string ClusterPassword { get; set; } = "";
    public string InfobaseUser { get; set; } = "";
    public string InfobasePassword { get; set; } = "";

    public string PgBin { get; set; } = "";
    public string PgHost { get; set; } = "localhost";
    public int PgPort { get; set; } = 5432;
    public string PgUser { get; set; } = "";
    public string PgPassword { get; set; } = "";
    public string MaintenanceDatabase { get; set; } = "postgres";

    // Последние параметры цели — помогают продолжить после сбоя,
    // когда регистрация ИБ в кластере уже снята.
    public string LastClusterId { get; set; } = "";
    public string LastInfobaseName { get; set; } = "";
    public string LastDatabaseName { get; set; } = "";
    public string LastDbServer { get; set; } = "";
    public string LastLocale { get; set; } = "";
    public string LastDescription { get; set; } = "";
    public string LastBackupPath { get; set; } = "";
    public string LastSecurityLevel { get; set; } = "";
    public string LastLicenseDistribution { get; set; } = "";
    public string LastScheduledJobsDeny { get; set; } = "";
    public string LastDateOffset { get; set; } = "";
    public string LastDumpDirectory { get; set; } = "";
    public string LastDumpFormat { get; set; } = "custom";

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
