using System.Windows;
using System.Windows.Input;

namespace OneCDumpLoader.App;

public partial class DatabasePickerWindow : Window
{
    public DatabasePickerWindow(IEnumerable<string> databases, string? currentDatabase)
    {
        InitializeComponent();
        var names = databases.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList();
        DatabasesList.ItemsSource = names;
        if (!string.IsNullOrEmpty(currentDatabase) && names.Contains(currentDatabase))
            DatabasesList.SelectedItem = currentDatabase;
        else if (names.Count > 0)
            DatabasesList.SelectedIndex = 0;
    }

    public string? SelectedDatabase { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (DatabasesList.SelectedItem is not string name)
        {
            MessageBox.Show(this, "Выберите базу данных из списка.", "Базы данных PostgreSQL",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SelectedDatabase = name;
        DialogResult = true;
    }

    private void DatabasesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DatabasesList.SelectedItem is string)
            Ok_Click(sender, e);
    }
}
