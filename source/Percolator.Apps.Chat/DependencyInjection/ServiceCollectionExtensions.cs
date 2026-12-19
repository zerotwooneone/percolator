using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.GroupInvitations;
using Percolator.Apps.Chat.Features.Media;
using Percolator.Apps.Chat.Features.Messaging;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Apps.Chat.Ingress;
using Percolator.PluginSdk;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Apps.Chat.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddChatApp(this IServiceCollection services)
    {
        services.AddSingleton<IAppPlugin, ChatPlugin>();
        services.AddSingleton<IAppIngressFilter, ChatIngressFilter>();
        services.AddScoped<IAppPayloadHandler, ChatPayloadHandler>();
        services.AddScoped<IInitialHandshakePayloadProvider, ChatInitialPayloadProvider>();
        services.AddScoped<IChatService, ChatService>();
        services.AddScoped<IProfileSyncWorkflow, ProfileSyncWorkflow>();
        services.AddScoped<IGroupRosterProfileSyncService, GroupRosterProfileSyncService>();
        services.AddScoped<ChatMediaService>();
        services.AddScoped<GroupInvitationService>();
        services.AddScoped<Features.Groups.IGroupLifecycleService, Features.Groups.GroupLifecycleService>();

        return services;
    }
}
