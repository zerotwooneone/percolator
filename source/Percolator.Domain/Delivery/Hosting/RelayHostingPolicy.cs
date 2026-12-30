namespace Percolator.Domain.Delivery.Hosting;

using System;
using Percolator.Domain.Delivery.ValueObjects;

public enum RelayRegistrationStrategy
{
    ApprovalRequired = 0, // Stage incoming mailbox registration requests for Exchange operator Approve/Reject
    Open = 1,             // Auto-approve incoming mailbox registrations up to MaxMailboxes
    Closed = 2            // Silently hang up on all new registration requests; existing mailboxes remain active
}

[Flags]
public enum RelayFeatureFlags
{
    None = 0,
    PreKeys = 1 << 0,
    Profiles = 1 << 1,
    Blobs = 1 << 2,
    Groups = 1 << 3,
    SwarmTracker = 1 << 4,
    TransferPipe = 1 << 5,
    DefaultCore = PreKeys | Profiles | Blobs | Groups,
    All = PreKeys | Profiles | Blobs | Groups | SwarmTracker | TransferPipe
}

public sealed record RelayHostingPolicy
{
    public const int DefaultMaxOneTimePreKeys = 100;
    public const int DefaultMaxMailboxes = 1024;
    public const long DefaultMaxMailboxBytes = 64L * 1024 * 1024;
    public static readonly TimeSpan DefaultEnvelopeTtl = TimeSpan.FromDays(14);

    public const int DefaultMaxPendingRegistrations = 1000;
    public static readonly TimeSpan DefaultPendingRegistrationTtl = TimeSpan.FromDays(7);

    public const int DefaultMaxActiveSwarms = 256;
    public const int DefaultMaxPeersPerSwarm = 64;
    public static readonly TimeSpan DefaultSwarmPeerEntryTtl = TimeSpan.FromMinutes(5);

    public const int DefaultMaxConcurrentPipes = 16;
    public const int DefaultMaxConcurrentPipesPerCredential = 4;
    public const long DefaultMaxBytesPerSecondPerPipe = 10L * 1024 * 1024;
    public const long DefaultMaxBytesPerSession = 2L * 1024 * 1024 * 1024;
    public static readonly TimeSpan DefaultPipeIdleTimeout = TimeSpan.FromSeconds(60);

    public const int DefaultMaxDevicesPerAccount = 6;
    public const int DefaultMaxMultiRecipientCount = 250;
    public const int DefaultMaxInboundEnvelopeBytesPerMinute = 16 * 1024 * 1024;
    public const int DefaultMaxUnackedEnvelopesPerStream = 256;
    public static readonly TimeSpan DefaultMailboxStreamIdleTimeout = TimeSpan.FromSeconds(60);

    public const long DefaultMaxUploadBlobBytes = 100L * 1024 * 1024;
    public static readonly TimeSpan DefaultUploadDeadline = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultDownloadIdleTimeout = TimeSpan.FromSeconds(60);

    // Issuance leaky-bucket budgets (DEC-SIGNAL-PARITY-RATE-LIMITING): a burst
    // capacity plus a steady-state refill interval, per account.
    public const int DefaultUploadFormIssuanceBurst = 16;
    public static readonly TimeSpan DefaultUploadFormIssuanceRefillInterval = TimeSpan.FromMinutes(1);
    public const int DefaultTransferCredentialIssuanceBurst = 2;
    public static readonly TimeSpan DefaultTransferCredentialIssuanceRefillInterval = TimeSpan.FromMinutes(5);
    public const int DefaultPreKeyFetchBurst = 6;
    public static readonly TimeSpan DefaultPreKeyFetchRefillInterval = TimeSpan.FromMinutes(10);

    public RelayRegistrationStrategy RegistrationStrategy { get; init; }
    public bool AutoApproveLocalhost { get; init; }
    public RelayFeatureFlags EnabledFeatures { get; init; }
    public int MaxMailboxes { get; init; }
    public long MaxMailboxBytes { get; init; }
    public TimeSpan EnvelopeTtl { get; init; }
    public int MaxPendingRegistrations { get; init; }
    public TimeSpan PendingRegistrationTtl { get; init; }
    public int MaxOneTimePreKeysPerIdentity { get; init; }
    public int MaxActiveSwarms { get; init; }
    public int MaxPeersPerSwarm { get; init; }
    public TimeSpan SwarmPeerEntryTtl { get; init; }
    public int MaxConcurrentPipes { get; init; }
    public int MaxConcurrentPipesPerCredential { get; init; }
    public long MaxBytesPerSecondPerPipe { get; init; }
    public long MaxBytesPerSession { get; init; }
    public TimeSpan PipeIdleTimeout { get; init; }
    public int MaxDevicesPerAccount { get; init; }
    /// <summary>Upper bound on deduplicated recipient entries parsed from one MRM payload
    /// — bounds the single-RPC write-amplification of SendMultiRecipientMessage.</summary>
    public int MaxMultiRecipientCount { get; init; } = DefaultMaxMultiRecipientCount;
    /// <summary>Tier-1 per-destination-account inbound envelope byte budget per minute
    /// (Signal INBOUND_MESSAGE_BYTES analogue) — bounds sealed-sender write floods
    /// aimed at one victim independent of the sender's source address.</summary>
    public int MaxInboundEnvelopeBytesPerMinute { get; init; } = DefaultMaxInboundEnvelopeBytesPerMinute;
    public int MaxUnackedEnvelopesPerStream { get; init; }
    public TimeSpan MailboxStreamIdleTimeout { get; init; }
    public long MaxUploadBlobBytes { get; init; }
    public TimeSpan UploadDeadline { get; init; }
    public TimeSpan DownloadIdleTimeout { get; init; }
    public int UploadFormIssuanceBurst { get; init; }
    public TimeSpan UploadFormIssuanceRefillInterval { get; init; }
    public int TransferCredentialIssuanceBurst { get; init; }
    public TimeSpan TransferCredentialIssuanceRefillInterval { get; init; }
    public int PreKeyFetchBurst { get; init; }
    public TimeSpan PreKeyFetchRefillInterval { get; init; }

