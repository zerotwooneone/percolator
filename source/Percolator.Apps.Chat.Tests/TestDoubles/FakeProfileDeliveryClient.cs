using Percolator.Domain.Common;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.PluginSdk.Profiles;

namespace Percolator.Apps.Chat.Tests.TestDoubles;

public sealed class FakeProfileDeliveryClient : IProfileDeliveryClient
{
    public Dictionary<BlindedProfileLocator, ProfileCiphertextPackage> HostedProfiles { get; } = new();
    public Dictionary<BlindedProfileLocator, uint> HostedRevisions { get; } = new();
    public int FetchCallCount { get; private set; }

    public ValueTask<DomainResult<FetchedProfileSlot>> FetchProfileAsync(
        Uri? endpointUri,
        BlindedProfileLocator locator,
        CancellationToken ct = default)
    {
        FetchCallCount++;
        if (HostedProfiles.TryGetValue(locator, out var package))
        {
            return ValueTask.FromResult(DomainResult<FetchedProfileSlot>.Success(
                new FetchedProfileSlot(package, HostedRevisions.GetValueOrDefault(locator, 1u))));
        }

        return ValueTask.FromResult(DomainResult<FetchedProfileSlot>.Failure(new DomainError("PROFILE_NOT_FOUND", "Profile slot not found.")));
    }

    public ValueTask<DomainResult> UploadProfileAsync(
        Uri? endpointUri,
        BlindedProfileLocator locator,
        ProfileWriteToken writeToken,
        UploadFormToken uploadFormToken,
        ProfileCiphertextPackage package,
        uint revision,
        DateTimeOffset expiresAtUtc,
        CancellationToken ct = default)
    {
        HostedProfiles[locator] = package;
        HostedRevisions[locator] = revision;
        return ValueTask.FromResult(DomainResult.Success());
    }

    public ValueTask<DomainResult> DeleteProfileAsync(
        Uri? endpointUri,
        BlindedProfileLocator locator,
        ProfileWriteToken writeToken,
        CancellationToken ct = default)
    {
        HostedProfiles.Remove(locator);
        return ValueTask.FromResult(DomainResult.Success());
    }
}
