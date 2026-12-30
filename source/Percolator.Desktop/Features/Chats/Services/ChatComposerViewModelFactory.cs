// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

using System;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Desktop.Features.Chats.ViewModels;
using Percolator.Domain.Channels.ValueObjects;

namespace Percolator.Desktop.Features.Chats.Services;

/// <inheritdoc />
public sealed class ChatComposerViewModelFactory : IChatComposerViewModelFactory
{
    private readonly IServiceProvider _serviceProvider;

    public ChatComposerViewModelFactory(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <inheritdoc />
    public ChatComposerViewModel Create(ChannelId channelId) =>
        ActivatorUtilities.CreateInstance<ChatComposerViewModel>(_serviceProvider, channelId);
}
