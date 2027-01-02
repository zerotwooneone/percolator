// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Tests;

using Avalonia.Headless;
using NUnit.Framework;

/// <summary>
/// One-time headless Avalonia bootstrap for the whole test assembly (root namespace, so
/// NUnit runs it before ANY fixture regardless of --filter): starts the shared
/// per-assembly <see cref="HeadlessUnitTestSession"/> whose dispatcher thread becomes
/// the process's UI thread. All platform init (AvaloniaLocator, Skia render interface,
/// XAML load) happens on that thread inside <see cref="HeadlessTestAppBuilder"/> —
/// the previous <c>SetupWithoutStarting</c> bootstrap ran on the NUnit runner thread,
/// which split object/dispatcher ownership across threads (VerifyAccess failures).
/// The session is never disposed — it must outlive every fixture.
/// </summary>
[SetUpFixture]
internal static class AvaloniaHeadlessSetup
{
    [OneTimeSetUp]
    public static void Initialize()
    {
        var session = HeadlessUnitTestSession.GetOrStartForAssembly(
            typeof(HeadlessTestAppBuilder).Assembly);
        // App init is lazy — it runs on the session's UI thread on the FIRST dispatched
        // work item. Dispatch a no-op now so platform services (AvaloniaLocator, Skia,
        // Dispatcher.UIThread) are bound before any runner-thread test constructs VMs,
        // brushes or bitmaps that depend on them.
        session.Dispatch(() => { }, CancellationToken.None).GetAwaiter().GetResult();
    }
}
