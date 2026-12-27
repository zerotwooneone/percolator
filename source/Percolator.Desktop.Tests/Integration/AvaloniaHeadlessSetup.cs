namespace Percolator.Desktop.Tests.Integration;

using Avalonia;
using Avalonia.Headless;
using NUnit.Framework;

/// <summary>
/// One-time headless Avalonia bootstrap for the test assembly: VM constructors build
/// Avalonia brushes (<see cref="Avalonia.Media.ImmutableSolidColorBrush"/>) which need an
/// initialized <see cref="AvaloniaLocator"/>. No windows or dispatcher loop are started.
/// </summary>
[SetUpFixture]
internal static class AvaloniaHeadlessSetup
{
    [OneTimeSetUp]
    public static void Initialize()
    {
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .SetupWithoutStarting();
    }
}
