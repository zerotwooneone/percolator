namespace Percolator.Desktop.Tests.Integration;

using Avalonia;
using Avalonia.Headless;
using NUnit.Framework;
using Percolator.Desktop;

/// <summary>
/// One-time headless Avalonia bootstrap for the test assembly: VM constructors build
/// Avalonia brushes (<see cref="Avalonia.Media.ImmutableSolidColorBrush"/>) which need an
/// initialized <see cref="AvaloniaLocator"/>. No windows or dispatcher loop are started.
/// The real <see cref="App"/> is configured so <c>SetupWithoutStarting</c> runs its
/// <c>Initialize</c> (XAML load) — view-level tests realize controls against the app's
/// actual merged themes/resources (e.g. the ChatMessageBubble ControlTheme). The DI host
/// in <c>OnFrameworkInitializationCompleted</c> is never started.
/// </summary>
[SetUpFixture]
internal static class AvaloniaHeadlessSetup
{
    [OneTimeSetUp]
    public static void Initialize()
    {
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia()
            .SetupWithoutStarting();

        // SetupWithoutStarting does not run the rendering subsystem initializer, so bind
        // Skia's render interface explicitly — Bitmap encode/decode needs it in service tests.
        Avalonia.Skia.SkiaPlatform.Initialize();

        // SetupWithoutStarting installs an AvaloniaSynchronizationContext on this thread but
        // never pumps it — a stranded context would capture test continuations on a dispatcher
        // that never runs, deadlocking any await that resumes on it.
        SynchronizationContext.SetSynchronizationContext(null);
    }
}
