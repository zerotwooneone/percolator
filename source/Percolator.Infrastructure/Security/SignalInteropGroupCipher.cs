namespace Percolator.Infrastructure.Security;

using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Percolator.Application.Ports;
using Percolator.Domain.Channels.ValueObjects;
using Percolator.Domain.Common;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Domain.Security.ValueObjects;
using Signal.Interop;
using PublicIdentityId = Percolator.Domain.Identities.PublicIdentityId;

/// <summary>
/// Production <see cref="ISignalGroupCipher"/> backed by native libsignal Sender Keys via
/// <c>Signal.Interop</c>. Uses a preload/flush <c>SenderKeyStore</c> VTable adapter: before each
/// native operation the persisted record bytes are preloaded into an in-memory shim, the native
/// call runs synchronously, and any record bytes the shim captured are flushed back through
/// <see cref="ISenderKeyRecordStore"/>. The channel identifier is intentionally used as
/// libsignal's distribution identifier. Operations are serialized per (channel, sender, device)
/// because the native record format does not support concurrent ratchet advancement.
/// </summary>
public sealed class SignalInteropGroupCipher : ISignalGroupCipher
{
    private readonly ISenderKeyRecordStore _store;

    // Locks are per-cipher-instance: the cipher is registered as a per-host singleton, so
    // ratchet serialization is process-wide within one persona host but fully isolated
    // across co-hosted personas in the same process (Simulator multi-host scenario).
    // Concurrent encrypt/decrypt against the same record would otherwise silently fork
    // the chain state.
    private readonly ConcurrentDictionary<(Guid, Guid, uint), SemaphoreSlim> _operationLocks = new();

