namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(AddPersonaDialogViewModel))]
public partial class AddPersonaDialog : Window
{
    public AddPersonaDialog()
    {
        InitializeComponent();
    }
}
