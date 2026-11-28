namespace Percolator.Simulator.Features.State.Models;

public sealed record NetworkChaosProfile(int LatencyMs = 0, int PacketDropPercent = 0, int JitterMs = 0)
{
    public bool IsActive => LatencyMs > 0 || PacketDropPercent > 0 || JitterMs > 0;
}
