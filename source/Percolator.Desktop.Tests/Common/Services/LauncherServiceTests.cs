namespace Percolator.Desktop.Tests.Common.Services;

using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Services;

[TestFixture]
public sealed class LauncherServiceTests
{
    [Test]
    public void BuildRevealStartInfo_OnlyThePathIsQuoted()
    {
        // explorer.exe misparses a quoted "/select,..." switch — the switch must
        // stay bare and only the path is quoted (handles spaces and commas).
        const string path = @"C:\Users\me\Downloads\export,final";

        var psi = LauncherService.BuildRevealStartInfo(path);

        psi.FileName.Should().Be("explorer.exe");
        psi.UseShellExecute.Should().BeFalse();
        psi.Arguments.Should().Be($"/select,\"{path}\"");
    }

    [Test]
    public void BuildRevealStartInfo_PathWithSpaces_QuotesOnlyThePath()
    {
        // Regression: ArgumentList would emit "/select,C:\My Dir\file" — explorer
        // ignores a quoted switch and opens Documents instead of selecting.
        const string path = @"C:\Users\My User\bundle file";

        var psi = LauncherService.BuildRevealStartInfo(path);

        psi.Arguments.Should().Be("/select,\"C:\\Users\\My User\\bundle file\"");
        psi.Arguments.Should().StartWith("/select,\"");
    }
}
