// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

using Avalonia;
using Avalonia.Headless;
using Percolator.Desktop;

// One shared headless session per test assembly: every HeadlessUnitTestSession.StartNew
// spawns its own dispatcher thread, but AvaloniaObjects capture the dispatcher of the
// thread that created them — statically-cached resources (theme brushes) materialized by
// one session then render on a foreign dispatcher in another → VerifyAccess
// InvalidOperationException ("different thread owns it"). GetOrStartForAssembly returns
// this single session so all UI work runs on one UI thread.
//
// PerAssembly isolation is required: the default PerTest mode wraps every Dispatch in
// AvaloniaLocator.EnterScope() + SetupUnsafe() + dispatcher reset, so a fresh Application
// and Dispatcher are built per dispatch — Skia's IPlatformRenderInterface binding is
// scoped away between dispatches, and objects built in one dispatch are bound to a
// dispatcher that no longer exists by the next. PerAssembly keeps one Application, one
// dispatcher and one unscoped locator for the whole run.
[assembly: AvaloniaTestApplication(typeof(Percolator.Desktop.Tests.HeadlessTestAppBuilder))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace Percolator.Desktop.Tests;

/// <summary>
/// Entry point for <see cref="HeadlessUnitTestSession.GetOrStartForAssembly"/>: a
/// windowing-capable headless session shared by every fixture in this assembly.
/// <c>UseHeadlessDrawing = false</c> keeps layout + resource/theme republish coverage
/// without compositor rendering; <c>UseSkia</c> registers the render interface that
/// font shaping and <see cref="Avalonia.Media.Imaging.Bitmap"/> encode/decode need.
/// </summary>
public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia();
}
