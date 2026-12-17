using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.Core.Services;

/// <summary>
/// Хранилище настроек в %APPDATA%\1CDumpLoader\settings.json.
/// Пароли шифруются Windows DPAPI (CurrentUser) и привязаны к учётной записи Windows.
/// </summary>
public sealed class SettingsStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OneCDumpLoader.settings.v1");

    public string SettingsPath { get; }

    public SettingsStore(string? settingsPath = null)
    {
        SettingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "1CDumpLoader", "settings.json");
    }

    public bool Exists => File.Exists(SettingsPath);

    public AppSettings? Load()
    {
        if (!File.Exists(SettingsPath))
            return null;

        try
        {
            var json = File.ReadAllText(SettingsPath, Encoding.UTF8);
            var dto = JsonSerializer.Deserialize<SettingsDto>(json);
            if (dto == null)
                return null;

            return new AppSettings
            {
                PlatformBin = dto.PlatformBin ?? "",
                ClusterAgent = string.IsNullOrWhiteSpace(dto.ClusterAgent) ? "localhost:1540" : dto.ClusterAgent,
                RasPort = dto.RasPort > 0 ? dto.RasPort : 1545,
                ClusterUser = dto.ClusterUser ?? "",
                ClusterPassword = Unprotect(dto.ClusterPasswordEnc),
                InfobaseUser = dto.InfobaseUser ?? "",
                InfobasePassword = Unprotect(dto.InfobasePasswordEnc),
                PgBin = dto.PgBin ?? "",
                PgHost = string.IsNullOrWhiteSpace(dto.PgHost) ? "localhost" : dto.PgHost,
                PgPort = dto.PgPort > 0 ? dto.PgPort : 5432,
                PgUser = dto.PgUser ?? "",
                PgPassword = Unprotect(dto.PgPasswordEnc),
                MaintenanceDatabase = string.IsNullOrWhiteSpace(dto.MaintenanceDatabase) ? "postgres" : dto.MaintenanceDatabase,
                LastClusterId = dto.LastClusterId ?? "",
                LastInfobaseName = dto.LastInfobaseName ?? "",
                LastDatabaseName = dto.LastDatabaseName ?? "",
                LastDbServer = dto.LastDbServer ?? "",
                LastLocale = dto.LastLocale ?? "",
                LastDescription = dto.LastDescription ?? "",
                LastBackupPath = dto.LastBackupPath ?? "",
                LastSecurityLevel = dto.LastSecurityLevel ?? "",
                LastLicenseDistribution = dto.LastLicenseDistribution ?? "",
                LastScheduledJobsDeny = dto.LastScheduledJobsDeny ?? "",
                LastDateOffset = dto.LastDateOffset ?? "",
                LastDumpDirectory = dto.LastDumpDirectory ?? "",
                LastDumpFormat = string.IsNullOrWhiteSpace(dto.LastDumpFormat) ? "custom" : dto.LastDumpFormat
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(AppSettings settings)
    {
        var dto = new SettingsDto
        {
            PlatformBin = settings.PlatformBin,
            ClusterAgent = settings.ClusterAgent,
            RasPort = settings.RasPort,
            ClusterUser = settings.ClusterUser,
            ClusterPasswordEnc = Protect(settings.ClusterPassword),
            InfobaseUser = settings.InfobaseUser,
            InfobasePasswordEnc = Protect(settings.InfobasePassword),
            PgBin = settings.PgBin,
            PgHost = settings.PgHost,
            PgPort = settings.PgPort,
            PgUser = settings.PgUser,
            PgPasswordEnc = Protect(settings.PgPassword),
            MaintenanceDatabase = settings.MaintenanceDatabase,
            LastClusterId = settings.LastClusterId,
            LastInfobaseName = settings.LastInfobaseName,
            LastDatabaseName = settings.LastDatabaseName,
            LastDbServer = settings.LastDbServer,
            LastLocale = settings.LastLocale,
            LastDescription = settings.LastDescription,
            LastBackupPath = settings.LastBackupPath,
            LastSecurityLevel = settings.LastSecurityLevel,
            LastLicenseDistribution = settings.LastLicenseDistribution,
            LastScheduledJobsDeny = settings.LastScheduledJobsDeny,
            LastDateOffset = settings.LastDateOffset,
            LastDumpDirectory = settings.LastDumpDirectory,
            LastDumpFormat = settings.LastDumpFormat
        };

        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
        var tempPath = SettingsPath + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, SettingsPath, overwrite: true);
    }

    private static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
            return "";
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    private static string Unprotect(string? encryptedBase64)
    {
        if (string.IsNullOrEmpty(encryptedBase64))
            return "";
        try
        {
            var encrypted = Convert.FromBase64String(encryptedBase64);
            var bytes = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            // Настройки перенесены с другого пользователя/компьютера либо повреждены.
            return "";
        }
    }

    private sealed class SettingsDto
    {
        public string? PlatformBin { get; set; }
        public string? ClusterAgent { get; set; }
        public int RasPort { get; set; }
        public string? ClusterUser { get; set; }
        public string? ClusterPasswordEnc { get; set; }
        public string? InfobaseUser { get; set; }
        public string? InfobasePasswordEnc { get; set; }
        public string? PgBin { get; set; }
        public string? PgHost { get; set; }
        public int PgPort { get; set; }
        public string? PgUser { get; set; }
        public string? PgPasswordEnc { get; set; }
        public string? MaintenanceDatabase { get; set; }
        public string? LastClusterId { get; set; }
        public string? LastInfobaseName { get; set; }
        public string? LastDatabaseName { get; set; }
        public string? LastDbServer { get; set; }
        public string? LastLocale { get; set; }
        public string? LastDescription { get; set; }
        public string? LastBackupPath { get; set; }
        public string? LastSecurityLevel { get; set; }
        public string? LastLicenseDistribution { get; set; }
        public string? LastScheduledJobsDeny { get; set; }
        public string? LastDateOffset { get; set; }
        public string? LastDumpDirectory { get; set; }
        public string? LastDumpFormat { get; set; }
    }
}
