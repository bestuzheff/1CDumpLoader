using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using OneCDumpLoader.App.Services;
using OneCDumpLoader.App.ViewModels;
using OneCDumpLoader.Core.Models;
using OneCDumpLoader.Core.Services;

namespace OneCDumpLoader.App;

public partial class MainWindow : Window
{
    private static readonly string[] StageTitles =
    [
        "Проверка и подготовка",
        "Удаление информационной базы из кластера 1С",
        "Удаление базы данных из PostgreSQL",
        "Восстановление базы из дампа",
        "Регистрация информационной базы в кластере 1С"
    ];

    private static readonly string[] ReservedDatabases = ["postgres", "template0", "template1"];

    private readonly SettingsStore _store;
    private readonly ObservableCollection<StageItemViewModel> _stages = [];
    private readonly ObservableCollection<ClusterInfo> _clusters = [];
    private readonly ObservableCollection<InfobaseSummary> _infobases = [];
    private readonly string _logDirectory;
    private readonly string _logFilePath;
    private readonly DumpFormatOption[] _dumpFormats =
    [
        new("Custom — архив pg_dump (рекомендуется)", DumpFormat.PgDumpArchive),
        new("SQL-скрипт (plain)", DumpFormat.PlainSql)
    ];

    private AppSettings _settings;
    private RasHost? _ras;
    private RacClient? _rac;
    private IProgress<string> _logProgress = null!;
    private bool _busy;
    private bool _pipelineRunning;
    private bool _suppressSelection;
    private bool _loadedOnce;
    private bool _logFileWarningShown;
    private bool _dumping;

