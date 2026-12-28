namespace Percolator.Infrastructure.Persistence.Repositories;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.Ports;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Infrastructure.Persistence.Entities;

/// <summary>Singleton over the pooled context factory — creates/disposes a context per call.</summary>
public sealed class SqliteRelayRegistrationRepository : IRelayRegistrationRepository
{
    private readonly IDbContextFactory<PercolatorDbContext> _dbFactory;

    public SqliteRelayRegistrationRepository(IDbContextFactory<PercolatorDbContext> dbFactory)
    {
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
    }

    public async Task<RelayRegistration?> GetByIdAsync(
        Domain.Identities.PublicIdentityId relayIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.RelayRegistrations
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.RelayIdentityId == relayIdentityId.Value, ct)
            .ConfigureAwait(false);

        return entity == null ? null : await MapAsync(db, entity, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RelayRegistration>> GetAllAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entities = await db.RelayRegistrations
            .AsNoTracking()
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var registrations = new List<RelayRegistration>(entities.Count);
        foreach (var entity in entities)
        {
            registrations.Add(await MapAsync(db, entity, ct).ConfigureAwait(false));
        }
        return registrations;
    }

    public async Task<IReadOnlyList<RelayRegistration>> GetByOwnerIdentityAsync(
        Domain.Identities.PublicIdentityId ownerIdentityId,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var relayIds = await db.RelayMailboxBindings
            .Where(b => b.OwnerIdentityId == ownerIdentityId.Value)
            .Select(b => b.RelayIdentityId)
            .Distinct()
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (relayIds.Count == 0)
        {
            return Array.Empty<RelayRegistration>();
        }

        var entities = await db.RelayRegistrations
            .AsNoTracking()
            .Where(r => relayIds.Contains(r.RelayIdentityId))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var registrations = new List<RelayRegistration>(entities.Count);
        foreach (var entity in entities)
        {
            registrations.Add(await MapAsync(db, entity, ct).ConfigureAwait(false));
        }
        return registrations;
    }

    public async Task SaveAsync(RelayRegistration registration, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registration);

        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var entity = await db.RelayRegistrations
            .FirstOrDefaultAsync(r => r.RelayIdentityId == registration.Id.Value, ct)
            .ConfigureAwait(false);

        if (entity == null)
        {
            entity = new RelayRegistrationEntity { RelayIdentityId = registration.Id.Value };
            db.RelayRegistrations.Add(entity);
        }

        entity.Endpoint = registration.Endpoint.Value;
        entity.PinnedCertificateSha256 = registration.PinnedCertificate?.Span.ToArray();
        entity.RelaySigningPublicKey = registration.RelaySigningPublicKey.Span.ToArray();
        entity.CreatedAtUtc = registration.CreatedAtUtc;

        var existing = await db.RelayMailboxBindings
            .Where(b => b.RelayIdentityId == registration.Id.Value)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var currentKeys = registration.Bindings.Select(b => (b.OwnerIdentityId.Value, b.DeviceId.Value)).ToHashSet();
        foreach (var stale in existing.Where(b => !currentKeys.Contains((b.OwnerIdentityId, b.DeviceId))))
        {
            db.RelayMailboxBindings.Remove(stale);
        }

        foreach (var binding in registration.Bindings)
        {
            var row = existing.FirstOrDefault(b => b.OwnerIdentityId == binding.OwnerIdentityId.Value && b.DeviceId == binding.DeviceId.Value);
            if (row == null)
            {
                db.RelayMailboxBindings.Add(new RelayMailboxBindingEntity
                {
                    RelayIdentityId = registration.Id.Value,
                    OwnerIdentityId = binding.OwnerIdentityId.Value,
                    DeviceId = binding.DeviceId.Value,
                    RegistrationId = binding.RegistrationId.Value,
                    RoutingToken = binding.OwnerIdentityId.ToByteArray(),
                    DrainToken = binding.DrainToken.Span.ToArray(),
                    PreviousDrainToken = binding.PreviousDrainToken?.Span.ToArray(),
                    LinkedAtUtc = binding.LinkedAtUtc,
                    MailboxProvisionedUtc = binding.MailboxProvisionedUtc,
                    Status = (int)binding.Status
                });
            }
            else
            {
                row.RegistrationId = binding.RegistrationId.Value;
                row.RoutingToken = binding.OwnerIdentityId.ToByteArray();
                row.DrainToken = binding.DrainToken.Span.ToArray();
                row.PreviousDrainToken = binding.PreviousDrainToken?.Span.ToArray();
                row.LinkedAtUtc = binding.LinkedAtUtc;
                row.MailboxProvisionedUtc = binding.MailboxProvisionedUtc;
                row.Status = (int)binding.Status;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Domain.Identities.PublicIdentityId relayIdentityId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await db.RelayRegistrations
            .Where(r => r.RelayIdentityId == relayIdentityId.Value)
            .ExecuteDeleteAsync(ct)
            .ConfigureAwait(false);
    }

    private static async Task<RelayRegistration> MapAsync(PercolatorDbContext db, RelayRegistrationEntity entity, CancellationToken ct)
    {
        var bindingRows = await db.RelayMailboxBindings
            .AsNoTracking()
            .Where(b => b.RelayIdentityId == entity.RelayIdentityId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var bindings = bindingRows.Select(b => new RelayMailboxBinding(
            new Domain.Identities.PublicIdentityId(b.OwnerIdentityId),
            new Percolator.Domain.Identities.ValueObjects.DeviceId(b.DeviceId),
            DrainToken.FromSpan(b.DrainToken),
            new Percolator.Domain.Identities.ValueObjects.RegistrationId(b.RegistrationId),
            b.LinkedAtUtc,
            b.PreviousDrainToken == null ? null : DrainToken.FromSpan(b.PreviousDrainToken),
            b.MailboxProvisionedUtc,
            (RelayBindingStatus)b.Status));

        return RelayRegistration.Rehydrate(
            new Domain.Identities.PublicIdentityId(entity.RelayIdentityId),
            RelayEndpoint.Create(entity.Endpoint).Value!,
            entity.PinnedCertificateSha256 == null ? null : CertificatePin.FromSpan(entity.PinnedCertificateSha256),
            entity.CreatedAtUtc,
            bindings,
            Percolator.Domain.Identities.ValueObjects.IdentityKey.FromSpan(entity.RelaySigningPublicKey));
    }
}
