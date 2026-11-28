namespace Percolator.Simulator.Features.Shell;

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using R3;

public abstract class ViewModelBase : ObservableValidator, IDisposable
{
    private bool _disposed;
    protected DisposableBag Bag;

    protected virtual void DisposeCore()
    {
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Bag.Dispose();
        DisposeCore();
        GC.SuppressFinalize(this);
    }
}
