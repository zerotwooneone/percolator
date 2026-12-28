// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Transports.ViewModels;

namespace Percolator.Desktop.Features.Transports.Views;

[DialogFor(typeof(AddConnectionDialogViewModel))]
public partial class AddConnectionDialog : Window
{
    public AddConnectionDialog()
    {
        InitializeComponent();
        Opened += (_, _) => FocusPrimaryInput();
    }

    // [CB-001] view mechanic only: focus the input of whichever tab is shown first.
    private void FocusPrimaryInput()
    {
        if (DataContext is AddConnectionDialogViewModel { SelectedTabIndex: 1 })
        {
            RelayEndpointInputBox.Focus();
        }
        else
        {
            PeerInvitationInputBox.Focus();
        }
    }
}
