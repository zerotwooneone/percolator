namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(LinkExchangeDialogViewModel))]
public partial class LinkExchangeDialog : Window
{
    public LinkExchangeDialog()
    {
        InitializeComponent();
    }
}
