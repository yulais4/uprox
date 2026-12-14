using System.Net;

namespace UProx.Core;

public class ProxmoxApiException : Exception
{
    public HttpStatusCode? StatusCode { get; }

    public ProxmoxApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }

    public bool IsUnauthorized => StatusCode == HttpStatusCode.Unauthorized;
}

/// <summary>
/// Thrown when the server presents a certificate that the OS does not trust and whose
/// fingerprint has not been pinned. The UI should ask the user and retry with the pin.
/// </summary>
public sealed class CertificateNotTrustedException : ProxmoxApiException
{
    public ServerCertificateInfo Certificate { get; }

    public CertificateNotTrustedException(ServerCertificateInfo certificate, Exception? inner = null)
        : base(CoreText.T("Сертификат сервера не является доверенным.", "The server certificate is not trusted."), null, inner)
    {
        Certificate = certificate;
    }
}

public sealed record ServerCertificateInfo(
    string Subject,
    string Issuer,
    DateTime NotBefore,
    DateTime NotAfter,
    string Sha256Fingerprint,
    string Errors);
