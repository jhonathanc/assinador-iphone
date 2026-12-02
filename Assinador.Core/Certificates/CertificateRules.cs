// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace Assinador.Core.Certificates;

public static class CertificateRules
{
    public static string Algorithm(X509Certificate certificate) =>
        certificate.SubjectPublicKeyInfo.Algorithm.Algorithm.Id switch
        {
            "1.2.840.113549.1.1.1" => "RSA",
            "1.2.840.10045.2.1" => "ECDSA",
            _ => throw new InvalidDataException("Tipo de chave não suportado. Use RSA ou EC.")
        };

    public static void ValidateHolder(X509Certificate certificate, DateTimeOffset at)
    {
        if (at.UtcDateTime > certificate.NotAfter.ToUniversalTime())
            throw new InvalidDataException("O certificado está vencido.");
        if (at.UtcDateTime < certificate.NotBefore.ToUniversalTime())
            throw new InvalidDataException("O certificado ainda não é válido.");
        if (certificate.GetBasicConstraints() >= 0)
            throw new InvalidDataException("Selecione um certificado de titular, não de autoridade certificadora.");
        if (certificate.GetKeyUsage() is { } usage && !usage.Take(2).Any(x => x))
            throw new InvalidDataException("O certificado não permite assinatura digital.");
        _ = Algorithm(certificate);
    }

    public static void VerifyKey(X509Certificate certificate, Func<byte[], byte[]> sign)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var verifier = SignerUtilities.GetSigner(Algorithm(certificate) == "RSA" ? "SHA256withRSA" : "SHA256withECDSA");
        verifier.Init(false, certificate.GetPublicKey());
        verifier.BlockUpdate(challenge, 0, challenge.Length);
        if (!verifier.VerifySignature(sign(challenge)))
            throw new InvalidDataException("A chave privada não corresponde ao certificado.");
    }

    // Collect only linked issuers for CMS. An imported self-signed certificate is never a trust anchor.
    public static IReadOnlyList<X509Certificate> AvailableChain(X509Certificate leaf, IEnumerable<X509Certificate> candidates)
    {
        var remaining = candidates.Where(x => !x.Equals(leaf)).Distinct().ToList();
        var chain = new List<X509Certificate> { leaf };
        while (!IsSelfSigned(chain[^1]))
        {
            var issuer = remaining.FirstOrDefault(x => x.GetBasicConstraints() >= 0
                && chain[^1].IssuerDN.Equivalent(x.SubjectDN, true) && IsSignedBy(chain[^1], x));
            if (issuer is null)
                break;
            chain.Add(issuer);
            remaining.Remove(issuer);
        }
        return chain;
    }

    public static bool IsSelfSigned(X509Certificate certificate) =>
        certificate.SubjectDN.Equivalent(certificate.IssuerDN, true) && IsSignedBy(certificate, certificate);

    private static bool IsSignedBy(X509Certificate certificate, X509Certificate issuer)
    {
        try
        {
            certificate.Verify(issuer.GetPublicKey());
            return true;
        }
        catch (Exception ex) when (ex is GeneralSecurityException or InvalidKeyException or ArgumentException)
        {
            return false;
        }
    }
}
