using Avalonia;
using Avalonia.Media;
using System;
using System.Threading.Tasks;
using Percolator.Simulator.Features.Scenarios;

namespace Percolator.Simulator;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    //
    // Main must stay synchronous: [STAThread] on an `async Task Main` is silently ignored
    // (the compiler's synthesized entry point doesn't carry the attribute), leaving the
    // thread MTA — OleInitialize then fails and every OLE clipboard call throws
    // CO_E_NOTINITIALIZED.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args.Contains("--replay"))
        {
            return ScenarioCliRunner.RunAsync(args).GetAwaiter().GetResult();
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .With(new FontManagerOptions
            {
                FontFallbacks =
                [
                    new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") },
                    new FontFallback { FontFamily = new FontFamily("Apple Color Emoji") },
                    new FontFallback { FontFamily = new FontFamily("Noto Color Emoji") }
                ]
            })
            .LogToTrace()
            .UseR3();
}
