namespace Percolator.Desktop.Tests.Common.Services;

using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

[TestFixture]
public sealed class LauncherServiceTests
{
    [Test]
    public void BuildRevealStartInfo_PathRidesInTheSelectArgument()
    {
        // The path must share the /select, argument — a separate arg and
        // comma-containing paths both misparse explorer's command line.
        const string path = @"C:\Users\me\Downloads\export,final";

        var psi = LauncherService.BuildRevealStartInfo(path);

        psi.FileName.Should().Be("explorer.exe");
        psi.UseShellExecute.Should().BeFalse();
        psi.ArgumentList.Should().ContainSingle().Which.Should().Be($"/select,{path}");
    }
}
