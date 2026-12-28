// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Percolator.Desktop.Common.Windowing;
using Percolator.Desktop.Features.Shell.ViewModels;

namespace Percolator.Desktop.Features.Shell.Views;

[DialogFor(typeof(PersonaProfileDrawerViewModel))]
public partial class PersonaProfileDrawerWindow : Window
{
    public PersonaProfileDrawerWindow()
    {
        InitializeComponent();
        Opened += (_, _) => DisplayNameInput.Focus();
    }

    // Pure view mechanics ([CB-001]): Escape dismisses without saving; Cancel mirrors it.
    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
