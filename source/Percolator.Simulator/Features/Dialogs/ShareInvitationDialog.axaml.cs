namespace Percolator.Simulator.Features.Dialogs;

using Avalonia.Controls;
using Percolator.Common.Windowing;

[DialogFor(typeof(ShareInvitationDialogViewModel))]
public partial class ShareInvitationDialog : Window
{
    public ShareInvitationDialog()
    {
        InitializeComponent();
    }
}
