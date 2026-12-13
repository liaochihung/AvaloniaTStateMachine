using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        _telemetryTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.RefreshTelemetry();
        };

        Opened += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                vm.StartScanLoop();
                _telemetryTimer.Start();
            }
        };

        Closed += (_, _) =>
        {
            _telemetryTimer.Stop();
            if (DataContext is MainViewModel vm)
                vm.Shutdown();
        };
    }

    /// <summary>
    /// 一鍵診斷匯出：經 StorageProvider 存檔對話框寫入 vm.BuildDiagnosticJson()。
    /// 使用者取消或未支援檔案對話框的平台（如 Headless）時靜默返回，不中斷 HMI 操作。
    /// </summary>
    private async void OnExportDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export Diagnostics",
                SuggestedFileName = $"hmi-diagnostics-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json",
                DefaultExtension = "json",
                FileTypeChoices =
                [
                    new FilePickerFileType("JSON Files") { Patterns = ["*.json"] },
                ],
            });

            if (file is null)
                return; // 使用者取消：靜默返回不報錯。

            await File.WriteAllTextAsync(file.Path.LocalPath, vm.BuildDiagnosticJson());
        }
        catch (Exception)
        {
            // 寫入失敗或不支援的儲存平台：靜默返回，不讓例外中斷 HMI。
        }
    }
}