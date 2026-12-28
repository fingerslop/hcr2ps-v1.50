using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Hcr2Server.Net;

public static class Tls
{
    // self signed, the client needs a patch to skip the check anyway
    public static X509Certificate2 LoadOrCreateCertificate(string path)
    {
        if (!File.Exists(path))
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=*.fingersoft.net", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("*.fingersoft.net");
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, created.Export(X509ContentType.Pfx));
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null);
    }

    // works with and without tls on the same port, tls always starts with 0x16
    public static async Task<Stream> OpenStreamAsync(Socket socket, X509Certificate2 certificate, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        socket.NoDelay = true;
        var stream = new NetworkStream(socket, ownsSocket: true);
        var first = new byte[1];
        await socket.ReceiveAsync(first, SocketFlags.Peek, timeout.Token);
        if (first[0] != 0x16) return stream;

        var tls = new SslStream(stream);
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, timeout.Token);
        return tls;
    }
}
