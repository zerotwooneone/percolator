namespace Percolator.PluginSdk;

public readonly record struct AppId(byte Value)
{
    public static readonly AppId SystemControl = new(0x00);
    public static readonly AppId Chat = new(0x01);
    /// <summary>
    /// Reserved carrier for 0-RTT handshake greetings — no app registers it, so a
    /// greeting frame resolves no handler and is silently discarded after the AEAD
    /// verification it exists to provide.
    /// </summary>
    public static readonly AppId SessionGreeting = new(0x02);
    public static readonly AppId FileTransferControl = new(0x03);

    public override string ToString() => $"AppId(0x{Value:X2})";
}
