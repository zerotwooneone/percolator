using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Percolator.Simulator.Features.RelayedChat;

/// <summary>
/// Detects the host's primary non-loopback IPv4 LAN address for cross-machine simulator testing.
/// </summary>
public static class LanAddressDetector
{
    public const string LoopbackHost = "127.0.0.1";

    private static readonly string[] VirtualAdapterHints =
    [
        "wsl",
        "hyper-v",
        "vethernet",
        "docker",
        "virtualbox",
        "vmware",
        "tailscale",
        "zerotier",
        "loopback"
    ];

    public static string DetectPrimaryLanIpv4()
    {
        // Primary: ask the OS routing table via an unconnected UDP socket (no packets are sent).
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("1.1.1.1", 80);
            if (socket.LocalEndPoint is IPEndPoint local && IsUsableLanIpv4(local.Address))
            {
                return local.Address.ToString();
            }
        }
        catch
        {
            // Fall through to interface enumeration (e.g. offline/isolated LAN without default route).
        }

        // Fallback: enumerate active physical-looking network interfaces.
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                if (LooksLikeVirtualAdapter(nic.Name) || LooksLikeVirtualAdapter(nic.Description))
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (IsUsableLanIpv4(unicast.Address))
                    {
                        return unicast.Address.ToString();
                    }
                }
            }
        }
        catch
        {
            // Fall through to loopback.
        }

        return LoopbackHost;
    }

    private static bool IsUsableLanIpv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        // Exclude APIPA link-local 169.254.0.0/16 and unspecified 0.0.0.0
        if (bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254))
        {
            return false;
        }

        return true;
    }

    private static bool LooksLikeVirtualAdapter(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var hint in VirtualAdapterHints)
        {
            if (text.Contains(hint, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
