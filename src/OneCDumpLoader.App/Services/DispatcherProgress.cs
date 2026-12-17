using System.Windows.Threading;

namespace OneCDumpLoader.App.Services;

/// <summary>IProgress, который гарантированно вызывает обработчик в UI-потоке WPF.</summary>
public sealed class DispatcherProgress<T> : IProgress<T>
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<T> _handler;

    public DispatcherProgress(Dispatcher dispatcher, Action<T> handler)
    {
        _dispatcher = dispatcher;
        _handler = handler;
    }

    public void Report(T value)
    {
        if (_dispatcher.CheckAccess())
            _handler(value);
        else
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => _handler(value)));
    }
}
