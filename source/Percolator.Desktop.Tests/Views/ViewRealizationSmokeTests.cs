// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Percolator.Desktop;
using Percolator.Desktop.Features.Chats.Controls;
using Percolator.Desktop.Features.Chats.Views;
using Percolator.Desktop.Features.Inspector.Views;

namespace Percolator.Desktop.Tests.Views;

/// <summary>
/// Headless realization sweep: every chat-surface view is instantiated, hosted in a real
/// Window, and laid out under BOTH theme variants. This exercises the compiled-XAML paths
/// no unit test or build step covers — ControlTheme inflation, deferred theme-dictionary
/// builds, StaticResource resolution, and compiled-binding DataContext casts. These are
/// the exact mechanisms behind the InvalidCastException (TranscriptMessageRow→VM),
/// KeyNotFoundException (missing Accent* Color keys), and DynamicResourceExtension→IBrush
/// crashes that only surfaced when the views were first rendered live.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class ViewRealizationSmokeTests
{
    // Shared per-assembly session (single dispatcher thread) — see HeadlessTestAppBuilder.
    // Never disposed: other fixtures reuse it, so it isn't cached in a field either
    // (NUnit1032 would force a Dispose that would kill the shared session).
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession
        .GetOrStartForAssembly(typeof(HeadlessTestAppBuilder).Assembly);

    private static IEnumerable<TestCaseData> ViewCases()
    {
        yield return new TestCaseData(new Func<Control>(() => new ChatView())).SetName(nameof(ChatView));
        yield return new TestCaseData(new Func<Control>(() => new ChatsSidebarView())).SetName(nameof(ChatsSidebarView));
        yield return new TestCaseData(new Func<Control>(() => new ChatTranscriptView())).SetName(nameof(ChatTranscriptView));
        yield return new TestCaseData(new Func<Control>(() => new ChatComposer())).SetName(nameof(ChatComposer));
        yield return new TestCaseData(new Func<Control>(() => new EmojiPickerFlyout())).SetName(nameof(EmojiPickerFlyout));
        yield return new TestCaseData(new Func<Control>(() => new ProfileInspectorView())).SetName(nameof(ProfileInspectorView));
        yield return new TestCaseData(new Func<Control>(() => new GroupCreationDialog())).SetName(nameof(GroupCreationDialog));
    }

    [TestCaseSource(nameof(ViewCases))]
    public async Task View_Realizes_And_Lays_Out_In_Dark_And_Light(Func<Control> factory)
    {
        // Dispatch returns a Task that carries dispatcher-thread exceptions — awaiting it
        // is what makes theme-build failures and assertions observable.
        await Session.Dispatch(() =>
        {
            var control = factory();
            // Dialogs are Windows themselves — they cannot be nested as content of
            // another Window ("already has a visual parent TopLevelHost").
            var window = control as Window ?? new Window { Width = 800, Height = 600, Content = control };
            try
            {
                window.Show();

                foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                {
                    // Drives ActualThemeVariantChanged → republishes every DynamicResource
                    // and builds the matching theme-variant dictionary — the two deferred
                    // paths that crashed in production.
                    window.RequestedThemeVariant = variant;
                    Dispatcher.UIThread.RunJobs();
                }

                window.Bounds.Width.Should().BeGreaterThan(0, "the view must measure to a non-zero size");
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
