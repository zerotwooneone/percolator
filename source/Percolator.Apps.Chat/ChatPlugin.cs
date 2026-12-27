using Percolator.PluginSdk;
using Percolator.Apps.Chat.Features.Messaging;

namespace Percolator.Apps.Chat;

public sealed class ChatPlugin : IAppPlugin
{
    private readonly SafetyNumberNoticeService _safetyNumberNotices;

    public ChatPlugin(SafetyNumberNoticeService safetyNumberNotices)
    {
        _safetyNumberNotices = safetyNumberNotices ?? throw new ArgumentNullException(nameof(safetyNumberNotices));
    }

    public AppId Id => AppId.Chat;
    public string Name => "Chat";

    public Task StartAsync(CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        _safetyNumberNotices.Dispose();
        return Task.CompletedTask;
    }
}