    public MainWindow()
    {
        // Портативное хранение рядом с exe: работает и при ограничениях на запись в AppData.
        _store = new SettingsStore(Path.Combine(AppContext.BaseDirectory, "data", "settings.json"));
        _settings = _store.Load() ?? new AppSettings();

        // При первом запуске (или если пути не сохранены) подставляем найденные утилиты.
        if (string.IsNullOrWhiteSpace(_settings.PlatformBin))
        {
            _settings.PlatformBin = ToolLocator.DetectPlatformBin() ?? "";
        }
        if (string.IsNullOrWhiteSpace(_settings.PgBin))
        {
            _settings.PgBin = ToolLocator.DetectPostgresBin() ?? "";
        }

        InitializeComponent();

        _logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        _logFilePath = Path.Combine(_logDirectory, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        LogPathText.Text = "Журнал: " + _logFilePath;

        _logProgress = new DispatcherProgress<string>(Dispatcher, AppendLog);
        DataContext = this;
        foreach (var title in StageTitles)
            _stages.Add(new StageItemViewModel(title));
        ClusterCombo.ItemsSource = _clusters;
        InfobaseCombo.ItemsSource = _infobases;
        DumpFormatCombo.ItemsSource = _dumpFormats;
        DumpFormatCombo.SelectedItem = _dumpFormats.FirstOrDefault(f =>
            string.Equals(DumpFormatKey(f.Format), _settings.LastDumpFormat, StringComparison.OrdinalIgnoreCase))
            ?? _dumpFormats[0];

        PrefillFieldsFromSettings();
        ConfigureRuntime();
        UpdateDumpInfo();
        UpdateInteractiveState();

        Closing += MainWindow_Closing;
    }

    public ObservableCollection<StageItemViewModel> Stages => _stages;

    // -----------------------------------------------------------------------
    // Настройки и запуск
    // -----------------------------------------------------------------------

    private void PrefillFieldsFromSettings()
    {
        NameBox.Text = _settings.LastInfobaseName;
        DbNameBox.Text = _settings.LastDatabaseName;
        DbServerBox.Text = _settings.LastDbServer;
        LocaleBox.Text = string.IsNullOrWhiteSpace(_settings.LastLocale) ? DefaultLocale() : _settings.LastLocale;
        DescrBox.Text = _settings.LastDescription;

        if (!string.IsNullOrWhiteSpace(_settings.LastBackupPath))
            DumpPathBox.Text = _settings.LastBackupPath;
    }

    private string DefaultLocale()
    {
        if (!string.IsNullOrWhiteSpace(_settings.LastLocale))
            return _settings.LastLocale;
        var name = CultureInfo.CurrentUICulture.Name;
        return string.IsNullOrWhiteSpace(name) ? "ru_RU" : name.Replace('-', '_');
    }

    private void ConfigureRuntime()
    {
        _ras?.Dispose();
        _ras = new RasHost(
            _settings.PlatformBin,
            _settings.ClusterAgent,
            _settings.RasPort,
            message => _logProgress.Report(message));
        _rac = new RacClient(_ras, _settings);
    }

    private bool NeedsInitialSetup()
    {
        if (!_store.Exists)
            return true;
        if (string.IsNullOrWhiteSpace(_settings.PlatformBin) ||
            !File.Exists(Path.Combine(_settings.PlatformBin, "rac.exe")))
            return true;
        if (string.IsNullOrWhiteSpace(_settings.PgBin) ||
            !File.Exists(Path.Combine(_settings.PgBin, "psql.exe")))
            return true;
        if (string.IsNullOrWhiteSpace(_settings.PgUser))
            return true;
        return false;
    }

    /// <summary>Открывает окно настроек. Возвращает true, если настройки сохранены.</summary>
    private bool OpenSettingsDialog()
    {
        if (_busy)
            return false;

        CaptureLastFieldsFromInputs();
        var dialog = new SettingsWindow(_settings) { Owner = this };
        if (dialog.ShowDialog() != true)
            return false;

        _settings = dialog.Settings;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Настройки не удалось сохранить на диск: " + ex.Message +
                "\nОни будут действовать до закрытия программы.",
                "Настройки", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        ConfigureRuntime();
        _logProgress.Report("Настройки сохранены.");
        return true;
    }

    private void CaptureLastFieldsFromInputs()
    {
        _settings.LastInfobaseName = NameBox.Text.Trim();
        _settings.LastDatabaseName = DbNameBox.Text.Trim();
        _settings.LastDbServer = DbServerBox.Text.Trim();
        _settings.LastLocale = LocaleBox.Text.Trim();
        _settings.LastDescription = DescrBox.Text.Trim();
        _settings.LastBackupPath = DumpPathBox.Text.Trim();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loadedOnce)
            return;
        _loadedOnce = true;

        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        if (NeedsInitialSetup())
        {
            if (OpenSettingsDialog())
            {
                await RefreshCatalogAsync(userInitiated: false);
                return;
            }

            ShowCatalogStatus("Настройки не заданы. Нажмите «Настройки» и укажите подключения и пути к утилитам.");
            return;
        }

        await RefreshCatalogAsync(userInitiated: false);
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            MessageBox.Show(this,
                "Дождитесь окончания текущей операции — прерывать её закрытием окна нельзя.",
                "Загрузка базы", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        try
        {
            CaptureLastFieldsFromInputs();
            _store.Save(_settings);
        }
        catch
        {
            // Закрытие окна не должно падать из-за ошибки сохранения настроек.
        }
        _ras?.Dispose();
        _ras = null;
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        if (OpenSettingsDialog())
            await RefreshCatalogAsync(userInitiated: false);
    }

    // -----------------------------------------------------------------------
    // Справочник кластеров и информационных баз
    // -----------------------------------------------------------------------

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        await RefreshCatalogAsync(userInitiated: true);
    }

