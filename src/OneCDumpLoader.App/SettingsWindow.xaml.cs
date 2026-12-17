using System.IO;
using System.Windows;
using Microsoft.Win32;
using OneCDumpLoader.Core.Models;
using OneCDumpLoader.Core.Services;

namespace OneCDumpLoader.App;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings.Clone();
        InitializeComponent();
        LoadFields();
    }

    public AppSettings Settings => _settings;

    private void LoadFields()
    {
        if (string.IsNullOrWhiteSpace(_settings.PlatformBin))
            _settings.PlatformBin = ToolLocator.DetectPlatformBin() ?? "";
        if (string.IsNullOrWhiteSpace(_settings.PgBin))
            _settings.PgBin = ToolLocator.DetectPostgresBin() ?? "";

        PlatformBinBox.Text = _settings.PlatformBin;
        AgentBox.Text = _settings.ClusterAgent;
        RasPortBox.Text = _settings.RasPort.ToString();
        ClusterUserBox.Text = _settings.ClusterUser;
        ClusterPasswordBox.Password = _settings.ClusterPassword;
        IbUserBox.Text = _settings.InfobaseUser;
        IbPasswordBox.Password = _settings.InfobasePassword;
        PgHostBox.Text = _settings.PgHost;
        PgPortBox.Text = _settings.PgPort.ToString();
        PgUserBox.Text = _settings.PgUser;
        PgPasswordBox.Password = _settings.PgPassword;
        MaintenanceDbBox.Text = _settings.MaintenanceDatabase;
        PgBinBox.Text = _settings.PgBin;
    }

    private void BrowsePlatform_Click(object sender, RoutedEventArgs e)
    {
        var dir = PickFolder("Папка bin платформы 1С (где лежат rac.exe и ras.exe)", PlatformBinBox.Text);
        if (dir == null)
            return;
        if (!File.Exists(Path.Combine(dir, "rac.exe")) && File.Exists(Path.Combine(dir, "bin", "rac.exe")))
            dir = Path.Combine(dir, "bin");
        PlatformBinBox.Text = dir;
    }

    private void AutoPlatform_Click(object sender, RoutedEventArgs e)
    {
        var dir = ToolLocator.DetectPlatformBin();
        if (dir == null)
        {
            ShowWarning("Не удалось автоматически найти папку платформы 1С с rac.exe и ras.exe. Укажите её вручную.");
            return;
        }
        PlatformBinBox.Text = dir;
    }

    private void BrowsePg_Click(object sender, RoutedEventArgs e)
    {
        var dir = PickFolder("Папка bin утилит PostgreSQL (где лежат pg_dump.exe, pg_restore.exe и psql.exe)", PgBinBox.Text);
        if (dir == null)
            return;
        if (!File.Exists(Path.Combine(dir, "pg_restore.exe")) && File.Exists(Path.Combine(dir, "bin", "pg_restore.exe")))
            dir = Path.Combine(dir, "bin");
        PgBinBox.Text = dir;
    }

    private void AutoPg_Click(object sender, RoutedEventArgs e)
    {
        var dir = ToolLocator.DetectPostgresBin();
        if (dir == null)
        {
            ShowWarning("Не удалось автоматически найти папку PostgreSQL с pg_dump.exe, pg_restore.exe и psql.exe. Укажите её вручную.");
            return;
        }
        PgBinBox.Text = dir;
    }

    private string? PickFolder(string title, string current)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            dialog.InitialDirectory = current;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TrySaveFields())
            return;
        DialogResult = true;
    }

    private bool TrySaveFields()
    {
        var platformBin = PlatformBinBox.Text.Trim();
        if (platformBin.Length == 0 ||
            !File.Exists(Path.Combine(platformBin, "rac.exe")) ||
            !File.Exists(Path.Combine(platformBin, "ras.exe")))
        {
            ShowWarning("Укажите существующую папку bin платформы 1С, в которой есть rac.exe и ras.exe.");
            PlatformBinBox.Focus();
            return false;
        }

        var pgBin = PgBinBox.Text.Trim();
        if (pgBin.Length == 0 ||
            !File.Exists(Path.Combine(pgBin, "pg_dump.exe")) ||
            !File.Exists(Path.Combine(pgBin, "pg_restore.exe")) ||
            !File.Exists(Path.Combine(pgBin, "psql.exe")))
        {
            ShowWarning("Укажите существующую папку bin PostgreSQL, в которой есть pg_dump.exe, pg_restore.exe и psql.exe.");
            PgBinBox.Focus();
            return false;
        }

        if (!int.TryParse(RasPortBox.Text.Trim(), out var rasPort) || rasPort is < 1 or > 65535)
        {
            ShowWarning("Порт RAS должен быть числом от 1 до 65535.");
            RasPortBox.Focus();
            return false;
        }

        if (!int.TryParse(PgPortBox.Text.Trim(), out var pgPort) || pgPort is < 1 or > 65535)
        {
            ShowWarning("Порт PostgreSQL должен быть числом от 1 до 65535.");
            PgPortBox.Focus();
            return false;
        }

        var agent = AgentBox.Text.Trim();
        if (agent.Length == 0)
        {
            ShowWarning("Укажите адрес агента кластера 1С, например localhost:1540.");
            AgentBox.Focus();
            return false;
        }

        var pgHost = PgHostBox.Text.Trim();
        if (pgHost.Length == 0)
        {
            ShowWarning("Укажите сервер PostgreSQL.");
            PgHostBox.Focus();
            return false;
        }

        var pgUser = PgUserBox.Text.Trim();
        if (pgUser.Length == 0)
        {
            ShowWarning("Укажите пользователя PostgreSQL.");
            PgUserBox.Focus();
            return false;
        }

        var maintenanceDb = MaintenanceDbBox.Text.Trim();
        if (maintenanceDb.Length == 0)
        {
            ShowWarning("Укажите служебную базу PostgreSQL (обычно postgres).");
            MaintenanceDbBox.Focus();
            return false;
        }

        _settings.PlatformBin = platformBin;
        _settings.ClusterAgent = agent;
        _settings.RasPort = rasPort;
        _settings.ClusterUser = ClusterUserBox.Text.Trim();
        _settings.ClusterPassword = ClusterPasswordBox.Password;
        _settings.InfobaseUser = IbUserBox.Text.Trim();
        _settings.InfobasePassword = IbPasswordBox.Password;
        _settings.PgHost = pgHost;
        _settings.PgPort = pgPort;
        _settings.PgUser = pgUser;
        _settings.PgPassword = PgPasswordBox.Password;
        _settings.MaintenanceDatabase = maintenanceDb;
        _settings.PgBin = pgBin;
        return true;
    }

    private void ShowWarning(string message)
    {
        MessageBox.Show(this, message, "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
