namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(NewGroupDialogViewModel))]
public partial class NewGroupDialog : Window
{
    public NewGroupDialog()
    {
        InitializeComponent();
    }
}
