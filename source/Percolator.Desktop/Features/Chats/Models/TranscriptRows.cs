// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Models;

using System;
using Percolator.Desktop.Features.Chats.ViewModels;

/// <summary>
/// Discriminated transcript row model ([INV-DESKTOP-PRESENTATION-MODELS]) consumed by
/// ChatTranscriptView's DataTemplateSelector — heterogeneous rows without ListBox selection chrome.
/// </summary>
public interface IChatTranscriptItem
{
}

/// <summary>A single chat message bubble row.</summary>
public sealed record TranscriptMessageRow(ChatMessageViewModel Message) : IChatTranscriptItem;

/// <summary>Date separator between message groups ("Today", "Yesterday", or the date).</summary>
public sealed record TranscriptDateSeparatorRow(DateTimeOffset Date) : IChatTranscriptItem;

/// <summary>"N unread messages" divider marking the read boundary on conversation open.</summary>
public sealed record TranscriptUnreadDividerRow(int UnreadCount) : IChatTranscriptItem;

/// <summary>Top-of-transcript "load older messages" affordance / spinner.</summary>
public sealed record TranscriptLoadMoreHeaderRow(bool IsLoading, bool HasOlderMessages) : IChatTranscriptItem;
