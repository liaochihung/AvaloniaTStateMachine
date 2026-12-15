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

    /// <summary>Kiosk 與隱藏工程模式啟動參數（--kiosk / --flow-monitor / --designer，忽略大小寫）。</summary>
    public static MainWindow CreateMainWindow(IEnumerable<string?>? startupArgs)
    {
        var args = startupArgs as string?[] ?? startupArgs?.ToArray() ?? [];
        var vm = new MainViewModel();

        if (HasArg(args, "--designer"))
            vm.SelectedPage = HmiPage.Designer;
        else if (HasArg(args, "--flow-monitor"))
            vm.SelectedPage = HmiPage.FlowMonitor;

        var window = new MainWindow
        {
            DataContext = vm,
        };

        if (HasArg(args, "--kiosk"))
            window.WindowState = WindowState.FullScreen;

        return window;
    }

    private static bool HasArg(string?[] args, string flag) =>
        args.Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase));
}