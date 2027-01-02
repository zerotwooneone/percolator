// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Integration;

using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Headless;
using Avalonia.Threading;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

[TestFixture]
public sealed class AvaloniaToastServiceTests
{
    // Shared per-assembly session (single dispatcher thread) — see HeadlessTestAppBuilder.
    // Windows/Dispatcher.UIThread.RunJobs must run on that thread, not the runner thread.
    private static HeadlessUnitTestSession Session => HeadlessUnitTestSession
        .GetOrStartForAssembly(typeof(HeadlessTestAppBuilder).Assembly);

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
    public async Task Show_ResolvesManagerOnce_AndForwardsNotification()
    {
        await Session.Dispatch(() =>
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
        }, CancellationToken.None);
    }

    [Test]
    public async Task Show_WhenNoWindow_SuppressesToast()
    {
        await Session.Dispatch(() =>
        {
            var sut = new AvaloniaToastService(
                NullLogger<AvaloniaToastService>.Instance, () => null);

            sut.Show("nowhere", ToastKind.Info);
            Dispatcher.UIThread.RunJobs();
            // Reaching this point without an exception is the contract.
        }, CancellationToken.None);
    }

    [Test]
    public async Task Show_NullWindowAccessorStillGuardsThreading()
    {
        await Session.Dispatch(() =>
        {
            var window = new Window();
            var sut = new TestToastService(window);

            // Show posts back to the UI thread — call it off-thread, then pump.
            Task.Run(() => sut.Show("queued from a worker thread", ToastKind.Warning))
                .GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            sut.Shown.Should().ContainSingle().Which.Title.Should().Be("Heads up");
        }, CancellationToken.None);
    }
}
