// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
using Avalonia.Input;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.ViewModels;

namespace Percolator.Desktop.Features.Shell.Views;

[DialogFor(typeof(QuickSwitcherViewModel))]
public partial class QuickSwitcherDialog : Window
{
    public QuickSwitcherDialog()
    {
        InitializeComponent();
        Opened += (_, _) => SearchBox.Focus();
    }

    // Arrow-key selection while typing in the search box; Enter/Escape are window
    // KeyBindings (also work when the list has focus). [CB-001] view mechanic only.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not QuickSwitcherViewModel vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
                vm.MoveSelectionUpCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down:
                vm.MoveSelectionDownCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
