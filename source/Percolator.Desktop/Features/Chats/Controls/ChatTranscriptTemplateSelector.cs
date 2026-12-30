// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Percolator.Desktop.Features.Chats.Models;

/// <summary>
/// Dispatches <see cref="IChatTranscriptItem"/> contract rows onto their DataTemplates
/// (F2 heterogeneous rows without ListBox selection chrome). Each slot property is a
/// normal <see cref="DataTemplate"/> declared in ChatTranscriptView.axaml resources, so
/// compiled bindings + x:DataType stay intact per row type ([VIEW-001]).
/// </summary>
public sealed class ChatTranscriptTemplateSelector : IDataTemplate
{
    public IDataTemplate? MessageTemplate { get; set; }
    public IDataTemplate? DateSeparatorTemplate { get; set; }
    public IDataTemplate? UnreadDividerTemplate { get; set; }
    public IDataTemplate? LoadMoreHeaderTemplate { get; set; }

    public bool Match(object? data) => data is IChatTranscriptItem;

    public Control? Build(object? param) => param switch
    {
        TranscriptMessageRow => MessageTemplate?.Build(param) ?? Empty(),
        TranscriptDateSeparatorRow => DateSeparatorTemplate?.Build(param) ?? Empty(),
        TranscriptUnreadDividerRow => UnreadDividerTemplate?.Build(param) ?? Empty(),
        TranscriptLoadMoreHeaderRow => LoadMoreHeaderTemplate?.Build(param) ?? Empty(),
        _ => Empty(),
    };

    private static Control Empty() => new TextBlock();
}
