// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Desktop.Features.Chats.Services;

/// <summary>
/// Per-channel factory for <see cref="ChatComposerViewModel"/>. Channel-scoped
/// dependencies (IChatService, IRelayedAttachmentUploadService) are resolved inside
/// the channel's DI scope, matching the <see cref="SessionScopeFactory"/> pattern —
/// the factory itself is the only place an <see cref="IServiceProvider"/> may live.
/// </summary>
public interface IChatComposerViewModelFactory
{
    ChatComposerViewModel Create(ChannelId channelId);
}
