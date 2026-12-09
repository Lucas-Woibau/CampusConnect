using System.Net;
using System.Security.Cryptography;
using System.Text;
using CampusConnect.Models;

namespace CampusConnect.Services;

public static class PushSubscriptionValidator
{
    public static bool ValidateEndpoint(
        string? endpoint,
        PushSettings settings,
        out string normalizedEndpoint,
        out string? error)
    {
        normalizedEndpoint = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            error = "Endpoint de notificação é obrigatório.";
            return false;
        }

        var trimmed = endpoint.Trim();
        if (trimmed.Length > 512)
        {
            error = "Endpoint de notificação excede o tamanho máximo permitido.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "Endpoint de notificação inválido.";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Endpoint de notificação deve usar HTTPS.";
            return false;
        }

        if (!uri.IsDefaultPort)
        {
            error = "Endpoint de notificação deve usar a porta padrão 443.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Endpoint de notificação não pode conter credenciais.";
            return false;
        }

        var host = uri.Host;
        if (string.IsNullOrWhiteSpace(host) ||
            uri.HostNameType != UriHostNameType.Dns ||
            IPAddress.TryParse(host, out _))
        {
            error = "Host do endpoint de notificação inválido.";
            return false;
        }

        if (!IsHostAllowed(host, settings.AllowedEndpointHosts))
        {
            error = "Provedor de notificação não permitido.";
            return false;
        }

        normalizedEndpoint = uri.AbsoluteUri;
        return true;
    }

    public static bool ValidateKeys(
        string? p256dh,
        string? auth,
        out string normalizedP256dh,
        out string normalizedAuth,
        out string? error)
    {
        normalizedP256dh = string.Empty;
        normalizedAuth = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(p256dh) || string.IsNullOrWhiteSpace(auth))
        {
            error = "Chaves criptográficas da inscrição são obrigatórias.";
            return false;
        }

        var pTrimmed = p256dh.Trim();
        var aTrimmed = auth.Trim();
        if (pTrimmed.Length > 200 || aTrimmed.Length > 100)
        {
            error = "Chaves criptográficas inválidas.";
            return false;
        }

        if (!TryDecodeBase64Url(pTrimmed, out var pBytes) || pBytes.Length != 65 || pBytes[0] != 0x04)
        {
            error = "Chave p256dh inválida.";
            return false;
        }

        if (!TryDecodeBase64Url(aTrimmed, out var aBytes) || aBytes.Length != 16)
        {
            error = "Segredo auth inválido.";
            return false;
        }

        normalizedP256dh = pTrimmed;
        normalizedAuth = aTrimmed;
        return true;
    }

    public static string ComputeEndpointHash(string endpoint)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(endpoint));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsHostAllowed(string host, IReadOnlyList<string> allowedHosts)
    {
        foreach (var pattern in allowedHosts)
        {
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            var p = pattern.Trim();
            if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = p[1..]; // ".domain.tld"
                if (host.Length > suffix.Length &&
                    host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(host, p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryDecodeBase64Url(string input, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        try
        {
            var s = input.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: return false;
            }
            bytes = Convert.FromBase64String(s);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
