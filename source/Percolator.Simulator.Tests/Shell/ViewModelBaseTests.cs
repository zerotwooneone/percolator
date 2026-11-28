namespace Percolator.Simulator.Tests.Shell;

using System;
using System.ComponentModel.DataAnnotations;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Simulator.Features.Shell;
using R3;

[TestFixture]
public sealed class ViewModelBaseTests
{
    public sealed class TestViewModel : ViewModelBase
    {
        private string _name = string.Empty;

        [Required(ErrorMessage = "Name is required")]
        [MinLength(3, ErrorMessage = "Minimum length is 3")]
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value, true);
        }

        public int DisposeCoreCallCount { get; private set; }

        public void AddToBag(IDisposable disposable)
        {
            disposable.AddTo(ref Bag);
        }

        protected override void DisposeCore()
        {
            DisposeCoreCallCount++;
        }
    }

    [Test]
    public void ObservableValidator_ValidationTriggersProperly()
    {
        var vm = new TestViewModel();

        // Initially no errors before property is set
        vm.HasErrors.Should().BeFalse();

        // Invalid length
        vm.Name = "ab";
        vm.HasErrors.Should().BeTrue();
        vm.GetErrors(nameof(TestViewModel.Name)).Should().NotBeEmpty();

        // Valid
        vm.Name = "Alice";
        vm.HasErrors.Should().BeFalse();
        vm.GetErrors(nameof(TestViewModel.Name)).Should().BeEmpty();
    }

    [Test]
    public void Dispose_DisposesRegisteredDisposablesInBag()
    {
        var vm = new TestViewModel();
        var isDisposed = false;
        var disposable = Disposable.Create(() => isDisposed = true);

        vm.AddToBag(disposable);
        isDisposed.Should().BeFalse();

        vm.Dispose();
        isDisposed.Should().BeTrue();
    }

    [Test]
    public void Dispose_IsIdempotent()
    {
        var vm = new TestViewModel();
        var disposeCount = 0;
        var disposable = Disposable.Create(() => disposeCount++);

        vm.AddToBag(disposable);

        vm.Dispose();
        vm.Dispose();

        disposeCount.Should().Be(1);
        vm.DisposeCoreCallCount.Should().Be(1);
    }
}
