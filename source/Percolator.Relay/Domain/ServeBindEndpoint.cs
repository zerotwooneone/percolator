using System.Net;
using Percolator.Application.Ports;
using Percolator.Domain.Common;

namespace Percolator.Relay.Domain;

/// <summary>
/// Configured gRPC serving bind endpoint (§2.1). Requires an explicit port and
/// rejects port 0 — relay serving binds a configured port, not an ephemeral one.
/// (Ephemeral binds stay legal in the shared StartTransportStep for harness and
/// Desktop callers; the relay enforces the constraint here, at its own config
/// boundary.)
/// </summary>
internal sealed record ServeBindEndpoint
{
    public IPAddress Address { get; }
    public PortNumber Port { get; }

    private ServeBindEndpoint(IPAddress address, PortNumber port)
    {
        Address = address;
        Port = port;
    }

    public static DomainResult<ServeBindEndpoint> Parse(string? bindAddress, string? port)
    {
        if (!IPAddress.TryParse(bindAddress, out var address))
        {
            return DomainResult<ServeBindEndpoint>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                $"Bind address '{bindAddress}' is not a valid IP address."));
        }

        if (!int.TryParse(port, out var portValue) || portValue is <= 0 or > 65535)
        {
            return DomainResult<ServeBindEndpoint>.Failure(new DomainError(
                RelayHostErrorCodes.ConfigInvalid,
                $"Bind port '{port}' is not a valid explicit port (1-65535; ephemeral 0 is not allowed for serving)."));
        }

        return DomainResult<ServeBindEndpoint>.Success(new ServeBindEndpoint(address, new PortNumber(portValue)));
    }
}
