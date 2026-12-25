using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using Percolator.Application.Delivery.Ports;
using Percolator.Domain.Common;
using Percolator.Domain.Delivery.Model;
using Percolator.Domain.Delivery.ValueObjects;
using Percolator.Domain.Identities;
using Percolator.Domain.Identities.ValueObjects;
using Percolator.Infrastructure.Protos;

namespace Percolator.Infrastructure.Transport;

/// <summary>
/// <see cref="IRelayMailboxClient"/> over the authenticated relay gRPC surface.
/// Authenticates via constant-time <c>(owner_identity_id, device_id, drain_token)</c> over TLS,
/// then streams queued and live sealed envelopes with <c>queue_empty</c> and <c>server_time_epoch_millis</c>.
/// </summary>
public sealed class GrpcRelayMailboxClient : IRelayMailboxClient
{
    private static readonly TimeSpan EnvelopeExpiryWindow = TimeSpan.FromDays(7);

    private readonly Func<RelayEndpoint, AuthenticatedRelayService.AuthenticatedRelayServiceClient> _clientFactory;
    private readonly IDateTimeProvider _timeProvider;

    public GrpcRelayMailboxClient(
        IPeerGrpcChannelFactory channelFactory,
        IDateTimeProvider timeProvider)
        : this(
            endpoint =>
            {
                ArgumentNullException.ThrowIfNull(endpoint);
                return new AuthenticatedRelayService.AuthenticatedRelayServiceClient(
                    channelFactory.GetOrCreateChannel(endpoint.ToUri()));
            },
            timeProvider)
    {
        ArgumentNullException.ThrowIfNull(channelFactory);
    }

    /// <summary>Internal constructor for injecting a custom client factory (e.g. test invokers).</summary>
    internal GrpcRelayMailboxClient(
        Func<RelayEndpoint, AuthenticatedRelayService.AuthenticatedRelayServiceClient> clientFactory,
        IDateTimeProvider timeProvider)
    {
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<DomainResult<IMailboxStreamSession>> OpenMailboxStreamAsync(
        RelayEndpoint endpoint,
        MailboxTokenTriad tokens,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(tokens);

        AsyncDuplexStreamingCall<MailboxStreamClientMessage, MailboxStreamServerMessage>? call = null;
        try
        {
            var client = _clientFactory(endpoint);
            call = client.ConnectMailboxStream(cancellationToken: ct);

            await call.RequestStream.WriteAsync(new MailboxStreamClientMessage
            {
                AuthResponse = new AuthResponseProto
                {
                    OwnerIdentityId = ByteString.CopyFrom(tokens.OwnerIdentityId.ToByteArray()),
                    DeviceId = tokens.DeviceId.Value,
                    DrainToken = ByteString.CopyFrom(tokens.DrainToken.Span)
                }
            }, ct).ConfigureAwait(false);

            if (!await call.ResponseStream.MoveNext(ct).ConfigureAwait(false))
            {
                call.Dispose();
                return Failure("RELAY_AUTH_FAILED", "Relay closed the stream before returning an auth result.");
            }

            var result = call.ResponseStream.Current;
            if (result.PayloadCase != MailboxStreamServerMessage.PayloadOneofCase.AuthResult ||
                result.AuthResult is not { Authenticated: true })
            {
                var reason = result.AuthResult?.Reason;
                call.Dispose();
                return Failure("RELAY_AUTH_FAILED",
                    string.IsNullOrEmpty(reason) ? "Mailbox stream authentication failed." : reason);
            }

            var initialServerTime = result.ServerTimeEpochMillis > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)result.ServerTimeEpochMillis)
                : (DateTimeOffset?)null;

            var session = new GrpcMailboxStreamSession(
                call,
                new RelayDeviceAccountId(tokens.OwnerIdentityId, tokens.DeviceId),
                initialServerTime,
                _timeProvider);
            return DomainResult<IMailboxStreamSession>.Success(session);
        }
        catch (RpcException ex)
        {
            call?.Dispose();
            return Failure("STREAM_OPEN_FAILED", ex.Status.Detail ?? ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            call?.Dispose();
            return Failure("STREAM_OPEN_FAILED", ex.Message);
        }
        catch (UriFormatException ex)
        {
            call?.Dispose();
            return Failure("STREAM_OPEN_FAILED", ex.Message);
        }
        catch (ArgumentException ex)
        {
            call?.Dispose();
            return Failure("STREAM_OPEN_FAILED", ex.Message);
        }
    }

    private static DomainResult<IMailboxStreamSession> Failure(string code, string description)
        => DomainResult<IMailboxStreamSession>.Failure(new DomainError(code, description));

    private sealed class GrpcMailboxStreamSession : IMailboxStreamSession
    {
        private const int ChannelCapacity = 256;