    public bool IsAcceptingPreKeys => IsFeatureEnabled(RelayFeatureFlags.PreKeys);

    public bool IsFeatureEnabled(RelayFeatureFlags flag) => (EnabledFeatures & flag) == flag;

    public PurgePolicy ToPurgePolicy() => new(
        DefaultTtl: EnvelopeTtl,
        MaxRetainedEnvelopes: MaxMailboxes * 100,
        MaxEnvelopeSizeBytes: PurgePolicy.DefaultMaxEnvelopeSizeBytes);

    public RelayHostingPolicy(
        RelayRegistrationStrategy registrationStrategy = RelayRegistrationStrategy.Open,
        bool autoApproveLocalhost = true,
        RelayFeatureFlags enabledFeatures = RelayFeatureFlags.DefaultCore,
        int maxMailboxes = DefaultMaxMailboxes,
        long maxMailboxBytes = DefaultMaxMailboxBytes,
        TimeSpan? envelopeTtl = null,
        int maxPendingRegistrations = DefaultMaxPendingRegistrations,
        TimeSpan? pendingRegistrationTtl = null,
        int maxOneTimePreKeysPerIdentity = DefaultMaxOneTimePreKeys,
        int maxActiveSwarms = DefaultMaxActiveSwarms,
        int maxPeersPerSwarm = DefaultMaxPeersPerSwarm,
        TimeSpan? swarmPeerEntryTtl = null,
        int maxConcurrentPipes = DefaultMaxConcurrentPipes,
        int maxConcurrentPipesPerCredential = DefaultMaxConcurrentPipesPerCredential,
        long maxBytesPerSecondPerPipe = DefaultMaxBytesPerSecondPerPipe,
        long maxBytesPerSession = DefaultMaxBytesPerSession,
        TimeSpan? pipeIdleTimeout = null,
        int maxDevicesPerAccount = DefaultMaxDevicesPerAccount,
        int maxUnackedEnvelopesPerStream = DefaultMaxUnackedEnvelopesPerStream,
        TimeSpan? mailboxStreamIdleTimeout = null,
        long maxUploadBlobBytes = DefaultMaxUploadBlobBytes,
        TimeSpan? uploadDeadline = null,
        TimeSpan? downloadIdleTimeout = null,
        int uploadFormIssuanceBurst = DefaultUploadFormIssuanceBurst,
        TimeSpan? uploadFormIssuanceRefillInterval = null,
        int transferCredentialIssuanceBurst = DefaultTransferCredentialIssuanceBurst,
        TimeSpan? transferCredentialIssuanceRefillInterval = null,
        int preKeyFetchBurst = DefaultPreKeyFetchBurst,
        TimeSpan? preKeyFetchRefillInterval = null)
    {
        if (maxMailboxes <= 0) throw new ArgumentOutOfRangeException(nameof(maxMailboxes));
        if (maxMailboxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxMailboxBytes));
        var ttl = envelopeTtl ?? DefaultEnvelopeTtl;
        if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(envelopeTtl));
        if (maxPendingRegistrations <= 0) throw new ArgumentOutOfRangeException(nameof(maxPendingRegistrations));
        var pendingTtl = pendingRegistrationTtl ?? DefaultPendingRegistrationTtl;
        if (pendingTtl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pendingRegistrationTtl));
        if (maxOneTimePreKeysPerIdentity <= 0) throw new ArgumentOutOfRangeException(nameof(maxOneTimePreKeysPerIdentity));
        if (maxActiveSwarms <= 0) throw new ArgumentOutOfRangeException(nameof(maxActiveSwarms));
        if (maxPeersPerSwarm <= 0) throw new ArgumentOutOfRangeException(nameof(maxPeersPerSwarm));
        var swarmTtl = swarmPeerEntryTtl ?? DefaultSwarmPeerEntryTtl;
        if (swarmTtl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(swarmPeerEntryTtl));
        if (maxConcurrentPipes <= 0) throw new ArgumentOutOfRangeException(nameof(maxConcurrentPipes));
        if (maxConcurrentPipesPerCredential <= 0) throw new ArgumentOutOfRangeException(nameof(maxConcurrentPipesPerCredential));
        if (maxConcurrentPipesPerCredential > maxConcurrentPipes)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrentPipesPerCredential));
        if (maxBytesPerSecondPerPipe <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytesPerSecondPerPipe));
        if (maxBytesPerSession <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytesPerSession));
        var idleTimeout = pipeIdleTimeout ?? DefaultPipeIdleTimeout;
        if (idleTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pipeIdleTimeout));
        if (maxDevicesPerAccount <= 0) throw new ArgumentOutOfRangeException(nameof(maxDevicesPerAccount));
        if (maxUnackedEnvelopesPerStream <= 0) throw new ArgumentOutOfRangeException(nameof(maxUnackedEnvelopesPerStream));
        var streamIdle = mailboxStreamIdleTimeout ?? DefaultMailboxStreamIdleTimeout;
        if (streamIdle <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(mailboxStreamIdleTimeout));
        if (maxUploadBlobBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxUploadBlobBytes));
        var uploadDeadlineValue = uploadDeadline ?? DefaultUploadDeadline;
        if (uploadDeadlineValue <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(uploadDeadline));
        var downloadIdle = downloadIdleTimeout ?? DefaultDownloadIdleTimeout;
        if (downloadIdle <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(downloadIdleTimeout));
        if (uploadFormIssuanceBurst <= 0) throw new ArgumentOutOfRangeException(nameof(uploadFormIssuanceBurst));
        var uploadFormRefill = uploadFormIssuanceRefillInterval ?? DefaultUploadFormIssuanceRefillInterval;
        if (uploadFormRefill <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(uploadFormIssuanceRefillInterval));
        if (transferCredentialIssuanceBurst <= 0) throw new ArgumentOutOfRangeException(nameof(transferCredentialIssuanceBurst));
        var transferCredentialRefill = transferCredentialIssuanceRefillInterval ?? DefaultTransferCredentialIssuanceRefillInterval;
        if (transferCredentialRefill <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(transferCredentialIssuanceRefillInterval));
        if (preKeyFetchBurst <= 0) throw new ArgumentOutOfRangeException(nameof(preKeyFetchBurst));
        var preKeyRefill = preKeyFetchRefillInterval ?? DefaultPreKeyFetchRefillInterval;
        if (preKeyRefill <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(preKeyFetchRefillInterval));

        RegistrationStrategy = registrationStrategy;
        AutoApproveLocalhost = autoApproveLocalhost;
        EnabledFeatures = enabledFeatures;
        MaxMailboxes = maxMailboxes;
        MaxMailboxBytes = maxMailboxBytes;
        EnvelopeTtl = ttl;
        MaxPendingRegistrations = maxPendingRegistrations;
        PendingRegistrationTtl = pendingTtl;
        MaxOneTimePreKeysPerIdentity = maxOneTimePreKeysPerIdentity;
        MaxActiveSwarms = maxActiveSwarms;
        MaxPeersPerSwarm = maxPeersPerSwarm;
        SwarmPeerEntryTtl = swarmTtl;
        MaxConcurrentPipes = maxConcurrentPipes;
        MaxConcurrentPipesPerCredential = maxConcurrentPipesPerCredential;
        MaxBytesPerSecondPerPipe = maxBytesPerSecondPerPipe;
        MaxBytesPerSession = maxBytesPerSession;
        PipeIdleTimeout = idleTimeout;
        MaxDevicesPerAccount = maxDevicesPerAccount;
        MaxUnackedEnvelopesPerStream = maxUnackedEnvelopesPerStream;
        MailboxStreamIdleTimeout = streamIdle;
        MaxUploadBlobBytes = maxUploadBlobBytes;
        UploadDeadline = uploadDeadlineValue;
        DownloadIdleTimeout = downloadIdle;
        UploadFormIssuanceBurst = uploadFormIssuanceBurst;
        UploadFormIssuanceRefillInterval = uploadFormRefill;
        TransferCredentialIssuanceBurst = transferCredentialIssuanceBurst;
        TransferCredentialIssuanceRefillInterval = transferCredentialRefill;
        PreKeyFetchBurst = preKeyFetchBurst;
        PreKeyFetchRefillInterval = preKeyRefill;
    }

    public static RelayHostingPolicy Default { get; } = new();
    public static RelayHostingPolicy HostManaged { get; } = new(
        registrationStrategy: RelayRegistrationStrategy.ApprovalRequired,
        autoApproveLocalhost: true,
        enabledFeatures: RelayFeatureFlags.DefaultCore);
}
