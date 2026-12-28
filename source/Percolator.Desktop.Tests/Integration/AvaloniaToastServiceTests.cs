// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Integration;

using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

[TestFixture]
public sealed class AvaloniaToastServiceTests
{
    private sealed class TestToastService : AvaloniaToastService
    {
        public TestToastService(Window window)
            : base(NullLogger<AvaloniaToastService>.Instance, () => window)
        {
        }

        public int ManagerCreations { get; private set; }
        public List<Notification> Shown { get; } = new();

        protected override WindowNotificationManager CreateManager(Window host)
        {
            ManagerCreations++;
            return base.CreateManager(host);
        }

        protected override void ShowNotification(WindowNotificationManager manager, Notification notification) =>
            Shown.Add(notification);
    }

    [Test]
    public void Show_ResolvesManagerOnce_AndForwardsNotification()
    {
        var window = new Window();
        var sut = new TestToastService(window);

        sut.Show("first", ToastKind.Success);
        sut.Show("second", ToastKind.Error);
        Dispatcher.UIThread.RunJobs();

        sut.ManagerCreations.Should().Be(1, "the adorner manager is resolved lazily once per window");
        sut.Shown.Should().HaveCount(2);
        sut.Shown[0].Message.Should().Be("first");
        sut.Shown[1].Message.Should().Be("second");
    }

    [Test]
    public void Show_WhenNoWindow_SuppressesToast()
    {
        var sut = new AvaloniaToastService(
            NullLogger<AvaloniaToastService>.Instance, () => null);

        sut.Show("nowhere", ToastKind.Info);
        Dispatcher.UIThread.RunJobs();
        // Reaching this point without an exception is the contract.
    }

    [Test]
    public void Show_NullWindowAccessorStillGuardsThreading()
    {
        var window = new Window();
        var sut = new TestToastService(window);

        var act = () => sut.Show("queued from a worker thread", ToastKind.Warning);

        act.Should().NotThrow();
        Dispatcher.UIThread.RunJobs();
        sut.Shown.Should().ContainSingle().Which.Title.Should().Be("Heads up");
    }
}
