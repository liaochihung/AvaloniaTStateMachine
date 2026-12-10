using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaTStateMachine.ViewModels;

namespace AvaloniaTStateMachine.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _telemetryTimer;

    public MainWindow()
    {
        InitializeComponent();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _telemetryTimer.Tick += (_, _) => ViewModel()?.RefreshTelemetry();

        Opened += (_, _) =>
        {
            if (ViewModel() is { } vm)
            {
                vm.StartScanLoop();
                _telemetryTimer.Start();
            }
        };

        Closed += (_, _) =>
        {
            _telemetryTimer.Stop();
            ViewModel()?.Shutdown();
        };
    }

    private MainViewModel? ViewModel() => DataContext as MainViewModel;
}