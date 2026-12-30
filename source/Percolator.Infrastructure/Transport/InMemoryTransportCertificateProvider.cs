namespace Percolator.Infrastructure.Transport;

using System;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

public sealed class InMemoryTransportCertificateProvider : ITransportCertificateProvider
{
    private static readonly Oid ServerAuthenticationOid = new("1.3.6.1.5.5.7.3.1");
    private static readonly Oid ClientAuthenticationOid = new("1.3.6.1.5.5.7.3.2");

    private readonly bool _includeNetworkInterfaceSans;
    private readonly object _lock = new();
    private X509Certificate2? _certificate;
    private bool _disposed;

    /// <param name="includeNetworkInterfaceSans">True to enumerate local NIC IPs into the
    /// cert SAN (LAN-facing peers); false for internet-facing listeners so the cert does
    /// not disclose internal interface topology.</param>
    public InMemoryTransportCertificateProvider(bool includeNetworkInterfaceSans = true)
    {
        _includeNetworkInterfaceSans = includeNetworkInterfaceSans;
    }

    public X509Certificate2 GetCertificate()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _certificate ??= CreateEphemeralCertificate();
        }
    }

    public ValueTask<X509Certificate2> GetOrCreateServerCertificateAsync(CancellationToken ct = default)
    {
        return ValueTask.FromResult(GetCertificate());
    }

    public ValueTask<X509Certificate2> RotateCertificateAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _certificate?.Dispose();
            _certificate = CreateEphemeralCertificate();
            return ValueTask.FromResult(_certificate);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CleanupCertificateUnderLock();
        }
    }

    private void CleanupCertificateUnderLock()
    {
        if (_certificate == null)
        {
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows() && _certificate.GetECDsaPrivateKey() is ECDsaCng cngKey)
            {
                try
                {
                    cngKey.Key.Delete();
                }
                catch
                {
                    // Best effort CNG key deletion
                }
            }
        }
        finally
        {
            _certificate.Dispose();
            _certificate = null;
        }
    }

    private X509Certificate2 CreateEphemeralCertificate()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(new X500DistinguishedName("CN=PercolatorEphemeralPeer"), ecdsa, HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            true));

        var eku = new OidCollection
        {
            ServerAuthenticationOid,
            ClientAuthenticationOid
        };
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(eku, false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        TransportCertificateSanBuilder.PopulateSan(sanBuilder, _includeNetworkInterfaceSans);
        req.CertificateExtensions.Add(sanBuilder.Build());

        using var selfSigned = req.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddYears(1));

        if (OperatingSystem.IsWindows())
        {
            var tempPfxPath = Path.Combine(Path.GetTempPath(), $"ephemeral-{Guid.NewGuid():N}.pfx");
            var passwordBytes = new byte[32];
            RandomNumberGenerator.Fill(passwordBytes);
            var passwordChars = Convert.ToHexString(passwordBytes);

            try
            {
                var pfxBytes = selfSigned.Export(X509ContentType.Pfx, passwordChars);
                try
                {
                    File.WriteAllBytes(tempPfxPath, pfxBytes);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pfxBytes);
                }

                return X509CertificateLoader.LoadPkcs12FromFile(
                    tempPfxPath,
                    passwordChars,
                    X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
                if (File.Exists(tempPfxPath))
                {
                    try { File.Delete(tempPfxPath); } catch { }
                }
            }
        }

        var unencryptedPfx = selfSigned.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(unencryptedPfx, null, X509KeyStorageFlags.EphemeralKeySet);
    }
}