        private readonly AsyncDuplexStreamingCall<MailboxStreamClientMessage, MailboxStreamServerMessage> _call;
        private readonly Channel<QueuedMailboxEnvelope> _channel;
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private readonly CancellationTokenSource _pumpCts = new();
        private readonly Task _pump;
        private int _disposed;
        private long _serverTimeEpochMillis;
        private int _isQueueEmpty;

        public GrpcMailboxStreamSession(
            AsyncDuplexStreamingCall<MailboxStreamClientMessage, MailboxStreamServerMessage> call,
            RelayDeviceAccountId account,
            DateTimeOffset? initialServerTime,
            IDateTimeProvider timeProvider)
        {
            _call = call;
            LocalDeviceId = account.DeviceId;
            if (initialServerTime.HasValue)
            {
                _serverTimeEpochMillis = initialServerTime.Value.ToUnixTimeMilliseconds();
            }

            _channel = Channel.CreateBounded<QueuedMailboxEnvelope>(
                new BoundedChannelOptions(ChannelCapacity)
                {
                    SingleWriter = true,
                    SingleReader = true,
                    FullMode = BoundedChannelFullMode.Wait
                });
            _pump = Task.Run(() => PumpAsync(account, timeProvider));
        }

        public DeviceId LocalDeviceId { get; }

        public DateTimeOffset? ServerTimeUtc
        {
            get
            {
                var ms = Interlocked.Read(ref _serverTimeEpochMillis);
                return ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            }
        }

        public bool IsQueueEmpty => Volatile.Read(ref _isQueueEmpty) != 0;

        public IAsyncEnumerable<QueuedMailboxEnvelope> Envelopes => _channel.Reader.ReadAllAsync();

        public async Task<DomainResult> AcknowledgeAsync(MailboxQueueId queueId, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(queueId);

            await _writeGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _call.RequestStream.WriteAsync(new MailboxStreamClientMessage
                {
                    Ack = new MailboxAckProto { QueueId = queueId.Value, Acknowledged = true }
                }, ct).ConfigureAwait(false);
                return DomainResult.Success();
            }
            catch (RpcException ex)
            {
                return DomainResult.Failure(
                    new DomainError("STREAM_ACK_FAILED", ex.Status.Detail ?? ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                return DomainResult.Failure(
                    new DomainError("STREAM_ACK_FAILED", ex.Message));
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private async Task PumpAsync(RelayDeviceAccountId account, IDateTimeProvider timeProvider)
        {
            Exception? fault = null;
            try
            {
                while (await _call.ResponseStream.MoveNext(_pumpCts.Token).ConfigureAwait(false))
                {
                    var msg = _call.ResponseStream.Current;
                    if (msg.ServerTimeEpochMillis > 0)
                    {
                        Interlocked.Exchange(ref _serverTimeEpochMillis, (long)msg.ServerTimeEpochMillis);
                    }

                    if (msg.HasQueueEmpty && msg.QueueEmpty)
                    {
                        Volatile.Write(ref _isQueueEmpty, 1);
                    }

                    if (msg.PayloadCase != MailboxStreamServerMessage.PayloadOneofCase.Envelope ||
                        msg.Envelope is null)
                    {
                        continue;
                    }

                    var now = timeProvider.UtcNow;
                    var enqueuedAt = msg.Envelope.EnqueuedAtUtc?.ToDateTimeOffset() ?? now;
                    var expiry = now + EnvelopeExpiryWindow;
                    var ciphertext = msg.Envelope.EnvelopePayload.ToByteArray();

                    var queueId = MailboxQueueId.Create(msg.Envelope.QueueId);
                    if (queueId.IsFailure)
                    {
                        continue;
                    }

                    var envelope = new MailboxEnvelope(
                        EnvelopeId.New(), account, ciphertext, enqueuedAt, expiry);
                    await _channel.Writer.WriteAsync(
                        new QueuedMailboxEnvelope(queueId.Value!, envelope),
                        _pumpCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_pumpCts.IsCancellationRequested)
            {
            }
            catch (RpcException ex) when (_pumpCts.IsCancellationRequested || ex.StatusCode == StatusCode.Cancelled)
            {
            }
            catch (RpcException ex)
            {
                fault = ex;
            }
            catch (InvalidOperationException ex)
            {
                if (!_pumpCts.IsCancellationRequested)
                {
                    fault = ex;
                }
            }
            catch (Exception ex)
            {
                fault = ex;
            }
            finally
            {
                _channel.Writer.TryComplete(fault);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await _call.RequestStream.CompleteAsync().ConfigureAwait(false);
            }
            catch
            {
            }

            _pumpCts.Cancel();
            try
            {
                await _pump.ConfigureAwait(false);
            }
            catch
            {
            }

            while (_channel.Reader.TryRead(out var item))
            {
                CryptographicOperations.ZeroMemory(
                    MemoryMarshal.AsMemory(item.Envelope.Ciphertext).Span);
            }

            _call.Dispose();
            _writeGate.Dispose();
            _pumpCts.Dispose();
        }
    }
}