    private async Task RefreshCatalogAsync(bool userInitiated)
    {
        if (_busy)
            return;

        if (string.IsNullOrWhiteSpace(_settings.PlatformBin) ||
            !File.Exists(Path.Combine(_settings.PlatformBin, "rac.exe")))
        {
            ShowCatalogStatus("Не указана папка платформы 1С с rac.exe и ras.exe. Откройте «Настройки».");
            return;
        }

        _busy = true;
        UpdateInteractiveState();
        ClearCatalogStatus();
        try
        {
            var previousInfobaseName = (InfobaseCombo.SelectedItem as InfobaseSummary)?.Name
                                       ?? _settings.LastInfobaseName;
            var clusters = await _rac!.ListClustersAsync();

            var preferredCluster = ClusterCombo.SelectedItem as ClusterInfo;
            var preferredClusterId = preferredCluster?.Id;
            if (string.IsNullOrWhiteSpace(preferredClusterId))
                preferredClusterId = _settings.LastClusterId;

            _suppressSelection = true;
            _clusters.Clear();
            foreach (var cluster in clusters.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
                _clusters.Add(cluster);
            ClusterCombo.SelectedItem =
                _clusters.FirstOrDefault(c => string.Equals(c.Id, preferredClusterId, StringComparison.OrdinalIgnoreCase))
                ?? _clusters.FirstOrDefault();
            _suppressSelection = false;

            if (_clusters.Count == 0)
            {
                _suppressSelection = true;
                _infobases.Clear();
                InfobaseCombo.SelectedItem = null;
                _suppressSelection = false;
                DetailsSummaryText.Text = "В кластере 1С нет информационных баз.";
                ShowCatalogStatus("Кластеры 1С не найдены.");
                return;
            }

            await LoadInfobasesAsync(ClusterCombo.SelectedItem as ClusterInfo, previousInfobaseName);
            _logProgress.Report(
                $"Список баз обновлён: кластеров — {_clusters.Count}, информационных баз — {_infobases.Count}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Friendly(ex);
            ShowCatalogStatus("Не удалось загрузить список баз: " + message);
            _logProgress.Report("Ошибка получения списка баз: " + message);
            if (userInitiated)
                MessageBox.Show(this, message, "Список баз 1С", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            UpdateInteractiveState();
        }
    }

    private async Task LoadInfobasesAsync(ClusterInfo? cluster, string? preferredInfobaseName = null)
    {
        if (cluster == null)
        {
            _suppressSelection = true;
            _infobases.Clear();
            InfobaseCombo.SelectedItem = null;
            _suppressSelection = false;
            return;
        }

        var list = await _rac!.ListInfobasesAsync(cluster.Id);
        var preferred = preferredInfobaseName;

        _suppressSelection = true;
        _infobases.Clear();
        foreach (var item in list.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
            _infobases.Add(item);

        // Если ранее была выбрана конкретная ИБ и её больше нет в кластере,
        // не подставляем молча первую попавшуюся — оставляем поля для ручного режима.
        InfobaseSummary? pick = !string.IsNullOrWhiteSpace(preferred)
            ? _infobases.FirstOrDefault(i => string.Equals(i.Name, preferred, StringComparison.Ordinal))
            : _infobases.FirstOrDefault();
        InfobaseCombo.SelectedItem = pick;
        _suppressSelection = false;

        await LoadInfobaseDetailsAsync(pick);
    }

    private async Task LoadInfobaseDetailsAsync(InfobaseSummary? item)
    {
        if (item == null)
        {
            ClearCatalogStatus();
            if (string.IsNullOrWhiteSpace(NameBox.Text) && string.IsNullOrWhiteSpace(DbNameBox.Text))
            {
                DetailsSummaryText.Text = "Информационная база не выбрана. Параметры можно заполнить вручную.";
            }
            else
            {
                DetailsSummaryText.Text = "Информационная база не выбрана — используются параметры из полей ниже.";
                ManualExpander.IsExpanded = true;
            }
            return;
        }

        NameBox.Text = item.Name;
        DbNameBox.Text = "";
        DbServerBox.Text = "";
        LocaleBox.Text = "";
        DescrBox.Text = item.Description;
        ResetAdvancedSettings();
        DetailsSummaryText.Text = $"Получаю параметры «{item.Name}» из 1С…";
        ClearCatalogStatus();
        ManualExpander.IsExpanded = false;

        try
        {
            var cluster = ClusterCombo.SelectedItem as ClusterInfo
                          ?? throw new InvalidOperationException("Не выбран кластер 1С.");
            var details = await _rac!.GetInfobaseInfoAsync(cluster.Id, item.Id);
            NameBox.Text = string.IsNullOrWhiteSpace(details.Name) ? item.Name : details.Name;
            DbNameBox.Text = details.DbName;
            DbServerBox.Text = details.DbServer;
            LocaleBox.Text = string.IsNullOrWhiteSpace(details.Locale) ? DefaultLocale() : details.Locale;
            DescrBox.Text = details.Description;
            _settings.LastSecurityLevel = details.SecurityLevel;
            _settings.LastLicenseDistribution = details.LicenseDistribution;
            _settings.LastScheduledJobsDeny = details.ScheduledJobsDeny;
            _settings.LastDateOffset = details.DateOffset;

            var summary = $"PostgreSQL: «{details.DbName}» на «{details.DbServer}» · локаль «{LocaleBox.Text}»";
            if (!string.IsNullOrWhiteSpace(details.Description))
                summary += $" · «{details.Description}»";
            if (string.Equals(details.ScheduledJobsDeny, "on", StringComparison.OrdinalIgnoreCase))
                summary += " · регламентные задания запрещены";
            DetailsSummaryText.Text = summary;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Friendly(ex);
            DetailsSummaryText.Text = "Параметры ИБ не получены автоматически — заполните поля вручную.";
            ShowCatalogStatus(
                $"Не удалось получить параметры ИБ «{item.Name}»: {message} " +
                "Проверьте администратора информационной базы в настройках или заполните поля вручную.");
            ManualExpander.IsExpanded = true;
            LocaleBox.Text = DefaultLocale();
            _logProgress.Report("Не удалось получить параметры ИБ: " + message);
        }
    }

    private async void ClusterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || _busy)
            return;

        _busy = true;
        UpdateInteractiveState();
        try
        {
            ClearCatalogStatus();
            ClearTargetFields();
            await LoadInfobasesAsync(ClusterCombo.SelectedItem as ClusterInfo);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var message = Friendly(ex);
            ShowCatalogStatus("Не удалось загрузить список баз: " + message);
            _logProgress.Report("Ошибка получения списка баз: " + message);
        }
        finally
        {
            _busy = false;
            UpdateInteractiveState();
        }
    }

    private async void InfobaseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || _busy)
            return;

        _busy = true;
        UpdateInteractiveState();
        try
        {
            await LoadInfobaseDetailsAsync(InfobaseCombo.SelectedItem as InfobaseSummary);
        }
        finally
        {
            _busy = false;
            UpdateInteractiveState();
        }
    }

