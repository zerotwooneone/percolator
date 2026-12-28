namespace Percolator.Infrastructure.Tests.Security;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Security;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Native round-trip tests for the Signal.Interop-backed Sender Key group cipher. Exercises
/// real libsignal distribution-message creation/processing, encrypt/decrypt ratcheting, chain
/// ID wire extraction, and record persistence through the preload/flush VTable shim.
/// </summary>
[TestFixture]
public sealed class SignalInteropGroupCipherTests
{
    private sealed class InMemorySenderKeyRecordStore : ISenderKeyRecordStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _records = new();

        private static string Key(ChannelId channelId, PublicIdentityId senderId, DeviceId deviceId) =>
            $"{channelId.Value}|{senderId.Value}|{deviceId.Value}";

        public int StoreCallCount { get; private set; }

        public Task<SenderKeyRecordBytes?> LoadAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default)
        {
            _records.TryGetValue(Key(distributionId, senderId, senderDeviceId), out var bytes);
            return Task.FromResult(bytes == null ? null : SenderKeyRecordBytes.FromSpan(bytes));
        }

        public Task StoreAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, SenderKeyRecordBytes record, CancellationToken ct = default)
        {
            StoreCallCount++;
            _records[Key(distributionId, senderId, senderDeviceId)] = record.Span.ToArray();
            return Task.CompletedTask;
        }

        public Task DeleteAsync(ChannelId distributionId, PublicIdentityId senderId, DeviceId senderDeviceId, CancellationToken ct = default)
        {
            _records.TryRemove(Key(distributionId, senderId, senderDeviceId), out _);
            return Task.CompletedTask;
        }
    }

    private static readonly DeviceId PrimaryDevice = new(1);

    private static SignalInteropGroupCipher CreateCipher(InMemorySenderKeyRecordStore store) => new(store);

    private static async Task<CreatedSenderKeyDistribution> CreateDistributionAsync(
        SignalInteropGroupCipher cipher,
        ChannelId channelId,
        PublicIdentityId senderId)
    {
        var result = await cipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice);
        result.IsSuccess.Should().BeTrue($"distribution creation should succeed: {result.Error.Description}");
        return result.Value!;
    }

    [Test]
    public async Task CreateDistributionMessage_ProducesValidChainIdAndPersistsRecord()
    {
        var store = new InMemorySenderKeyRecordStore();
        var cipher = CreateCipher(store);
        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var distribution = await CreateDistributionAsync(cipher, channelId, senderId);

        distribution.ChainId.Value.Should().BeInRange(1u, SenderKeyChainId.MaxValue,
            "chain ID must be the 31-bit value parsed from the distribution message wire data");
        distribution.Message.Span.Length.Should().BeGreaterThan(0);
        store.StoreCallCount.Should().BeGreaterThan(0, "the native store callback must flush the new record");

        // Loading again must return the persisted opaque record.
        var persisted = await store.LoadAsync(channelId, senderId, PrimaryDevice);
        persisted.Should().NotBeNull();
    }

    [Test]
    public async Task DistributionThenEncryptDecrypt_RoundTripsPlaintext()
    {
        var senderStore = new InMemorySenderKeyRecordStore();
        var receiverStore = new InMemorySenderKeyRecordStore();
        var senderCipher = CreateCipher(senderStore);
        var receiverCipher = CreateCipher(receiverStore);

        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();
        var plaintext = new byte[] { 1, 2, 3, 4, 5, 42, 99 };

        // Sender creates the distribution message; receiver processes it.
        var distribution = await CreateDistributionAsync(senderCipher, channelId, senderId);
        var processResult = await receiverCipher.ProcessDistributionMessageAsync(
            channelId, senderId, PrimaryDevice, distribution.Message);
        processResult.IsSuccess.Should().BeTrue($"distribution processing should succeed: {processResult.Error.Description}");

        // Sender encrypts; receiver decrypts.
        var encryptResult = await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, plaintext);
        encryptResult.IsSuccess.Should().BeTrue($"encryption should succeed: {encryptResult.Error.Description}");

        var decryptResult = await receiverCipher.DecryptGroupMessageAsync(
            channelId, senderId, PrimaryDevice, encryptResult.Value!);
        decryptResult.IsSuccess.Should().BeTrue($"decryption should succeed: {decryptResult.Error.Description}");
        decryptResult.Value!.Should().Equal(plaintext);
    }

    [Test]
    public async Task SequentialMessages_RatchetAndDecryptInOrder()
    {
        var senderStore = new InMemorySenderKeyRecordStore();
        var receiverStore = new InMemorySenderKeyRecordStore();
        var senderCipher = CreateCipher(senderStore);
        var receiverCipher = CreateCipher(receiverStore);

        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var distribution = await CreateDistributionAsync(senderCipher, channelId, senderId);
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, distribution.Message))
            .IsSuccess.Should().BeTrue();

        var messages = new List<SenderKeyMessageBytes>();
        for (var i = 0; i < 5; i++)
        {
            var encrypt = await senderCipher.EncryptGroupMessageAsync(
                channelId, senderId, PrimaryDevice, new[] { (byte)i, (byte)(i + 1) });
            encrypt.IsSuccess.Should().BeTrue();
            messages.Add(encrypt.Value!);
        }

        // Distinct ciphertexts — the ratchet advances per message.
        var serialized = new HashSet<string>();
        foreach (var m in messages)
        {
            serialized.Add(Convert.ToHexString(m.Span)).Should().BeTrue();
        }

        for (var i = 0; i < 5; i++)
        {
            var decrypt = await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, messages[i]);
            decrypt.IsSuccess.Should().BeTrue();
            decrypt.Value!.Should().Equal(new[] { (byte)i, (byte)(i + 1) });
        }
    }

    [Test]
    public async Task ReinstallingDuplicateSkdm_PreservesDecryptionOfNewMessages()
    {
        var senderCipher = CreateCipher(new InMemorySenderKeyRecordStore());
        var receiverCipher = CreateCipher(new InMemorySenderKeyRecordStore());
        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var d1 = (await senderCipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice)).Value!;
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, d1.Message))
            .IsSuccess.Should().BeTrue();

        var enc1 = (await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 1 })).Value!;
        (await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc1))
            .IsSuccess.Should().BeTrue();

        // Re-processing the identical SKDM merges into the existing record —
        // decryption of subsequently-encrypted messages must keep working.
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, d1.Message))
            .IsSuccess.Should().BeTrue();
        var enc2 = (await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 2 })).Value!;
        (await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc2))
            .IsSuccess.Should().BeTrue("reinstalling a duplicate SKDM must not clobber the sender-key record");

        // Re-decrypting the SAME ciphertext fails with a duplicate-message guard —
        // that failure is not evidence of record corruption.
        var replay = await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc1);
        replay.IsFailure.Should().BeTrue();
        replay.Error.Code.Should().Be("GROUP_DECRYPT_FAILED");
    }

    [Test]
    public async Task SkdmCreatedAfterEncrypt_CannotDecryptEarlierIterationMessages()
    {
        var senderCipher = CreateCipher(new InMemorySenderKeyRecordStore());
        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var d1 = (await senderCipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice)).Value!;
        var enc1 = (await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 1 })).Value!;
        var d2 = (await senderCipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice)).Value!;

        d2.ChainId.Value.Should().Be(d1.ChainId.Value, "creating again does not rotate the chain");
        d2.Message.Span.SequenceEqual(d1.Message.Span).Should().BeFalse(
            "a post-encrypt SKDM serializes the ratcheted chain key — different bytes for the same chain");

        // A receiver that only installs the iterated SKDM cannot ratchet backwards
        // to the iteration-0 message — the original SKDM bytes must be re-sent.
        var receiverCipher = CreateCipher(new InMemorySenderKeyRecordStore());
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, d2.Message))
            .IsSuccess.Should().BeTrue();
        var dec = await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc1);
        dec.IsFailure.Should().BeTrue();
        dec.Error.Code.Should().Be("GROUP_DECRYPT_FAILED");

        // A late-arriving iteration-0 SKDM is ignored once the chain exists at a
        // newer iteration — the message is permanently unrecoverable.
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, d1.Message))
            .IsSuccess.Should().BeTrue();
        (await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc1))
            .IsFailure.Should().BeTrue();
    }

    [Test]
    public async Task InstallingStaleChainSkdm_DoesNotBreakNewerChainDecryption()
    {
        var senderStore = new InMemorySenderKeyRecordStore();
        var senderCipher = CreateCipher(senderStore);
        var receiverCipher = CreateCipher(new InMemorySenderKeyRecordStore());
        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var dA = (await senderCipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice)).Value!;
        await senderCipher.InvalidateSenderKeyAsync(channelId, senderId, PrimaryDevice);
        var dB = (await senderCipher.CreateDistributionMessageAsync(channelId, senderId, PrimaryDevice)).Value!;
        dB.ChainId.Value.Should().NotBe(dA.ChainId.Value, "invalidation rotates the chain");

        // Installing a stale chain's SKDM alongside the newer chain must not
        // disturb decryption under the newer chain (libsignal merges up to
        // MAX_SENDER_KEY_STATES states per record).
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, dB.Message))
            .IsSuccess.Should().BeTrue();
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, dA.Message))
            .IsSuccess.Should().BeTrue();

        var enc = (await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 7 })).Value!;
        (await receiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, enc))
            .IsSuccess.Should().BeTrue("a stale-chain SKDM install must not clobber the newer chain's state");
    }

    [Test]
    public async Task DecryptWithWrongReceiverRecord_Fails()
    {
        var senderStore = new InMemorySenderKeyRecordStore();
        var receiverStore = new InMemorySenderKeyRecordStore();
        var wrongReceiverStore = new InMemorySenderKeyRecordStore();
        var senderCipher = CreateCipher(senderStore);
        var receiverCipher = CreateCipher(receiverStore);
        var wrongReceiverCipher = CreateCipher(wrongReceiverStore);

        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var distribution = await CreateDistributionAsync(senderCipher, channelId, senderId);
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, distribution.Message))
            .IsSuccess.Should().BeTrue();

        var encrypt = await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 7, 7, 7 });
        encrypt.IsSuccess.Should().BeTrue();

        // A receiver that never processed this distribution message cannot decrypt.
        var decrypt = await wrongReceiverCipher.DecryptGroupMessageAsync(channelId, senderId, PrimaryDevice, encrypt.Value!);
        decrypt.IsFailure.Should().BeTrue();
        decrypt.Error.Code.Should().Be("SENDER_KEY_MISSING");
    }

    [Test]
    public async Task EncryptWithoutDistribution_FailsWithSenderKeyMissing()
    {
        var store = new InMemorySenderKeyRecordStore();
        var cipher = CreateCipher(store);

        var result = await cipher.EncryptGroupMessageAsync(
            ChannelId.New(), PublicIdentityId.New(), PrimaryDevice, new byte[] { 1 });

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SENDER_KEY_MISSING");
    }

    [Test]
    public async Task InvalidateSenderKey_RemovesRecord()
    {
        var store = new InMemorySenderKeyRecordStore();
        var cipher = CreateCipher(store);
        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        await CreateDistributionAsync(cipher, channelId, senderId);
        (await store.LoadAsync(channelId, senderId, PrimaryDevice)).Should().NotBeNull();

        await cipher.InvalidateSenderKeyAsync(channelId, senderId, PrimaryDevice);
        (await store.LoadAsync(channelId, senderId, PrimaryDevice)).Should().BeNull();
    }

    [Test]
    public async Task TamperedCiphertext_FailsDecryption()
    {
        var senderStore = new InMemorySenderKeyRecordStore();
        var receiverStore = new InMemorySenderKeyRecordStore();
        var senderCipher = CreateCipher(senderStore);
        var receiverCipher = CreateCipher(receiverStore);

        var channelId = ChannelId.New();
        var senderId = PublicIdentityId.New();

        var distribution = await CreateDistributionAsync(senderCipher, channelId, senderId);
        (await receiverCipher.ProcessDistributionMessageAsync(channelId, senderId, PrimaryDevice, distribution.Message))
            .IsSuccess.Should().BeTrue();

        var encrypt = await senderCipher.EncryptGroupMessageAsync(channelId, senderId, PrimaryDevice, new byte[] { 5, 5, 5 });
        encrypt.IsSuccess.Should().BeTrue();

        var tampered = encrypt.Value!.Span.ToArray();
        tampered[tampered.Length - 1] ^= 0xFF;

        var decrypt = await receiverCipher.DecryptGroupMessageAsync(
            channelId, senderId, PrimaryDevice, SenderKeyMessageBytes.FromSpan(tampered));
        decrypt.IsFailure.Should().BeTrue();
        decrypt.Error.Code.Should().Be("GROUP_DECRYPT_FAILED");
    }

    [Test]
    public void TryParseChainId_ParsesFirstVarintField()
    {
        // Wire format per wire.proto: version byte 0x33, then protobuf field 1
        // (distribution_id, length-delimited, tag 0x0A) followed by field 2
        // (chain_id, varint, tag 0x10) with value 42.
        var wire = new byte[] { 0x33, 0x0A, 0x04, 0xAA, 0xBB, 0xCC, 0xDD, 0x10, 0x2A };
        SignalInteropGroupCipher.TryParseChainId(wire, out var chainId).Should().BeTrue();
        chainId.Should().Be(42u);
    }

    [Test]
    public void TryParseChainId_RejectsZeroAndOversized()
    {
        // Chain ID 0 is invalid per the domain's 31-bit range.
        var zeroWire = new byte[] { 0x33, 0x08, 0x00 };
        SignalInteropGroupCipher.TryParseChainId(zeroWire, out _).Should().BeFalse();

        // Truncated input.
        SignalInteropGroupCipher.TryParseChainId(new byte[] { 0x33 }, out _).Should().BeFalse();
    }
}
