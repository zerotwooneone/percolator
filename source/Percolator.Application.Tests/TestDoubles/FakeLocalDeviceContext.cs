using Percolator.Application.Ports;
using Percolator.Domain.Identities.ValueObjects;

namespace Percolator.Application.Tests.TestDoubles;

public sealed class FakeLocalDeviceContext : ILocalDeviceContext
{
    public FakeLocalDeviceContext(DeviceId? localDeviceId = null)
    {
        LocalDeviceId = localDeviceId ?? DeviceId.Primary;
    }

    public DeviceId LocalDeviceId { get; set; }
}
