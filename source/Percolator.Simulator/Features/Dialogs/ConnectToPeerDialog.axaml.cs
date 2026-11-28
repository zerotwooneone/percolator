namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(ConnectToPeerDialogViewModel))]
public partial class ConnectToPeerDialog : Window
{
    public ConnectToPeerDialog()
    {
        InitializeComponent();
    }
}
