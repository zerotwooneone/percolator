namespace Percolator.ApplicationIntegrationTests.Harness.Builders;

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Percolator.Apps.Chat.Features.Profiles;
using Percolator.Domain.Identities.ValueObjects;

public sealed class PersonaSetupBuilder
{
    private readonly TestNetworkTopology _topology;
    private readonly string _displayName;
    private readonly List<TestRelayServer> _relays = new();
    private string? _sqliteFilePath;
    private bool _blockDirectIce;
    private bool _enableFileTransfers;
    private string? _statusBio;
    private int? _avatarSeed;

    public PersonaSetupBuilder(TestNetworkTopology topology, string displayName)
    {
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _displayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
    }

    public PersonaSetupBuilder WithFileBackedVault(string sqliteFilePath)
    {
        _sqliteFilePath = sqliteFilePath;
        return this;
    }

    public PersonaSetupBuilder WithBlockedDirectIce(bool blocked = true)
    {
        _blockDirectIce = blocked;
        return this;
    }

    public PersonaSetupBuilder WithFileTransfersEnabled(bool enabled = true)
    {
        _enableFileTransfers = enabled;
        return this;
    }

    public PersonaSetupBuilder LinkedTo(params TestRelayServer[] relays)
    {
        foreach (var relay in relays)
        {
            if (relay != null)
            {
                _relays.Add(relay);
            }
        }
        return this;
    }

    public PersonaSetupBuilder WithPublishedProfile(string statusBio, int avatarSeed = 1)
    {
        _statusBio = statusBio;
        _avatarSeed = avatarSeed;
        return this;
    }

    public async Task<TestPersonaNode> BuildAsync()
    {
        var node = await _topology.CreatePersonaAsync(_displayName, _sqliteFilePath, _blockDirectIce).ConfigureAwait(false);
        if (_enableFileTransfers)
        {
            node.EnableFileTransfers();
        }

        foreach (var relay in _relays)
        {
            await node.LinkRelayAsync(relay).ConfigureAwait(false);
        }

        if (_statusBio != null || _avatarSeed.HasValue)
        {
            byte[]? avatarBytes = _avatarSeed.HasValue ? CreateDeterministicPngBytes(_avatarSeed.Value) : null;
            using var scope = node.Services.CreateScope();
            var profileWorkflow = scope.ServiceProvider.GetRequiredService<IProfileSyncWorkflow>();
            var publishRes = await profileWorkflow.PublishOwnProfileAsync(new PublishOwnProfileCommand(
                node.IdentityId,
                _displayName,
                UpdateStatusBio: _statusBio != null,
                StatusBio: _statusBio is null ? null : StatusBio.Create(_statusBio).Value,
                UpdateAvatar: avatarBytes != null,
                Avatar: avatarBytes is null ? null : AvatarPng.FromBytes(avatarBytes))).ConfigureAwait(false);

            if (publishRes.IsFailure)
            {
                throw new InvalidOperationException(
                    $"PublishOwnProfileAsync failed for {_displayName}: {publishRes.Error!.Code} {publishRes.Error.Description}");
            }

            node.PublishedProfileRevision = publishRes.Value;
            if (avatarBytes != null)
            {
                node.ExpectedAvatarSha256 = SHA256.HashData(avatarBytes);
            }
        }

        return node;
    }

    public static byte[] CreateDeterministicPngBytes(int seed, int payloadSize = 256)
    {
        using var ms = new System.IO.MemoryStream();
        // Standard 8-byte PNG signature
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // Minimal 1x1 8-bit RGB IHDR chunk (13 bytes)
        var ihdr = new byte[] { 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0 };
        WritePngChunk(ms, "IHDR", ihdr);

        // Deterministic IDAT chunk payload
        var idat = new byte[payloadSize];
        new Random(seed).NextBytes(idat);
        WritePngChunk(ms, "IDAT", idat);

        // IEND chunk (0 bytes)
        WritePngChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void WritePngChunk(System.IO.Stream output, string chunkType, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)data.Length);
        output.Write(lenBytes);

        var typeBytes = System.Text.Encoding.ASCII.GetBytes(chunkType);
        output.Write(typeBytes);
        if (data.Length > 0)
        {
            output.Write(data);
        }

        // Standard IEEE 802.3 CRC-32 over type + data
        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, typeBytes);
        crc = UpdateCrc32(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return crc;
    }
}