    private void ClearTargetFields()
    {
        NameBox.Text = "";
        DbNameBox.Text = "";
        DbServerBox.Text = "";
        LocaleBox.Text = "";
        DescrBox.Text = "";
        ResetAdvancedSettings();
        DetailsSummaryText.Text = "Выберите информационную базу из списка.";
    }

    private void ResetAdvancedSettings()
    {
        _settings.LastSecurityLevel = "";
        _settings.LastLicenseDistribution = "";
        _settings.LastScheduledJobsDeny = "";
        _settings.LastDateOffset = "";
    }

    private void ShowCatalogStatus(string message)
    {
        CatalogStatusText.Text = message;
        CatalogStatusText.Visibility = Visibility.Visible;
    }

    private void ClearCatalogStatus()
    {
        CatalogStatusText.Text = "";
        CatalogStatusText.Visibility = Visibility.Collapsed;
    }

    private void PickDatabase_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        _ = PickDatabaseAsync();
    }

    private async Task PickDatabaseAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.PgUser))
        {
            MessageBox.Show(this,
                "Сначала задайте пользователя PostgreSQL в настройках.",
                "Выбор базы PostgreSQL", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _busy = true;
        UpdateInteractiveState();
        try
        {
            var databases = await new PostgresAdmin(_settings).ListDatabasesAsync();
            var maintenance = _settings.MaintenanceDatabase;
            var available = databases
                .Where(name => !ReservedDatabases.Contains(name, StringComparer.OrdinalIgnoreCase))
                .Where(name => !string.Equals(name, maintenance, StringComparison.Ordinal))
                .ToList();

            if (available.Count == 0)
            {
                MessageBox.Show(this,
                    "В PostgreSQL не найдено пользовательских баз данных.",
                    "Выбор базы PostgreSQL", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var picker = new DatabasePickerWindow(available, DbNameBox.Text.Trim()) { Owner = this };
            if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedDatabase))
            {
                DbNameBox.Text = picker.SelectedDatabase;
                if (string.IsNullOrWhiteSpace(NameBox.Text))
                    NameBox.Text = picker.SelectedDatabase;
                if (string.IsNullOrWhiteSpace(DbServerBox.Text))
                    DbServerBox.Text = "localhost";
                if (string.IsNullOrWhiteSpace(LocaleBox.Text))
                    LocaleBox.Text = DefaultLocale();
                ManualExpander.IsExpanded = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MessageBox.Show(this,
                "Не удалось получить список баз PostgreSQL: " + Friendly(ex),
                "Выбор базы PostgreSQL", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            UpdateInteractiveState();
        }
    }

    // -----------------------------------------------------------------------
    // Файл дампа
    // -----------------------------------------------------------------------

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        var dialog = new OpenFileDialog
        {
            Title = "Выберите дамп PostgreSQL",
            Filter = "Дампы PostgreSQL (*.dump;*.backup;*.sql;*.tar)|*.dump;*.backup;*.sql;*.tar|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        var current = DumpPathBox.Text.Trim();
        if (File.Exists(current))
            dialog.InitialDirectory = Path.GetDirectoryName(current) ?? "";
        if (dialog.ShowDialog(this) == true)
            DumpPathBox.Text = dialog.FileName;
    }

    private void DumpPathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (DumpInfoText is null)
            return;
        UpdateDumpInfo();
    }

    private void UpdateDumpInfo()
    {
        var path = DumpPathBox.Text.Trim();
        if (path.Length == 0)
        {
            DumpInfoText.Text = "Файл не выбран. Поддерживаются архив pg_dump (custom/tar) и текстовый SQL-скрипт.";
            DumpInfoText.Foreground = (Brush)FindResource("MutedBrush");
            return;
        }

        try
        {
            var format = DumpFormatDetector.Detect(path);
            var extra = format == DumpFormat.PgDumpArchive
                ? " Восстановление: pg_restore."
                : " Восстановление: psql.";
            DumpInfoText.Text = "Формат: " + DumpFormatDetector.Describe(format) + "." + extra;
            DumpInfoText.Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or NotSupportedException or ArgumentException)
        {
            DumpInfoText.Text = "Дамп: " + ex.Message;
            DumpInfoText.Foreground = (Brush)FindResource("WarnBrush");
        }
    }

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_busy)
            return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            var path = files[0];
            if (File.Exists(path) || Directory.Exists(path))
                DumpPathBox.Text = path;
        }
    }

    // -----------------------------------------------------------------------
    // Ручное создание дампа
    // -----------------------------------------------------------------------

    private static string DumpFormatKey(DumpFormat format)
        => format == DumpFormat.PgDumpArchive ? "custom" : "sql";

    private string? ResolveInitialDumpDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_settings.LastDumpDirectory) &&
            Directory.Exists(_settings.LastDumpDirectory))
            return _settings.LastDumpDirectory;

        var currentDump = DumpPathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(currentDump))
        {
            var dir = Path.GetDirectoryName(currentDump);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                return dir;
        }

        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return !string.IsNullOrWhiteSpace(documents) && Directory.Exists(documents) ? documents : null;
    }

    private async void CreateDumpButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var databaseName = DbNameBox.Text.Trim();
        if (databaseName.Length == 0)
        {
            ManualExpander.IsExpanded = true;
            MessageBox.Show(this,
                "Сначала выберите базу данных или укажите её имя в поле «База PostgreSQL».",
                "Создание дампа", MessageBoxButton.OK, MessageBoxImage.Warning);
            DbNameBox.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.PgUser))
        {
            MessageBox.Show(this, "В настройках не указан пользователь PostgreSQL.",
                "Создание дампа", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.PgBin) ||
            !File.Exists(Path.Combine(_settings.PgBin, "pg_dump.exe")))
        {
            MessageBox.Show(this,
                "В папке утилит PostgreSQL не найден pg_dump.exe. Проверьте настройки.",
                "Создание дампа", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var format = (DumpFormatCombo.SelectedItem as DumpFormatOption)?.Format ?? DumpFormat.PgDumpArchive;
        var dialog = new SaveFileDialog
        {
            Title = $"Сохранить дамп базы «{databaseName}»",
            FileName = DumpNaming.BuildDefaultFileName(databaseName, format, DateTime.Now),
            DefaultExt = format == DumpFormat.PgDumpArchive ? "dump" : "sql",
            AddExtension = true,
            OverwritePrompt = true,
            CheckPathExists = true,
            Filter = format == DumpFormat.PgDumpArchive
                ? "Архив pg_dump, custom (*.dump)|*.dump|Все файлы (*.*)|*.*"
                : "SQL-скрипт (*.sql)|*.sql|Все файлы (*.*)|*.*",
            FilterIndex = 1
        };
        var initialDirectory = ResolveInitialDumpDirectory();
        if (!string.IsNullOrWhiteSpace(initialDirectory))
            dialog.InitialDirectory = initialDirectory;

        if (dialog.ShowDialog(this) != true)
            return;

        var outputPath = dialog.FileName;
        _settings.LastDumpDirectory = Path.GetDirectoryName(outputPath) ?? "";
        _settings.LastDumpFormat = DumpFormatKey(format);
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            _logProgress.Report("Не удалось сохранить настройки: " + ex.Message);
        }

        await RunDumpAsync(databaseName, outputPath, format);
    }

    private async Task RunDumpAsync(string databaseName, string outputPath, DumpFormat format)
    {
        _busy = true;
        _dumping = true;
        UpdateInteractiveState();
        var formatTitle = format == DumpFormat.PgDumpArchive ? "custom" : "SQL";
        SetDumpStatus($"Создаю дамп «{databaseName}» ({formatTitle})…", (Brush)FindResource("MutedBrush"));
        _logProgress.Report($"Создаю дамп базы «{databaseName}» ({formatTitle}) → {outputPath}");

        try
        {
            var creator = new DumpCreator(_settings);
            var result = await Task.Run(() => creator.CreateAsync(databaseName, outputPath, format));
            if (!string.IsNullOrWhiteSpace(result.Warnings))
                _logProgress.Report("Сообщения pg_dump: " + result.Warnings);

            var size = FormatFileSize(result.SizeBytes);
            _logProgress.Report($"Дамп сохранён: {result.FilePath} ({size}).");
            SetDumpStatus($"Дамп сохранён: {result.FilePath} ({size})",
                new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
            MessageBox.Show(this,
                $"Дамп базы «{databaseName}» сохранён:\n{result.FilePath}\nРазмер: {size}",
                "Дамп готов", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logProgress.Report("Ошибка создания дампа: " + ex.Message);
            SetDumpStatus("Дамп не создан — подробности в журнале.", (Brush)FindResource("WarnBrush"));
            MessageBox.Show(this,
                "Не удалось создать дамп.\n\n" + ex.Message,
                "Ошибка создания дампа", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _dumping = false;
            _busy = false;
            UpdateInteractiveState();
        }
    }

    private void SetDumpStatus(string text, Brush brush)
    {
        DumpStatusText.Text = text;
        DumpStatusText.Foreground = brush;
        DumpStatusText.Visibility = Visibility.Visible;
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.00") + " ГБ";
        if (bytes >= 1024L * 1024)
            return (bytes / (1024.0 * 1024)).ToString("0.0") + " МБ";
        if (bytes >= 1024L)
            return (bytes / 1024.0).ToString("0.0") + " КБ";
        return bytes.ToString() + " Б";
    }

    // -----------------------------------------------------------------------
    // Выполнение загрузки
    // -----------------------------------------------------------------------

    private void UpdateInteractiveState()
    {
        var idle = !_busy;
        SettingsButton.IsEnabled = idle;
        ClusterCombo.IsEnabled = idle && _clusters.Count > 0;
        InfobaseCombo.IsEnabled = idle && _infobases.Count > 0;
        RefreshButton.IsEnabled = idle;
        DumpPathBox.IsEnabled = idle;
        BrowseButton.IsEnabled = idle;
        LoadButton.IsEnabled = idle;
        ManualExpander.IsEnabled = idle;
        DumpFormatCombo.IsEnabled = idle;
        CreateDumpButton.IsEnabled = idle;

        RunProgressBar.Visibility = _pipelineRunning ? Visibility.Visible : Visibility.Collapsed;
        DumpProgressBar.Visibility = _dumping ? Visibility.Visible : Visibility.Collapsed;
        LoadButton.Content = _pipelineRunning ? "Выполняется…" : "Загрузить дамп";
    }

    private void ResetStages()
    {
        foreach (var stage in _stages)
        {
            stage.State = StageState.Pending;
            stage.Detail = "";
        }
    }

    private void OnPipelineProgress(PipelineProgress progress)
    {
        if (progress.StageIndex < 0 || progress.StageIndex >= _stages.Count)
            return;
        var stage = _stages[progress.StageIndex];
        stage.State = progress.State;
        if (progress.Message != null)
            stage.Detail = progress.Message;
    }

    private LoadRequest? BuildRequestFromInputs()
    {
        LoadRequest? Fail(string message, Control? focus = null)
        {
            MessageBox.Show(this, message, "Загрузка дампа", MessageBoxButton.OK, MessageBoxImage.Warning);
            focus?.Focus();
            return null;
        }

        if (ClusterCombo.SelectedItem is not ClusterInfo cluster)
        {
            Fail("Не выбран кластер 1С. Нажмите «Обновить список» и выберите кластер.");
            return null;
        }

        var request = new LoadRequest
        {
            ClusterId = cluster.Id,
            ClusterName = cluster.Name,
            InfobaseName = NameBox.Text.Trim(),
            DatabaseName = DbNameBox.Text.Trim(),
            DbServer = DbServerBox.Text.Trim(),
            Locale = LocaleBox.Text.Trim(),
            Description = DescrBox.Text.Trim(),
            BackupPath = DumpPathBox.Text.Trim(),
            SecurityLevel = _settings.LastSecurityLevel,
            LicenseDistribution = _settings.LastLicenseDistribution,
            ScheduledJobsDeny = _settings.LastScheduledJobsDeny,
            DateOffset = _settings.LastDateOffset
        };

        if (request.InfobaseName.Length == 0)
        {
            ManualExpander.IsExpanded = true;
            return Fail("Укажите имя информационной базы 1С.", NameBox);
        }
        if (request.DatabaseName.Length == 0)
        {
            ManualExpander.IsExpanded = true;
            return Fail("Укажите имя базы данных PostgreSQL. Его можно подставить выбором базы из списка.", DbNameBox);
        }
        if (request.DbServer.Length == 0)
        {
            ManualExpander.IsExpanded = true;
            return Fail("Укажите сервер БД в том виде, в каком его понимает 1С (обычно localhost).", DbServerBox);
        }
        if (request.Locale.Length == 0)
        {
            ManualExpander.IsExpanded = true;
            return Fail("Укажите локаль информационной базы (обычно ru_RU).", LocaleBox);
        }
        if (request.BackupPath.Length == 0)
        {
            return Fail("Выберите файл дампа.", DumpPathBox);
        }

        if (Encoding.UTF8.GetByteCount(request.DatabaseName) > 63)
            return Fail("Имя базы данных PostgreSQL длиннее 63 байт.", DbNameBox);
        if (ReservedDatabases.Contains(request.DatabaseName, StringComparer.OrdinalIgnoreCase))
            return Fail($"База данных «{request.DatabaseName}» является служебной — её удалять нельзя.", DbNameBox);
        if (string.Equals(request.DatabaseName, _settings.MaintenanceDatabase, StringComparison.Ordinal))
            return Fail("Целевая база данных совпадает со служебной базой PostgreSQL из настроек.", DbNameBox);

        try
        {
            DumpFormatDetector.Detect(request.BackupPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or NotSupportedException or ArgumentException)
        {
            return Fail("Файл дампа: " + ex.Message, DumpPathBox);
        }

        if (string.IsNullOrWhiteSpace(_settings.PgUser))
            return Fail("В настройках не указан пользователь PostgreSQL.");

        return request;
    }

    private async void LoadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        var request = BuildRequestFromInputs();
        if (request == null)
            return;

        var confirmation = BuildConfirmationText(request);
        var answer = MessageBox.Show(
            this, confirmation, "Подтверждение загрузки",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        await ExecuteLoadAsync(request);
    }

    private static string BuildConfirmationText(LoadRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Будут выполнены необратимые действия:");
        sb.AppendLine();
        sb.AppendLine($"Кластер 1С: «{request.ClusterName}»");
        sb.AppendLine($"Информационная база: «{request.InfobaseName}»");
        sb.AppendLine($"База данных PostgreSQL: «{request.DatabaseName}» (сервер БД в 1С: {request.DbServer})");
        sb.AppendLine($"Дамп: {request.BackupPath}");
        sb.AppendLine();
        sb.AppendLine("1. Регистрация ИБ будет удалена из кластера 1С (активные сеансы будут завершены).");
        sb.AppendLine("2. База данных PostgreSQL будет удалена, если она существует.");
        sb.AppendLine("3. База будет создана заново и восстановлена из дампа.");
        sb.AppendLine("4. Информационная база будет зарегистрирована в кластере 1С.");
        sb.AppendLine();
        sb.Append("Автоматическая резервная копия НЕ создаётся. Продолжить?");
        return sb.ToString();
    }

    private async Task ExecuteLoadAsync(LoadRequest request)
    {
        _pipelineRunning = true;
        _busy = true;
        UpdateInteractiveState();
        ResetStages();
        LogBox.Clear();
        _logProgress.Report($"Начало загрузки: ИБ «{request.InfobaseName}», БД «{request.DatabaseName}», дамп {request.BackupPath}");

        RememberRequestFields(request);
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            _logProgress.Report("Не удалось сохранить настройки: " + ex.Message);
        }

        var success = false;
        try
        {
            var progress = new DispatcherProgress<PipelineProgress>(Dispatcher, OnPipelineProgress);
            var pipeline = new LoadPipeline(_settings, _ras!);
            var result = await Task.Run(() => pipeline.ExecuteAsync(request, progress, _logProgress));
            success = true;
            MessageBox.Show(this,
                $"База «{result.DatabaseName}» восстановлена из дампа.\n" +
                $"Информационная база «{result.InfobaseName}» зарегистрирована в кластере 1С.",
                "Загрузка завершена", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (StageFailedException ex)
        {
            var stageTitle = ex.StageIndex >= 0 && ex.StageIndex < _stages.Count
                ? _stages[ex.StageIndex].Title
                : "неизвестный этап";
            _logProgress.Report($"Операция остановлена на этапе «{stageTitle}».");
            MessageBox.Show(this,
                $"Операция остановлена на этапе «{stageTitle}».\n\n{ex.Message}\n\n" +
                "Подробности — в журнале. Перед повторным запуском проверьте состояние базы.",
                "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            _logProgress.Report("Непредвиденная ошибка: " + ex.Message);
            MessageBox.Show(this,
                "Непредвиденная ошибка: " + ex.Message,
                "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _pipelineRunning = false;
            _busy = false;
            UpdateInteractiveState();
        }

        if (success && !_busy)
            await RefreshCatalogAsync(userInitiated: false);
    }

    private void RememberRequestFields(LoadRequest request)
    {
        _settings.LastClusterId = request.ClusterId;
        _settings.LastInfobaseName = request.InfobaseName;
        _settings.LastDatabaseName = request.DatabaseName;
        _settings.LastDbServer = request.DbServer;
        _settings.LastLocale = request.Locale;
        _settings.LastDescription = request.Description;
        _settings.LastBackupPath = request.BackupPath;
        _settings.LastSecurityLevel = request.SecurityLevel;
        _settings.LastLicenseDistribution = request.LicenseDistribution;
        _settings.LastScheduledJobsDeny = request.ScheduledJobsDeny;
        _settings.LastDateOffset = request.DateOffset;
    }

    // -----------------------------------------------------------------------
    // Журнал и вспомогательные методы
    // -----------------------------------------------------------------------

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        try
        {
            if (LogBox.Text.Length > 200_000)
                LogBox.Text = LogBox.Text[^100_000..];
            LogBox.AppendText(line);
            LogBox.ScrollToEnd();
        }
        catch
        {
            // Ошибки отображения журнала не должны влиять на операцию.
        }

        try
        {
            Directory.CreateDirectory(_logDirectory);
            File.AppendAllText(_logFilePath, line, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // Если журнал на диск недоступен, остаётся журнал в окне.
            if (!_logFileWarningShown)
            {
                _logFileWarningShown = true;
                try
                {
                    LogBox.AppendText($"[!] Не удалось писать журнал в файл: {ex.Message}{Environment.NewLine}");
                }
                catch
                {
                    // Ничего не остаётся, кроме исходной ошибки в диагностике.
                }
            }
        }
    }

    private static string Friendly(Exception ex)
    {
        return ex switch
        {
            StageFailedException stage => stage.Message,
            RacException rac => "1С: " + rac.Message,
            System.Net.Sockets.SocketException socket => "Сеть: " + socket.Message,
            _ => string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message
        };
    }

    private sealed record DumpFormatOption(string Title, DumpFormat Format);
}
