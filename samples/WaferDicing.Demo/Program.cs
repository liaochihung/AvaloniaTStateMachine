using Avalonia;
using Avalonia.Media;
using Serilog;
using WaferDicing.Demo.Logging;
using System;

namespace WaferDicing.Demo;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        WaferDicingLogging.ConfigureAppLogger();
        try
        {
            Log.Information("WaferDicing.Demo starting (LogDirectory={LogDirectory})", WaferDicingLogging.DefaultLogDirectory);
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "WaferDicing.Demo terminated unexpectedly");
            throw;
        }
        finally
        {
            WaferDicingLogging.FlushAndClose();
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace()
            .AfterSetup(_ => WaferDicingLogging.InstallAvaloniaSink());

        // Linux 上 Skia 的預設 typeface 名稱可能為空，FontManager 會 fallback 到 SystemFonts[0]；
        // 若該字型為沒有 cmap table 的 Type1 字型（如 Bitstream Charter），直接讀取 $Default
        // GlyphTypeface 的文字排版（含 Dock 拖曳 overlay/preview）會拋 InvalidOperationException。
        if (OperatingSystem.IsLinux())
        {
            builder = builder.With(new FontManagerOptions
            {
                DefaultFamilyName = "fonts:Inter#Inter, Noto Sans CJK TC, DejaVu Sans, sans-serif",
            });
        }

        return builder;
    }
}
