// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common;

using System.Collections.Generic;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

/// <summary>
/// <see cref="DialogService.SelectHostIndex"/> picks which window hosts a
/// <see cref="FluentAvalonia.UI.Controls.ContentDialog"/> overlay. Prompts raised
/// from modal dialogs must host on that dialog's window — hosting on MainWindow
/// leaves the prompt behind an unreachable modal.
/// </summary>
[TestFixture]
internal sealed class DialogServiceTests
{
    [Test]
    public void SelectHostIndex_prefers_the_visible_active_dialog_over_main_window()
    {
        var windows = new List<(bool IsVisible, bool IsActive)>
        {
            (true, false),  // MainWindow — deactivated while a modal dialog is shown
            (true, true),   // Add Connection — the active modal
        };

        DialogService.SelectHostIndex(windows).Should().Be(1,
            "an active modal dialog hosts prompts on itself, not on MainWindow");
    }

    [Test]
    public void SelectHostIndex_returns_the_active_window_even_when_it_is_main()
    {
        var windows = new List<(bool IsVisible, bool IsActive)>
        {
            (true, true),   // MainWindow — active
            (true, false),  // transient non-active window
        };

        DialogService.SelectHostIndex(windows).Should().Be(0);
    }

    [Test]
    public void SelectHostIndex_falls_back_to_last_visible_when_nothing_is_active()
    {
        var windows = new List<(bool IsVisible, bool IsActive)>
        {
            (true, false),
            (true, false),
        };

        DialogService.SelectHostIndex(windows).Should().Be(1,
            "with no active window (e.g. focus on another app) the topmost shown window hosts");
    }

    [Test]
    public void SelectHostIndex_skips_hidden_windows()
    {
        var windows = new List<(bool IsVisible, bool IsActive)>
        {
            (true, true),    // active
            (false, true),   // hidden + active — must not host
            (false, false),  // hidden
        };

        DialogService.SelectHostIndex(windows).Should().Be(0);
    }

    [Test]
    public void SelectHostIndex_returns_minus_one_when_nothing_is_visible()
    {
        var windows = new List<(bool IsVisible, bool IsActive)>
        {
            (false, false),
            (false, true),
        };

        DialogService.SelectHostIndex(windows).Should().Be(-1,
            "the caller falls back to MainWindow");
    }
}
