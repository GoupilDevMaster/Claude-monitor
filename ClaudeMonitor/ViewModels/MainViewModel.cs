using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClaudeMonitor;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfSolidBrush = System.Windows.Media.SolidColorBrush;

namespace ClaudeMonitor.ViewModels;

public class MainViewModel : INotifyPropertyChanged
{
    private readonly InstanceStore _store;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<InstanceViewModel> Instances { get; } = new();

    public int    InstanceCount  => Instances.Count;
    public bool   HasNoInstances => Instances.Count == 0;
    public string HubStatusText  => "connecté";
    public WpfBrush HubStatusColor => new WpfSolidBrush(WpfColor.FromRgb(0x3F, 0xB9, 0x50));
    public string LastUpdate => DateTime.Now.ToString("HH:mm:ss");

    public ICommand OpenCwdCommand { get; }
    public ICommand RefreshCommand  { get; }

    private bool _isRefreshing;
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            _isRefreshing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRefreshing)));
        }
    }

    public MainViewModel(InstanceStore store)
    {
        _store = store;
        store.Changed += () => System.Windows.Application.Current.Dispatcher.Invoke(Reconcile);
        OpenCwdCommand = new RelayCommand(p => { if (p is InstanceViewModel vm) OpenCwd(vm); });
        RefreshCommand = new RelayCommand(_ =>
        {
            IsRefreshing = true;
            store.Refresh();
            Task.Delay(1000).ContinueWith(_ =>
                System.Windows.Application.Current.Dispatcher.Invoke(() => IsRefreshing = false));
        });

        // Initial scan — Called after Changed is subscribed so notifications reach the widget.
        store.Refresh();

        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastUpdate)));
        clock.Start();
    }

    private void Reconcile()
    {
        var active = _store.GetActive();

        // Remove dead instances
        for (int i = Instances.Count - 1; i >= 0; i--)
        {
            var vm = Instances[i];
            if (!active.Any(s => s.SessionId == vm.SessionId))
                Instances.RemoveAt(i);
        }

        // Update or add
        foreach (var state in active)
        {
            var existing = Instances.FirstOrDefault(vm => vm.SessionId == state.SessionId);
            if (existing != null)
                existing.Update(state);
            else
                Instances.Add(new InstanceViewModel(state));
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }

    public void OpenCwd(InstanceViewModel vm)
    {
        if (vm.Pid > 0 && WindowFocuser.Focus(vm.Pid))
            return;

        // Fallback: open folder if no terminal window found
        try
        {
            if (!string.IsNullOrEmpty(vm.Cwd))
                Process.Start("explorer.exe", vm.Cwd);
        }
        catch { }
    }
}
