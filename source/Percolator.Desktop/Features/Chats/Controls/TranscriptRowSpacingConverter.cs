// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

/// <summary>
/// Maps <c>ChatMessageViewModel.IsContinuation</c> onto the row's top margin —
/// tight spacing inside a sender group, breathing room between groups.
/// Mirrors the <c>ChatMessageGroupSpacing</c> (0,10,0,0) and
/// <c>ChatMessageContinuationSpacing</c> (0,2,0,0) tokens in Common/Styles/Spacing.axaml;
/// value converters have no resource scope, so the token values are duplicated here.
/// </summary>
public sealed class TranscriptRowSpacingConverter : IValueConverter
{
    public static readonly TranscriptRowSpacingConverter Instance = new();

    private static readonly Thickness GroupStart = new(0, 10, 0, 0);
    private static readonly Thickness Continuation = new(0, 2, 0, 0);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Continuation : GroupStart;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
