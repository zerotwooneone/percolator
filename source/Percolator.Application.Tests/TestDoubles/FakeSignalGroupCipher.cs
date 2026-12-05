using System.Buffers.Binary;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

namespace Percolator.Application.Tests.TestDoubles;

/// <summary>
/// Deterministic in-memory ISignalGroupCipher fake. The serialized message formats are
/// deliberately opaque to the pipelines under test while preserving sender-key chain,
/// distribution, invalidation, and consent-independent cryptographic state semantics.
/// </summary>
public sealed class FakeSignalGroupCipher : ISignalGroupCipher
{
    private sealed record SenderKeyState(uint ChainId, uint Iteration);
    private readonly Dictionary<(ChannelId, PublicIdentityId, DeviceId), SenderKeyState> _states = [];
    private uint _nextChainId = 1;

    public int CreateDistributionCallCount { get; private set; }
    public int ProcessDistributionCallCount { get; private set; }
    public int EncryptCallCount { get; private set; }
    public int DecryptCallCount { get; private set; }
    public int InvalidateCallCount { get; private set; }
    public DomainError? CreateDistributionError { get; set; }
    public DomainError? ProcessDistributionError { get; set; }
    public DomainError? EncryptError { get; set; }
    public DomainError? DecryptError { get; set; }

    public Task<DomainResult<CreatedSenderKeyDistribution>> CreateDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        CreateDistributionCallCount++;
        if (CreateDistributionError.HasValue)
        {
            return Task.FromResult(DomainResult<CreatedSenderKeyDistribution>.Failure(CreateDistributionError.Value));
        }

        var key = (channelId, senderId, senderDeviceId);
        if (!_states.TryGetValue(key, out var state))
        {
            state = new SenderKeyState(_nextChainId++, 0);
            _states[key] = state;
        }

        var bytes = new byte[1 + 16 + 4 + 4];
        bytes[0] = 0x33;
        channelId.TryWriteBytes(bytes.AsSpan(1, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(17, 4), state.ChainId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(21, 4), state.Iteration);

        return Task.FromResult(DomainResult<CreatedSenderKeyDistribution>.Success(
            new CreatedSenderKeyDistribution(
                new SenderKeyChainId(state.ChainId),
                SenderKeyDistributionMessageBytes.FromSpan(bytes))));
    }

    public Task<DomainResult> ProcessDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyDistributionMessageBytes distributionMessage,
        CancellationToken ct = default)
    {
        ProcessDistributionCallCount++;
        if (ProcessDistributionError.HasValue)
        {
            return Task.FromResult(DomainResult.Failure(ProcessDistributionError.Value));
        }

        if (distributionMessage.Length < 25 || distributionMessage.Span[0] != 0x33)
        {
            return Task.FromResult(DomainResult.Failure(new DomainError(
                "INVALID_SENDER_KEY_DISTRIBUTION", "The fake native distribution message is malformed.")));
        }

        var embeddedChannel = ChannelId.FromBytes(distributionMessage.Span.Slice(1, 16));
        if (embeddedChannel != channelId)
        {
            return Task.FromResult(DomainResult.Failure(new DomainError(
                "DISTRIBUTION_ID_MISMATCH", "The distribution message belongs to a different channel.")));
        }

        var chainId = BinaryPrimitives.ReadUInt32LittleEndian(distributionMessage.Span.Slice(17, 4));
        var iteration = BinaryPrimitives.ReadUInt32LittleEndian(distributionMessage.Span.Slice(21, 4));
        _states[(channelId, senderId, senderDeviceId)] = new SenderKeyState(chainId, iteration);
        return Task.FromResult(DomainResult.Success());
    }

    public Task<DomainResult<SenderKeyMessageBytes>> EncryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> plaintext,
        CancellationToken ct = default)
    {
        EncryptCallCount++;
        if (EncryptError.HasValue)
        {
            return Task.FromResult(DomainResult<SenderKeyMessageBytes>.Failure(EncryptError.Value));
        }

        var key = (channelId, senderId, senderDeviceId);
        if (!_states.TryGetValue(key, out var state))
        {
            return Task.FromResult(DomainResult<SenderKeyMessageBytes>.Failure(new DomainError(
                "SENDER_KEY_NOT_FOUND", "No sender key exists for the sender/device/channel tuple.")));
        }

        var nextIteration = state.Iteration + 1;
        _states[key] = state with { Iteration = nextIteration };

        var bytes = new byte[1 + 16 + 4 + 4 + plaintext.Length];
        bytes[0] = 0x44;
        channelId.TryWriteBytes(bytes.AsSpan(1, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(17, 4), state.ChainId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(21, 4), nextIteration);
        plaintext.Span.CopyTo(bytes.AsSpan(25));

        return Task.FromResult(DomainResult<SenderKeyMessageBytes>.Success(
            SenderKeyMessageBytes.FromSpan(bytes)));
    }

    public Task<DomainResult<byte[]>> DecryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyMessageBytes ciphertext,
        CancellationToken ct = default)
    {
        DecryptCallCount++;
        if (DecryptError.HasValue)
        {
            return Task.FromResult(DomainResult<byte[]>.Failure(DecryptError.Value));
        }

        if (ciphertext.Length < 25 || ciphertext.Span[0] != 0x44)
        {
            return Task.FromResult(DomainResult<byte[]>.Failure(new DomainError(
                "DECRYPTION_FAILED", "The fake native sender-key message is malformed.")));
        }

        var embeddedChannel = ChannelId.FromBytes(ciphertext.Span.Slice(1, 16));
        if (embeddedChannel != channelId)
        {
            return Task.FromResult(DomainResult<byte[]>.Failure(new DomainError(
                "DECRYPTION_FAILED", "The sender-key message belongs to a different channel.")));
        }

        var chainId = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext.Span.Slice(17, 4));
        var iteration = BinaryPrimitives.ReadUInt32LittleEndian(ciphertext.Span.Slice(21, 4));
        if (!_states.TryGetValue((channelId, senderId, senderDeviceId), out var state) || state.ChainId != chainId)
        {
            return Task.FromResult(DomainResult<byte[]>.Failure(new DomainError(
                "GROUP_SESSION_NOT_FOUND", "No group receiver state exists for the sender/device/channel tuple.")));
        }

        if (iteration <= state.Iteration)
        {
            return Task.FromResult(DomainResult<byte[]>.Failure(new DomainError(
                "DUPLICATE_MESSAGE", "The sender-key message iteration has already been consumed.")));
        }

        _states[(channelId, senderId, senderDeviceId)] = state with { Iteration = iteration };
        return Task.FromResult(DomainResult<byte[]>.Success(ciphertext.Span.Slice(25).ToArray()));
    }

    public Task InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        InvalidateCallCount++;
        _states.Remove((channelId, senderId, senderDeviceId));
        return Task.CompletedTask;
    }

    public byte[] CreateDistributionPayloadForTest(ChannelId channelId, uint chainId = 1, uint iteration = 0)
    {
        var bytes = new byte[1 + 16 + 4 + 4];
        bytes[0] = 0x33;
        channelId.TryWriteBytes(bytes.AsSpan(1, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(17, 4), chainId);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(21, 4), iteration);
        return bytes;
    }
}
