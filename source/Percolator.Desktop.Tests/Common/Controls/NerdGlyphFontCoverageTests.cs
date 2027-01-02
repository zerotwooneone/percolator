// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Tests.Common.Controls;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Desktop.Common.Controls;
using Percolator.Desktop.Features.Chats.Services;

/// <summary>
/// Guardrail: every <see cref="NerdGlyph"/> member and every curated
/// <see cref="NerdGlyphCatalogData"/> raw codepoint must resolve to a real glyph in the
/// embedded FiraCode Nerd Font Mono cmap — a hallucinated codepoint fails CI instead of
/// shipping as a silent tofu box. New members are added via scripts/find-nerd-glyph.ps1.
/// </summary>
[TestFixture]
public sealed class NerdGlyphFontCoverageTests
{
    private static readonly Lazy<Dictionary<int, int>> CodepointToGlyphId =
        new(() => LoadCodepointToGlyphId(LocateFont()));

    [Test]
    public void NerdGlyph_AllMembers_ResolveToNonZeroGlyphIdInBundledFont()
    {
        var missing = Enum.GetValues<NerdGlyph>()
            .Where(g => g != NerdGlyph.None)
            .Where(g => !CodepointToGlyphId.Value.TryGetValue((int)g, out var id) || id == 0)
            .Select(g => $"{g} (U+{(int)g:X})")
            .ToList();

        missing.Should().BeEmpty(
            "every NerdGlyph codepoint must exist in FiraCodeNerdFontPropo-Regular.ttf — " +
            "use scripts/find-nerd-glyph.ps1 to look up verified codepoints");
    }

    [Test]
    public void NerdGlyphCatalog_AllRawCodepoints_ResolveToNonZeroGlyphIdInBundledFont()
    {
        var missing = NerdGlyphCatalogData.Entries
            .Where(e => e.IsNerdGlyph)
            .Select(e => (entry: e, codepoint: char.ConvertToUtf32(e.Glyph, 0)))
            .Where(x => !CodepointToGlyphId.Value.TryGetValue(x.codepoint, out var id) || id == 0)
            .Select(x => $"{x.entry.Name} (U+{x.codepoint:X})")
            .ToList();

        missing.Should().BeEmpty(
            "every curated Nerd-glyph codepoint must exist in FiraCodeNerdFontPropo-Regular.ttf");
    }

    [Test]
    public void CmapReader_KnownBogusCodepoint_IsNotCovered()
    {
        // Proves the map isn't trivially permissive — a deliberately wrong codepoint
        // (e.g. an unassigned plane-16 address) must be absent so hallucinations fail.
        CodepointToGlyphId.Value.ContainsKey(0x10FFFE).Should().BeFalse();
    }

    private static string LocateFont()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName, "Percolator.Desktop", "Assets", "Fonts", "FiraCodeNerdFontPropo-Regular.ttf");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            "Could not locate Percolator.Desktop/Assets/Fonts/FiraCodeNerdFontPropo-Regular.ttf " +
            $"by walking up from {AppContext.BaseDirectory}");
    }

    private static ushort U16(byte[] b, int o) => (ushort)((b[o] << 8) | b[o + 1]);
    private static uint U32(byte[] b, int o) =>
        ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];

    /// <summary>codepoint → glyphId from the font's cmap format-4 and format-12 subtables.</summary>
    private static Dictionary<int, int> LoadCodepointToGlyphId(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var tableCount = U16(bytes, 4);
        var cmapOff = -1;
        for (var i = 0; i < tableCount; i++)
        {
            var o = 12 + i * 16;
            if (System.Text.Encoding.ASCII.GetString(bytes, o, 4) == "cmap")
            {
                cmapOff = (int)U32(bytes, o + 8);
            }
        }
        cmapOff.Should().BeGreaterThan(0, "font must have a cmap table");

        var map = new Dictionary<int, int>();
        var subtableCount = U16(bytes, cmapOff + 2);
        for (var i = 0; i < subtableCount; i++)
        {
            var r = cmapOff + 4 + i * 8;
            var sub = cmapOff + (int)U32(bytes, r + 4);
            switch (U16(bytes, sub))
            {
                case 4:
                    ReadFormat4(bytes, sub, map);
                    break;
                case 12:
                    ReadFormat12(bytes, sub, map);
                    break;
            }
        }
        return map;
    }

    private static void ReadFormat4(byte[] b, int sub, Dictionary<int, int> map)
    {
        var segCount = U16(b, sub + 6) / 2;
        var endBase = sub + 14;
        var startBase = endBase + 2 * segCount + 2;
        var deltaBase = startBase + 2 * segCount;
        var roBase = deltaBase + 2 * segCount;
        for (var s = 0; s < segCount; s++)
        {
            int end = U16(b, endBase + 2 * s);
            int start = U16(b, startBase + 2 * s);
            int delta = (short)U16(b, deltaBase + 2 * s);
            int ro = U16(b, roBase + 2 * s);
            for (var c = start; c <= end && c != 0xFFFF; c++)
            {
                int gid;
                if (ro == 0)
                {
                    gid = (c + delta) & 0xFFFF;
                }
                else
                {
                    var addr = roBase + 2 * s + ro + 2 * (c - start);
                    if (addr + 2 > b.Length) continue;
                    gid = U16(b, addr);
                    if (gid != 0) gid = (gid + delta) & 0xFFFF;
                }
                if (gid != 0 && !map.ContainsKey(c))
                {
                    map[c] = gid;
                }
            }
        }
    }

    private static void ReadFormat12(byte[] b, int sub, Dictionary<int, int> map)
    {
        var groupCount = (int)U32(b, sub + 12);
        for (var g = 0; g < groupCount; g++)
        {
            var go = sub + 16 + g * 12;
            var startChar = (long)U32(b, go);
            var endChar = (long)U32(b, go + 4);
            var startGlyph = (long)U32(b, go + 8);
            for (var c = startChar; c <= endChar; c++)
            {
                var gid = (int)(startGlyph + (c - startChar));
                if (gid != 0 && !map.ContainsKey((int)c))
                {
                    map[(int)c] = gid;
                }
            }
        }
    }
}
