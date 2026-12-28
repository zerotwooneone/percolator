// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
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
    }

    // Pure view mechanic — dismisses the editor without saving ([CB-001]).
    private void CancelButton_OnClick(object? sender, RoutedEventArgs e) => Close();
}
