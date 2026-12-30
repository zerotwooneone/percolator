// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/View.spec.md before modifying this file.

namespace Percolator.Desktop.Features.Chats.Controls;

using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Percolator.Desktop.Features.Chats.Models;
using Percolator.Desktop.Features.Chats.ViewModels;

/// <summary>
/// Dispatches <see cref="IChatTranscriptItem"/> contract rows onto their DataTemplates
/// (F2 heterogeneous rows without ListBox selection chrome). Each slot property is a
/// normal <see cref="DataTemplate"/> declared in ChatTranscriptView.axaml resources, so
/// compiled bindings + x:DataType stay intact per row type ([VIEW-001]).
/// </summary>
/// <remarks>
/// A <see cref="RecyclingElementFactory"/>, not a plain IDataTemplate: the per-row-type
/// template keys drive separate RecyclePool buckets, so a realized
/// <see cref="ChatMessageBubble"/> can never be recycled onto a date-separator/divider
/// row (or vice versa). Without keyed pools a recycled control receives a wrong-typed
/// DataContext and its ControlTheme's compiled casts throw
/// <see cref="System.InvalidCastException"/> on scroll.
/// </remarks>
public sealed class ChatTranscriptTemplateSelector : RecyclingElementFactory
{
    private const string MessageKey = "Message";
    private const string DateSeparatorKey = "DateSeparator";
    private const string UnreadDividerKey = "UnreadDivider";
    private const string LoadMoreHeaderKey = "LoadMoreHeader";

    public IDataTemplate? MessageTemplate
    {
        set => SetTemplate(MessageKey, value);
    }

    public IDataTemplate? DateSeparatorTemplate
    {
        set => SetTemplate(DateSeparatorKey, value);
    }

    public IDataTemplate? UnreadDividerTemplate
    {
        set => SetTemplate(UnreadDividerKey, value);
    }

    public IDataTemplate? LoadMoreHeaderTemplate
    {
        set => SetTemplate(LoadMoreHeaderKey, value);
    }

    protected override string OnSelectTemplateKeyCore(object? dataContext, Control? owner) =>
        dataContext switch
        {
            ChatMessageViewModel => MessageKey,
            TranscriptDateSeparatorRow => DateSeparatorKey,
            TranscriptUnreadDividerRow => UnreadDividerKey,
            TranscriptLoadMoreHeaderRow => LoadMoreHeaderKey,
            _ => base.OnSelectTemplateKeyCore(dataContext, owner),
        };

    private void SetTemplate(string key, IDataTemplate? template)
    {
        if (template is null)
        {
            Templates.Remove(key);
        }
        else
        {
            Templates[key] = template;
        }
    }
}
