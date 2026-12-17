using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using OneCDumpLoader.Core.Models;

namespace OneCDumpLoader.App.ViewModels;

/// <summary>Строка списка этапов на главном окне.</summary>
public sealed class StageItemViewModel : INotifyPropertyChanged
{
    private static readonly Brush PendingBrush = MakeBrush("#64748B");
    private static readonly Brush PendingRowBrush = MakeBrush("#F8FAFC");
    private static readonly Brush RunningBrush = MakeBrush("#2563EB");
    private static readonly Brush RunningRowBrush = MakeBrush("#EFF6FF");
    private static readonly Brush DoneBrush = MakeBrush("#15803D");
    private static readonly Brush DoneRowBrush = MakeBrush("#F0FDF4");
    private static readonly Brush FailedBrush = MakeBrush("#DC2626");
    private static readonly Brush FailedRowBrush = MakeBrush("#FEF2F2");

    private StageState _state = StageState.Pending;
    private string _detail = "";

    public StageItemViewModel(string title)
    {
        Title = title;
    }

    public string Title { get; }

    public StageState State
    {
        get => _state;
        set
        {
            if (_state == value)
                return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Glyph));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StateBrush));
            OnPropertyChanged(nameof(RowBackground));
        }
    }

    public string Detail
    {
        get => _detail;
        set
        {
            if (_detail == value)
                return;
            _detail = value;
            OnPropertyChanged();
        }
    }

    public string Glyph => State switch
    {
        StageState.Running => "◌",
        StageState.Done => "✓",
        StageState.Skipped => "–",
        StageState.Failed => "✕",
        _ => "○"
    };

    public string StatusText => State switch
    {
        StageState.Running => "Выполняется…",
        StageState.Done => "Готово",
        StageState.Skipped => "Пропущено",
        StageState.Failed => "Ошибка",
        _ => "Ожидает"
    };

    public Brush StateBrush => State switch
    {
        StageState.Running => RunningBrush,
        StageState.Done => DoneBrush,
        StageState.Failed => FailedBrush,
        _ => PendingBrush
    };

    public Brush RowBackground => State switch
    {
        StageState.Running => RunningRowBrush,
        StageState.Done => DoneRowBrush,
        StageState.Failed => FailedRowBrush,
        _ => PendingRowBrush
    };

    private static Brush MakeBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
