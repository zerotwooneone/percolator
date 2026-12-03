using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Sessions;

/// <summary>
/// Default single-device implementation: the node operates as its primary device only.
/// Replace this registration when multi-device support lands.
/// </summary>
public sealed class PrimaryLocalDeviceContext : ILocalDeviceContext
{
    public DeviceId LocalDeviceId => DeviceId.Primary;
}
