// SPECIFICATION GOVERNANCE: Read Percolator.Desktop/spec/ViewModel.spec.md before modifying this file.

namespace Percolator.Desktop.Common.Storage;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Whether outbound read receipts are sent (Signal mutual-reciprocity model, A2).</summary>
public enum ReadReceiptPreference
{
    Send,
    DoNotSend
}

/// <summary>Enter-key behavior in the composer (A5/F3).</summary>
public enum ComposerEnterBehavior
{
    SendOnEnter,
    NewlineOnEnter
}

/// <summary>P2P IP-disclosure consent posture (HAZ-DIRECT-TRANSFER-IP-DISCLOSURE).</summary>
public enum P2pDisclosurePromptPolicy
{
    /// <summary>Named-control default: the disclosure notice appears before every P2P transfer.</summary>
    PromptAlways,

    /// <summary>User opted out via "do not notify me again" — informed consent persisted until revoked.</summary>
    ConsentPersisted
}

/// <summary>Typed accessors for chat-related app settings over the key/value store.</summary>
public static class ChatPreferencesExtensions
{
    private const string ReadReceiptsKey = "chat.readReceipts";
    private const string EnterBehaviorKey = "chat.enterBehavior";
    private const string P2pPromptKey = "chat.p2pDisclosurePrompt";

    public static async Task<ReadReceiptPreference> GetReadReceiptPreferenceAsync(
        this IDesktopSettingsRepository repo, CancellationToken ct = default)
    {
        var v = await repo.GetAppSettingAsync(ReadReceiptsKey, ct).ConfigureAwait(false);
        return Enum.TryParse<ReadReceiptPreference>(v, out var p) ? p : ReadReceiptPreference.Send;
    }

    public static Task SetReadReceiptPreferenceAsync(
        this IDesktopSettingsRepository repo, ReadReceiptPreference value, CancellationToken ct = default) =>
        repo.SetAppSettingAsync(ReadReceiptsKey, value.ToString(), ct);

    public static async Task<ComposerEnterBehavior> GetComposerEnterBehaviorAsync(
        this IDesktopSettingsRepository repo, CancellationToken ct = default)
    {
        var v = await repo.GetAppSettingAsync(EnterBehaviorKey, ct).ConfigureAwait(false);
        return Enum.TryParse<ComposerEnterBehavior>(v, out var p) ? p : ComposerEnterBehavior.SendOnEnter;
    }

    public static Task SetComposerEnterBehaviorAsync(
        this IDesktopSettingsRepository repo, ComposerEnterBehavior value, CancellationToken ct = default) =>
        repo.SetAppSettingAsync(EnterBehaviorKey, value.ToString(), ct);

    public static async Task<P2pDisclosurePromptPolicy> GetP2pDisclosurePromptPolicyAsync(
        this IDesktopSettingsRepository repo, CancellationToken ct = default)
    {
        var v = await repo.GetAppSettingAsync(P2pPromptKey, ct).ConfigureAwait(false);
        return Enum.TryParse<P2pDisclosurePromptPolicy>(v, out var p) ? p : P2pDisclosurePromptPolicy.PromptAlways;
    }

    public static Task SetP2pDisclosurePromptPolicyAsync(
        this IDesktopSettingsRepository repo, P2pDisclosurePromptPolicy value, CancellationToken ct = default) =>
        repo.SetAppSettingAsync(P2pPromptKey, value.ToString(), ct);
}
