using System.Threading.Tasks;
using Avalonia.Controls;
using Percolator.Simulator.Features.Shell;

namespace Percolator.Common.Windowing;

public interface IWindowManager
{
    void Show<TViewModel>() where TViewModel : ViewModelBase;
    Task ShowDialogAsync<TViewModel>(Window? owner = null) where TViewModel : ViewModelBase;
    Task ShowDialogAsync<TViewModel, TData>(TData parameter, Window? owner = null) where TViewModel : ViewModelBase;
    Task<TResult?> ShowDialogAsync<TViewModel, TResult>(Window? owner = null) where TViewModel : ViewModelBase;
    Task<TResult?> ShowDialogAsync<TViewModel, TData, TResult>(TData parameter, Window? owner = null) where TViewModel : ViewModelBase;
    Window? GetActiveWindow();
}
