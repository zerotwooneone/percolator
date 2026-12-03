using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Ports;

/// <summary>
/// Supplies the running node's own device identity. Application services must resolve the
/// local device through this port instead of hardcoding <see cref="DeviceId.Primary"/> so
/// multi-device support later requires only a new implementation — zero service rewiring.
/// </summary>
public interface ILocalDeviceContext
{
    DeviceId LocalDeviceId { get; }
}
