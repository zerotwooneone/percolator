using Percolator.Domain.Channels.Model;
using Percolator.Domain.Security.Model;

namespace Percolator.Application.Ports;

public interface IGroupStatePersistenceUnit
{
    Task SaveGroupAndCredentialsAsync(
        GroupChannel group,
        GroupCredentials credentials,
        CancellationToken ct = default);
}
