using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Checkup.Tests.Support;

/// <summary>
/// Answers one TLS call with a certificate whose issuer is not sent along. The certificate says where to fetch it, and
/// this server also stands at that address, so a test can see whether somebody came.
/// </summary>
internal sealed class TlsServer : IDisposable
{
    private readonly TcpListener _server = new(IPAddress.Loopback, 0),
        _issuer = new(IPAddress.Loopback, 0);
    private readonly Task<TcpClient> _asked;
    private readonly Task _serving;

    public int Port => ((IPEndPoint)_server.LocalEndpoint).Port;

    public TlsServer(CancellationToken ct)
    {
        _server.Start();
        _issuer.Start();
        _asked = _issuer.AcceptTcpClientAsync(ct).AsTask();
        _serving = ServeAsync(
            Certificate($"http://127.0.0.1:{((IPEndPoint)_issuer.LocalEndpoint).Port}/issuer.crt"),
            ct
        );
    }

    /// <summary>Whether the address of the issuer was asked, after the call is over.</summary>
    public async Task<bool> IssuerWasAsked(CancellationToken ct)
    {
        await _serving;
        await Task.Delay(100, ct);
        return _asked.IsCompleted;
    }

    private async Task ServeAsync(X509Certificate2 leaf, CancellationToken ct)
    {
        using var client = await _server.AcceptTcpClientAsync(ct);
        await using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = SslStreamCertificateContext.Create(leaf, null, offline: true),
                },
                ct
            );
        }
        catch (IOException) { }
        leaf.Dispose();
    }

    private static X509Certificate2 Certificate(string issuerUrl)
    {
        using var issuerKey = RSA.Create(2048);
        var issuer = new CertificateRequest(
            "CN=Made-up issuer",
            issuerKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuerCertificate = issuer.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-2),
            DateTimeOffset.UtcNow.AddDays(90)
        );
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=shop.example.org",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension([], [issuerUrl]));
        using var signed = request
            .Create(issuerCertificate, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(5), [1, 2, 3])
            .CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(signed.Export(X509ContentType.Pkcs12), null);
    }

    public void Dispose()
    {
        _server.Stop();
        _issuer.Stop();
    }
}