    public SignalInteropGroupCipher(ISenderKeyRecordStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    private SemaphoreSlim GetLock(ChannelId channelId, PublicIdentityId senderId, DeviceId deviceId)
    {
        return _operationLocks.GetOrAdd((channelId.Value, senderId.Value, deviceId.Value), _ => new SemaphoreSlim(1, 1));
    }

    public async Task<DomainResult<CreatedSenderKeyDistribution>> CreateDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        var opLock = GetLock(channelId, senderId, senderDeviceId);
        await opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var preloaded = await _store.LoadAsync(channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            using var shim = new SenderKeyStoreShim(preloaded);
            using var senderAddress = SignalCrypto.NewSenderAddress(senderId.ToByteArray(), senderDeviceId.Value);

            SenderKeyDistributionMessageSafeHandle distributionMessage;
            try
            {
                distributionMessage = SignalCrypto.CreateSenderKeyDistributionMessage(
                    shim.VTablePointer, senderAddress, channelId.Value);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                return DomainResult<CreatedSenderKeyDistribution>.Failure(new DomainError(
                    "DISTRIBUTION_CREATE_FAILED", $"Failed to create sender key distribution message: {ex.Message}"));
            }

            using (distributionMessage)
            {
                await FlushAsync(shim, channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);

                var serialized = SignalCrypto.SerializeSenderKeyDistributionMessage(distributionMessage);
                if (!TryParseChainId(serialized, out var chainIdValue))
                {
                    return DomainResult<CreatedSenderKeyDistribution>.Failure(new DomainError(
                        "CHAIN_ID_PARSE_FAILED", "Failed to parse the chain ID from the distribution message wire data."));
                }

                return DomainResult<CreatedSenderKeyDistribution>.Success(new CreatedSenderKeyDistribution(
                    new SenderKeyChainId(chainIdValue),
                    SenderKeyDistributionMessageBytes.FromSpan(serialized)));
            }
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<DomainResult> ProcessDistributionMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyDistributionMessageBytes distributionMessage,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(distributionMessage);

        var opLock = GetLock(channelId, senderId, senderDeviceId);
        await opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var preloaded = await _store.LoadAsync(channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            using var shim = new SenderKeyStoreShim(preloaded);
            using var senderAddress = SignalCrypto.NewSenderAddress(senderId.ToByteArray(), senderDeviceId.Value);

            try
            {
                using var message = SignalCrypto.DeserializeSenderKeyDistributionMessage(distributionMessage.Span);
                SignalCrypto.ProcessSenderKeyDistributionMessage(shim.VTablePointer, senderAddress, message);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                return DomainResult.Failure(new DomainError(
                    "DISTRIBUTION_PROCESS_FAILED", $"Failed to process sender key distribution message: {ex.Message}"));
            }

            await FlushAsync(shim, channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            return DomainResult.Success();
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<DomainResult<SenderKeyMessageBytes>> EncryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        ReadOnlyMemory<byte> plaintext,
        CancellationToken ct = default)
    {
        var opLock = GetLock(channelId, senderId, senderDeviceId);
        await opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var preloaded = await _store.LoadAsync(channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            if (preloaded == null)
            {
                return DomainResult<SenderKeyMessageBytes>.Failure(new DomainError(
                    DomainErrorCodes.SenderKeyMissing, "No sender key record exists for this channel; create a distribution message first."));
            }

            using var shim = new SenderKeyStoreShim(preloaded);
            using var senderAddress = SignalCrypto.NewSenderAddress(senderId.ToByteArray(), senderDeviceId.Value);

            SenderKeyMessageSafeHandle message;
            try
            {
                message = SignalCrypto.EncryptGroupMessage(
                    shim.VTablePointer, senderAddress, channelId.Value, plaintext.Span);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                return DomainResult<SenderKeyMessageBytes>.Failure(new DomainError(
                    "GROUP_ENCRYPT_FAILED", $"Failed to encrypt group message: {ex.Message}"));
            }

            using (message)
            {
                await FlushAsync(shim, channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
                return DomainResult<SenderKeyMessageBytes>.Success(
                    SenderKeyMessageBytes.FromSpan(SignalCrypto.SerializeSenderKeyMessage(message)));
            }
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task<DomainResult<byte[]>> DecryptGroupMessageAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        SenderKeyMessageBytes ciphertext,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        var opLock = GetLock(channelId, senderId, senderDeviceId);
        await opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var preloaded = await _store.LoadAsync(channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            if (preloaded == null)
            {
                return DomainResult<byte[]>.Failure(new DomainError(
                    DomainErrorCodes.SenderKeyMissing, "No sender key record exists for this sender; process their distribution message first."));
            }

            using var shim = new SenderKeyStoreShim(preloaded);
            using var senderAddress = SignalCrypto.NewSenderAddress(senderId.ToByteArray(), senderDeviceId.Value);

            byte[] plaintext;
            try
            {
                using var message = SignalCrypto.DeserializeSenderKeyMessage(ciphertext.Span);
                plaintext = SignalCrypto.DecryptGroupMessage(shim.VTablePointer, senderAddress, message);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                return DomainResult<byte[]>.Failure(new DomainError(
                    "GROUP_DECRYPT_FAILED", $"Failed to decrypt group message: {ex.Message}"));
            }

            await FlushAsync(shim, channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
            return DomainResult<byte[]>.Success(plaintext);
        }
        finally
        {
            opLock.Release();
        }
    }

    public async Task InvalidateSenderKeyAsync(
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct = default)
    {
        var opLock = GetLock(channelId, senderId, senderDeviceId);
        await opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _store.DeleteAsync(channelId, senderId, senderDeviceId, ct).ConfigureAwait(false);
        }
        finally
        {
            opLock.Release();
        }
    }

    private async Task FlushAsync(
        SenderKeyStoreShim shim,
        ChannelId channelId,
        PublicIdentityId senderId,
        DeviceId senderDeviceId,
        CancellationToken ct)
    {
        var updated = shim.CapturedRecord;
        if (updated != null)
        {
            await _store.StoreAsync(channelId, senderId, senderDeviceId, updated, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Parses the chain ID (<c>chain_id</c>, protobuf field 2, varint) out of a serialized
    /// <c>SenderKeyDistributionMessage</c>. Wire format: one-byte version prefix, then the
    /// protobuf body (field 1 <c>distribution_id</c> is length-delimited bytes; field 2
    /// <c>chain_id</c> is a <c>uint32</c> varint per wire.proto). The native <c>GetKeyId</c>
    /// helper only accepts a <c>SenderKeyMessage</c> handle, so the distribution message chain
    /// ID is parsed from the wire data directly.
    /// </summary>
    internal static bool TryParseChainId(ReadOnlySpan<byte> serialized, out uint chainId)
    {
        chainId = 0;
        if (serialized.Length < 3)
        {
            return false;
        }

        // Skip the one-byte version prefix, then scan protobuf fields for field 2 (varint).
        var body = serialized[1..];
        var offset = 0;
        while (offset < body.Length)
        {
            if (!TryReadVarint(body[offset..], out var tag, out var tagBytes))
            {
                return false;
            }
            offset += tagBytes;

            var fieldNumber = tag >> 3;
            var wireType = tag & 0x7;

            if (fieldNumber == 2 && wireType == 0)
            {
                if (!TryReadVarint(body[offset..], out var value, out var valueBytes))
                {
                    return false;
                }

                if (value == 0 || value > SenderKeyChainId.MaxValue)
                {
                    return false;
                }

                chainId = (uint)value;
                return true;
            }

            // Skip fields of other wire types we don't care about.
            switch (wireType)
            {
                case 0: // varint
                    if (!TryReadVarint(body[offset..], out _, out var skipped))
                    {
                        return false;
                    }
                    offset += skipped;
                    break;
                case 2: // length-delimited
                    if (!TryReadVarint(body[offset..], out var length, out var lengthBytes))
                    {
                        return false;
                    }
                    offset += lengthBytes;
                    if (length > int.MaxValue || offset + (int)length > body.Length)
                    {
                        return false;
                    }
                    offset += (int)length;
                    break;
                case 5: // 32-bit
                    offset += 4;
                    break;
                case 1: // 64-bit
                    offset += 8;
                    break;
                default:
                    return false;
            }

            if (offset > body.Length)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> bytes, out ulong value, out int bytesRead)
    {
        value = 0;
        bytesRead = 0;
        var shift = 0;
        while (bytesRead < bytes.Length && bytesRead < 10)
        {
            var b = bytes[bytesRead];
            value |= (ulong)(b & 0x7F) << shift;
            bytesRead++;
            if ((b & 0x80) == 0)
            {
                return true;
            }
            shift += 7;
        }

        return false;
    }

    /// <summary>
    /// In-memory SenderKeyStore VTable shim implementing the preload/flush pattern. The shim is
    /// created immediately before a native operation and disposed immediately after it: the
    /// pinned delegates and VTable struct live exactly as long as the native call that may
    /// invoke them. Record buffers returned from <c>LoadSenderKey</c> transfer ownership to the
    /// native side; captured <c>StoreSenderKey</c> bytes are marshalled back to managed memory
    /// immediately in the callback.
    /// </summary>
    private sealed unsafe class SenderKeyStoreShim : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int LoadSenderKeyDelegate(
            IntPtr senderAddress,
            byte* distributionIdBytes,
            UIntPtr distributionIdLen,
            out IntPtr outRecord,
            out UIntPtr outLen);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int StoreSenderKeyDelegate(
            IntPtr senderAddress,
            byte* distributionIdBytes,
            UIntPtr distributionIdLen,
            byte* recordBytes,
            UIntPtr recordLen);

        [StructLayout(LayoutKind.Sequential)]
        private struct SenderKeyStoreVTable
        {
            public IntPtr LoadSenderKey;
            public IntPtr StoreSenderKey;
        }

        private readonly byte[]? _preloadedRecord;
        private readonly LoadSenderKeyDelegate _loadDelegate;
        private readonly StoreSenderKeyDelegate _storeDelegate;
        private GCHandle _loadDelegateHandle;
        private GCHandle _storeDelegateHandle;
        private GCHandle _vTableHandle;
        private bool _disposed;

        public IntPtr VTablePointer { get; }
        public SenderKeyRecordBytes? CapturedRecord { get; private set; }

        public SenderKeyStoreShim(SenderKeyRecordBytes? preloadedRecord)
        {
            _preloadedRecord = preloadedRecord?.Span.ToArray();

            // Delegates must be referenced by instance fields for the entire duration the VTable
            // pointer may be in use — premature collection is a fatal unmanaged access violation.
            _loadDelegate = LoadKey;
            _storeDelegate = StoreKey;
            _loadDelegateHandle = GCHandle.Alloc(_loadDelegate);
            _storeDelegateHandle = GCHandle.Alloc(_storeDelegate);

            var vTable = new SenderKeyStoreVTable
            {
                LoadSenderKey = Marshal.GetFunctionPointerForDelegate(_loadDelegate),
                StoreSenderKey = Marshal.GetFunctionPointerForDelegate(_storeDelegate)
            };

            _vTableHandle = GCHandle.Alloc(vTable, GCHandleType.Pinned);
            VTablePointer = _vTableHandle.AddrOfPinnedObject();
        }

        private int LoadKey(
            IntPtr senderAddress,
            byte* distributionIdBytes,
            UIntPtr distributionIdLen,
            out IntPtr outRecord,
            out UIntPtr outLen)
        {
            outRecord = IntPtr.Zero;
            outLen = UIntPtr.Zero;

            if (_preloadedRecord == null || _preloadedRecord.Length == 0)
            {
                // signal_shim contract: 0 = record found, 1 = not found, < 0 = error.
                // Returning 0 with a null outRecord makes Rust treat the null pointer as a
                // present record and fail native verification.
                return 1;
            }

            // NOTE: the unmanaged buffer is intentionally not freed by the managed side.
            // signal_shim takes ownership of the record bytes returned from load_sender_key
            // and frees them with its own allocator; freeing them here as well corrupts the
            // heap (0xC0000374). The buffer is small and bounded per operation.
            var ptr = Marshal.AllocHGlobal(_preloadedRecord.Length);
            Marshal.Copy(_preloadedRecord, 0, ptr, _preloadedRecord.Length);

            outRecord = ptr;
            outLen = (UIntPtr)_preloadedRecord.Length;
            return 0;
        }

        private int StoreKey(
            IntPtr senderAddress,
            byte* distributionIdBytes,
            UIntPtr distributionIdLen,
            byte* recordBytes,
            UIntPtr recordLen)
        {
            if (recordBytes == null || recordLen == UIntPtr.Zero)
            {
                return 0;
            }

            var length = checked((int)recordLen);
            var managed = new byte[length];
            Marshal.Copy((IntPtr)recordBytes, managed, 0, length);
            CapturedRecord = SenderKeyRecordBytes.FromSpan(managed);
            return 0;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            if (_vTableHandle.IsAllocated) _vTableHandle.Free();
            if (_loadDelegateHandle.IsAllocated) _loadDelegateHandle.Free();
            if (_storeDelegateHandle.IsAllocated) _storeDelegateHandle.Free();
        }
    }
}
