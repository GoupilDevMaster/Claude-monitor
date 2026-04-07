using System.ComponentModel;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfSolidBrush = System.Windows.Media.SolidColorBrush;

namespace ClaudeMonitor.ViewModels;

public class InstanceViewModel : INotifyPropertyChanged
{
    private InstanceState _state;

    public event PropertyChangedEventHandler? PropertyChanged;

    public InstanceViewModel(InstanceState state)
    {
        _state = state;
    }

    public string SessionId => _state.SessionId;
    public int    Pid       => _state.Pid;
    public string Cwd       => _state.Cwd;

    public string ShortCwd
    {
        get
        {
            var normalized = _state.Cwd.Replace('\\', '/').TrimEnd('/');
            int idx = normalized.LastIndexOf('/');
            return idx >= 0 ? normalized[(idx + 1)..] : normalized;
        }
    }

    public string DisplayText
    {
        get
        {
            if (!string.IsNullOrEmpty(_state.Message)) return _state.Message;
            return _state.Status switch
            {
                ClaudeStatus.Idle     => "idle",
                ClaudeStatus.Running  => "running",
                ClaudeStatus.Question => "question",
                _                     => ""
            };
        }
    }

    public bool HasDisplayText => !string.IsNullOrEmpty(DisplayText);

    public ClaudeStatus Status => _state.Status;

    public WpfBrush DotBrush => _state.Status switch
    {
        ClaudeStatus.Running  => new WpfSolidBrush(WpfColor.FromRgb(0x3F, 0xB9, 0x50)),
        ClaudeStatus.Question => new WpfSolidBrush(WpfColor.FromRgb(0xD2, 0x99, 0x22)),
        _                     => new WpfSolidBrush(WpfColor.FromRgb(0x55, 0x55, 0x55))
    };

    public void Update(InstanceState state)
    {
        _state = state;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }
}
