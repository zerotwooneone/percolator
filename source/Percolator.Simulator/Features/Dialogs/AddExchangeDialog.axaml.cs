namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(AddExchangeDialogViewModel))]
public partial class AddExchangeDialog : Window
{
    public AddExchangeDialog()
    {
        InitializeComponent();
    }
}
