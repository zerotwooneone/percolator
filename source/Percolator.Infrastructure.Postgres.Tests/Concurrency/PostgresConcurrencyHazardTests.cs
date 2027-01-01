namespace Percolator.Infrastructure.Postgres.Tests.Concurrency;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Hosting;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Percolator.Infrastructure.Postgres.Persistence.Repositories;
using Percolator.Infrastructure.Postgres.Tests.TestSupport;

/// <summary>
/// Tier-3 concurrency hazards (§4.2): the races SQLite's single-writer lock masked.
/// Contenders are released on a shared <see cref="Barrier"/> — zero Task.Delay — and
/// assertions cover outcome sets only, never scheduling internals.
/// </summary>
[TestFixture]
public sealed class PostgresConcurrencyHazardTests
{
    private static readonly IdentityKey TestKey =
        IdentityKey.FromBytes(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    [SetUp]
    public Task SetUp() => PostgresFixture.ResetAsync();

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    [Test]
    public async Task OpkDispense_ConcurrentConsumers_DispenseDistinctKeys()
    {
        const int opkCount = 3;
        const int consumerCount = 8;
        var repo = new PostgresRelayPreKeyRepository(PostgresFixture.ContextFactory);
        var account = new RelayDeviceAccountId(PublicIdentityId.New(), DeviceId.Primary);

        var opks = Enumerable.Range(0, opkCount)
            .Select(i => ((uint)(1 + i), DhPublicKey.FromSpan(RandomBytes(32))))
            .ToArray();

        var bundle = RelayHostedPreKeyBundle.Rehydrate(
            account,
            new RegistrationId(1u),
            IdentityKey.FromSpan(RandomBytes(32)),
            DhPublicKey.FromSpan(RandomBytes(32)),
            DeviceLinkProof.FromSpan(RandomBytes(64)),
            SignedPreKeyId.First,
            new HostedPqOneTimePreKey(new PqPreKeyId(100u),
                PqPreKeyPublicBytes.FromSpan(RandomBytes(1569)),
                DeviceLinkProof.FromSpan(RandomBytes(64))),
            opks);

        await repo.SaveAsync(bundle);

        var gate = new Barrier(consumerCount);
        var results = new ConcurrentBag<Domain.Identities.ValueObjects.PreKeyBundle?>();
        var tasks = Enumerable.Range(0, consumerCount).Select(_ => Task.Run(async () =>
        {
            gate.SignalAndWait();
            results.Add(await repo.ConsumePreKeyBundleAsync(account));
        })).ToArray();

        await Task.WhenAll(tasks);

        results.Should().HaveCount(consumerCount);
        results.Should().OnlyContain(r => r != null);

        // Exactly opkCount consumers get a one-time key, and no key is handed out twice.
        var dispensed = results.Where(r => r!.OneTimePreKey != null)
            .Select(r => r!.OneTimePreKeyId)
            .ToArray();
        dispensed.Should().HaveCount(opkCount);
        dispensed.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public async Task EpochCas_ConcurrentCommit_SingleWinner()
    {
        var repo = new PostgresRelayLedgerRepository(PostgresFixture.ContextFactory);
        var channelId = Domain.Channels.ValueObjects.ChannelId.New();
        var relayId = PublicIdentityId.New();
        var adminCipher = RandomBytes(65);

        RelayGroupLedger LedgerAt(uint epoch) => RelayGroupLedger.Rehydrate(
            channelId,
            relayId,
            new Percolator.Domain.Channels.ValueObjects.EpochNumber(epoch),
            Percolator.Domain.Delivery.ValueObjects.EncryptedFieldBytes.FromSpan(RandomBytes(48)),
            Percolator.Domain.Delivery.ValueObjects.EncryptedFieldBytes.FromSpan(RandomBytes(16)),
            Percolator.Domain.Security.ValueObjects.ZkGroupPublicParams.FromSpan(RandomBytes(10)),
            new[]
            {
                new RelayMemberEntry(
                    Percolator.Domain.Security.ValueObjects.UuidCiphertextBytes.FromSpan(adminCipher),
                    Domain.Channels.ValueObjects.ChannelRole.Admin,
                    new Percolator.Domain.Channels.ValueObjects.EpochNumber(1u),
                    DateTimeOffset.UtcNow,
                    null),
            },
            Array.Empty<RelayPendingMemberEntry>(),
            DateTimeOffset.UtcNow);

        await repo.SaveAsync(LedgerAt(1));

        // Two contenders both observed epoch 1 and race to commit epoch 2.
        var gate = new Barrier(2);
        var outcomes = new ConcurrentBag<Domain.Common.DomainResult>();
        var race = Enumerable.Range(0, 2).Select(i => Task.Run(async () =>
        {
            gate.SignalAndWait();
            outcomes.Add(await repo.SaveAsync(LedgerAt(2)));
        })).ToArray();

        await Task.WhenAll(race);

        // Port-level conflict channel — one commits, the loser gets EPOCH_CONFLICT
        // (no provider exception escapes the adapter).
        outcomes.Should().HaveCount(2);
        outcomes.Count(o => o.IsSuccess).Should().Be(1);
        var loser = outcomes.Single(o => o.IsFailure);
        loser.Error!.Code.Should().Be(Domain.Common.DomainErrorCodes.EpochConflict);

        var head = await repo.GetByChannelIdAsync(channelId);
        head!.CurrentEpoch.Value.Should().Be(2u);
    }

    [Test]
    public async Task TofuPin_ConcurrentFirstSight_SingleWinner()
    {
        var repo = new PostgresRelayAciIdentityKeyPinRepository(PostgresFixture.ContextFactory);
        var aci = PublicIdentityId.New();
        const int contenderCount = 8;
        var keys = Enumerable.Range(0, contenderCount)
            .Select(_ => IdentityKey.FromSpan(RandomBytes(32)))
            .ToArray();

        var gate = new Barrier(contenderCount);
        var wins = new ConcurrentBag<(bool Won, IdentityKey Key)>();
        var tasks = keys.Select(k => Task.Run(async () =>
        {
            gate.SignalAndWait();
            wins.Add((await repo.TryPinAsync(aci, k, DateTimeOffset.UtcNow), k));
        })).ToArray();

        await Task.WhenAll(tasks);

        wins.Count(w => w.Won).Should().Be(1);
        var winner = wins.Single(w => w.Won).Key;

        var pinned = await repo.GetPinnedKeyAsync(aci);
        pinned.Should().NotBeNull();
        pinned!.Span.ToArray().Should().Equal(winner.Span.ToArray());
    }

    [Test]
    public async Task Moderation_ConcurrentTransitions_SingleTerminalState()
    {
        var repo = new PostgresPendingMailboxRegistrationRepository(PostgresFixture.ContextFactory);
        var relayId = PublicIdentityId.New();
        var applicant = PublicIdentityId.New();

        await repo.SaveAsync(new PendingMailboxRegistration(
            relayId, applicant, TestKey, RegistrationModerationStatus.PendingApproval, DateTimeOffset.UtcNow));

        var gate = new Barrier(2);
        var t1 = Task.Run(async () =>
        {
            gate.SignalAndWait();
            await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Approved);
        });
        var t2 = Task.Run(async () =>
        {
            gate.SignalAndWait();
            await repo.UpdateStatusAsync(relayId, applicant, RegistrationModerationStatus.Rejected);
        });

        await Task.WhenAll(t1, t2);

        var final = await repo.GetByApplicantIdentityIdAsync(applicant);
        final!.Status.Should().BeOneOf(
            RegistrationModerationStatus.Approved, RegistrationModerationStatus.Rejected);
    }
}
