// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/implementation-plan.md [DESK-19] before modifying this file.

namespace Percolator.Desktop.Tests.Architecture;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using NUnit.Framework;

/// <summary>
/// Source-file integrity guardrail ([DESK-19] / F31): every .cs/.axaml file under source/
/// is valid UTF-8 without a BOM and has consistent line endings (no mixed CRLF/LF).
/// Port of scripts/verify-code-integrity.ps1 minus its Windows-specific CRLF expectation.
/// </summary>
[TestFixture]
public sealed class SourceIntegrityTests
{
    [Test]
    public void SourceFiles_AreValidUtf8NoBomAndConsistentLineEndings()
    {
        var sourceDir = FindRepoRoot();
        var sep = Path.DirectorySeparatorChar;
        var objSeg = $"{sep}obj{sep}";
        var binSeg = $"{sep}bin{sep}";
        var files = Directory.EnumerateFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(sourceDir, "*.axaml", SearchOption.AllDirectories))
            .Where(f => !f.Contains(objSeg) && !f.Contains(binSeg))
            .ToList();
        files.Should().HaveCountGreaterThan(1000,
            "source glob matched only {0} files — repo layout changed, test is not scanning the tree", files.Count);

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var violations = new List<string>();
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                violations.Add($"{file}: UTF-8 BOM");
                continue;
            }

            string text;
            try { text = utf8.GetString(bytes); }
            catch (DecoderFallbackException)
            {
                violations.Add($"{file}: not valid UTF-8");
                continue;
            }

            var bareLf = 0; var crlf = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else if (text[i] == '\n') bareLf++;
            }
            if (crlf > 0 && bareLf > 0)
            {
                violations.Add($"{file}: mixed CRLF/LF line endings");
            }
        }

        violations.Should().BeEmpty("source files must be BOM-free valid UTF-8 with consistent line endings");
    }

    // Copy of DesktopArchitectureBoundaryTests.FindRepoRoot (private there — duplicate, do not share).
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Percolator.sln")))
        {
            dir = dir.Parent;
        }

        Assert.That(dir, Is.Not.Null,
            "could not locate Percolator.sln walking up from test output — repository layout changed");
        return dir!.FullName;
    }
}
