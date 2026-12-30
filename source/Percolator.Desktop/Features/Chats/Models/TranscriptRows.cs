// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;

/// <summary>
/// Discriminated transcript row model ([INV-DESKTOP-PRESENTATION-MODELS]) consumed by
/// ChatTranscriptView's RecyclingElementFactory — heterogeneous rows without ListBox
/// selection chrome. Message rows are <c>ChatMessageViewModel</c> itself (it implements
/// this marker) so the bubble's DataContext is never a transient wrapper type.
/// </summary>
public interface IChatTranscriptItem
{
}

/// <summary>Date separator between message groups ("Today", "Yesterday", or the date).</summary>
public sealed record TranscriptDateSeparatorRow(DateTimeOffset Date) : IChatTranscriptItem;

/// <summary>"N unread messages" divider marking the read boundary on conversation open.</summary>
public sealed record TranscriptUnreadDividerRow(int UnreadCount) : IChatTranscriptItem
{
    /// <summary>Singular/plural-aware label ("1 unread message" / "N unread messages").</summary>
    public string Label => UnreadCount == 1 ? "1 unread message" : $"{UnreadCount} unread messages";
}

/// <summary>Top-of-transcript "load older messages" affordance / spinner.</summary>
public sealed record TranscriptLoadMoreHeaderRow(bool IsLoading, bool HasOlderMessages) : IChatTranscriptItem;
