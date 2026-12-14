using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using AvaloniaTStateMachine.ViewModels;
using AvaloniaTStateMachine.Views;

namespace AvaloniaTStateMachine;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = CreateMainWindow(desktop.Args);

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Kiosk 模式：啟動參數含 --kiosk（忽略大小寫）時直接以全螢幕啟動 MainWindow。</summary>
    public static MainWindow CreateMainWindow(IEnumerable<string?>? startupArgs)
    {
        var window = new MainWindow
        {
            DataContext = new MainViewModel(),
        };

        if (startupArgs?.Any(arg => string.Equals(arg, "--kiosk", StringComparison.OrdinalIgnoreCase)) == true)
            window.WindowState = WindowState.FullScreen;

        return window;
    }
}