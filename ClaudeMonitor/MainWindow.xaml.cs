using System.Windows;
using System.Windows.Input;
using ClaudeMonitor.ViewModels;

namespace ClaudeMonitor;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private bool _collapsed = false;
    private const double CollapsedHeight = 32;
    private const double ExpandedMaxHeight = 320;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RepositionToBottomRight();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RepositionToBottomRight();
    }

    private void RepositionToBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 12;
        Top  = workArea.Bottom - ActualHeight - 12;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleCollapse();
            e.Handled = true;
        }
        else
        {
            DragMove();
            RepositionToBottomRight();
        }
    }

    private void ToggleCollapse()
    {
        _collapsed = !_collapsed;
        if (_collapsed)
        {
            SizeToContent = SizeToContent.Manual;
            MaxHeight = CollapsedHeight;
            Height = CollapsedHeight;
        }
        else
        {
            MaxHeight = ExpandedMaxHeight;
            SizeToContent = SizeToContent.Height;
        }
        RepositionToBottomRight();
    }
}
