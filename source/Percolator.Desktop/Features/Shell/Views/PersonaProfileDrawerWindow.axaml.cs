// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/CodeBehind.spec.md before modifying this file.

using Avalonia.Controls;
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
}
