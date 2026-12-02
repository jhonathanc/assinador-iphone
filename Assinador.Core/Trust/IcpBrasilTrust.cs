// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Certificates;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Pkix;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities.Collections;
using Org.BouncyCastle.X509;
using Org.BouncyCastle.X509.Store;

namespace Assinador.Core.Trust;

public enum CertificateRoot { Unknown, IcpBrasil, GovBr }

public sealed record Qualification(bool Qualified, string Explanation, IReadOnlyList<string> Details,
    CertificateRoot Root, IReadOnlyList<X509Certificate> Chain)
{
    public bool ShowValidatorLink => Root is CertificateRoot.IcpBrasil or CertificateRoot.GovBr;
    public string SealText => Qualified
        ? "Assinatura qualificada (com raiz na ICP-Brasil)"
        : "Assinatura digital com certificado";
}

public sealed class RevokedCertificateException() : Exception("Certificado revogado. A assinatura foi bloqueada.");

public sealed class IcpBrasilTrust(TrustMaterial material, VerifiedCrlCache cache,
    Func<Uri, CancellationToken, Task<byte[]>> download)
{
    public async Task<Qualification> EvaluateAsync(IReadOnlyList<X509Certificate> chain, DateTimeOffset now,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (chain.Count == 0)
            throw new InvalidDataException("O certificado não possui cadeia de certificação.");
        var utc = now.UtcDateTime;
        var leaf = chain[0];
        CertificateRules.ValidateHolder(leaf, now);
        var candidates = chain.Concat(material.GovAuthorities).Distinct().ToArray();
        var anchors = material.IcpRoots.Concat(material.GovAuthorities.Where(IsGovRoot))
            .Where(x => x.NotBefore.ToUniversalTime() <= utc && x.NotAfter.ToUniversalTime() >= utc)
            .Select(x => new TrustAnchor(x, null)).ToHashSet();
        var path = BuildPath(leaf, candidates, anchors, utc);
        var details = new List<string>();
        if (path is null)
            return new(false, "Cadeia não reconhecida entre as raízes ICP-Brasil e gov.br autorizadas.",
                details, CertificateRoot.Unknown, CertificateRules.AvailableChain(leaf, candidates));

        var anchor = path.TrustAnchor.TrustedCert;
        var root = IsGovRoot(anchor) ? CertificateRoot.GovBr : CertificateRoot.IcpBrasil;
        var certificates = path.CertPath.Certificates;
        var signingChain = certificates.Append(anchor).ToArray();

        Qualification Result(bool qualified, string explanation) => new(qualified, explanation, details, root, signingChain);
        var acceptedCrls = new List<X509Crl>();
        var missingCrl = false;
        for (var i = 0; i < certificates.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var crls = await CheckRevocationAsync(certificates[i], signingChain[i + 1], utc, details, token)
                .ConfigureAwait(false);
            missingCrl |= crls.Count == 0;
            acceptedCrls.AddRange(crls);
        }

        if (root == CertificateRoot.IcpBrasil && !HasIcpPolicy(leaf))
            return Result(false, "Não foi identificada uma política de certificado ICP-Brasil para o selo qualificado.");
        if (missingCrl)
            return Result(false, "Não foi possível verificar a revogação de toda a cadeia. O selo ficará sem a indicação de qualificada.");

        if (!ValidateRevocation(path.CertPath, path.TrustAnchor, candidates, acceptedCrls, utc))
            return Result(false, "A validação completa da cadeia não foi concluída. Selo sem indicação de qualificada.");

        details.Add("Validação PKIX concluída.");
        return root == CertificateRoot.IcpBrasil
            ? Result(true, "Cadeia e revogação verificadas até uma raiz oficial da ICP-Brasil.")
            : Result(false, "Cadeia e revogação verificadas até a raiz gov.br de referência.");
    }

    private async Task<IReadOnlyList<X509Crl>> CheckRevocationAsync(X509Certificate certificate, X509Certificate issuer,
        DateTime utc, List<string> details, CancellationToken token)
    {
        var collected = new List<(Uri Uri, X509Crl Crl, bool CompleteScope)>();
        var path = new PkixCertPath(new List<X509Certificate> { certificate });
        var anchor = new TrustAnchor(issuer, null);
        foreach (var uri in DistributionPoints(certificate).Take(4))
        {
            token.ThrowIfCancellationRequested();
            // O diagnóstico usa apenas o host público, sem parâmetros, caminho ou dados do titular.
            if (cache.Read(uri, utc) is { } cached)
            {
                details.Add($"LCR em cache dentro da validade: {uri.IdnHost}.");
                if (TryAccept(cached, uri))
                    return StoreAccepted();
            }
            details.Add($"Consultando LCR: {uri.IdnHost}.");
            byte[] bytes;
            try
            {
                bytes = await download(uri, token).ConfigureAwait(false);
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or HttpRequestException or OperationCanceledException)
            {
                details.Add($"Falha ao obter a LCR de {uri.IdnHost}.");
                continue;
            }
            if (TryAccept(bytes, uri))
                return StoreAccepted();
        }
        return [];

        bool TryAccept(byte[] bytes, Uri uri)
        {
            try
            {
                if (bytes.Length > CrlDownloader.MaximumBytes)
                    return false;
                foreach (var crl in new X509CrlParser().ReadCrls(bytes))
                {
                    if (!crl.IssuerDN.Equivalent(issuer.SubjectDN, true) || !VerifiedCrlCache.IsCurrent(crl, utc) ||
                        issuer.GetKeyUsage() is { } usage && (usage.Length <= 6 || !usage[6]))
                        continue;
                    try { crl.Verify(issuer.GetPublicKey()); }
                    catch (GeneralSecurityException) { continue; }

                    // Do not treat an out-of-scope serial match as a confirmed revocation.
                    // Inspect each applicable list before allowing combined reason coverage.
                    var completeScope = ValidateRevocation(path, anchor, [issuer], [crl], utc);
                    collected.Add((uri, crl, completeScope));
                }
                if (collected.Count > 0 &&
                    ValidateRevocation(path, anchor, [issuer], collected.Select(x => x.Crl), utc))
                    return true;
            }
            catch (Exception error) when (error is GeneralSecurityException or IOException or ArgumentException)
            {
                // A damaged response or cache entry is treated as unavailable.
            }
            details.Add($"LCR sem cobertura PKIX completa em {uri.IdnHost}.");
            return false;
        }

        X509Crl[] StoreAccepted()
        {
            foreach (var entry in collected.Where(x => x.CompleteScope)
                .GroupBy(x => x.Uri).Select(g => g.MaxBy(x => x.Crl.ThisUpdate)))
            {
                try { cache.Store(entry.Uri, entry.Crl); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    details.Add("Não foi possível armazenar a LCR em cache.");
                }
            }
            details.Add("LCR e escopo verificados.");
            return collected.Select(x => x.Crl).ToArray();
        }
    }

    private static bool ValidateRevocation(PkixCertPath path, TrustAnchor anchor, IEnumerable<X509Certificate> candidates,
        IEnumerable<X509Crl> crls, DateTime utc)
    {
        var parameters = new PkixParameters(new HashSet<TrustAnchor> { anchor })
        {
            Date = utc, IsRevocationEnabled = true, IsUseDeltasEnabled = false
        };
        parameters.AddStoreCert(CollectionUtilities.CreateStore(candidates));
        parameters.AddStoreCrl(CollectionUtilities.CreateStore(crls.Distinct()));
        try
        {
            new PkixCertPathValidator().Validate(path, parameters);
            return true;
        }
        catch (PkixCertPathValidatorException error)
        {
            // BC 2.6.2 exposes the checked revocation verdict in the exception text, without a reason enum.
            for (Exception? cause = error; cause is not null; cause = cause.InnerException)
                if (cause.Message.StartsWith("Certificate revocation after ", StringComparison.Ordinal))
                    throw new RevokedCertificateException();
            return false;
        }
    }

    private static PkixCertPathBuilderResult? BuildPath(X509Certificate leaf, X509Certificate[] candidates,
        HashSet<TrustAnchor> anchors, DateTime utc)
    {
        if (anchors.Count == 0)
            return null;
        var builder = new PkixBuilderParameters(anchors, new X509CertStoreSelector { Certificate = leaf })
        {
            Date = utc, IsRevocationEnabled = false, MaxPathLength = 8
        };
        builder.AddStoreCert(CollectionUtilities.CreateStore(candidates));
        try { return new PkixCertPathBuilder().Build(builder); }
        catch (PkixCertPathBuilderException) { return null; }
    }

    private static bool IsGovRoot(X509Certificate cert) =>
        CertificateIdentity.Fingerprint(cert) == TrustMaterial.GovRootFingerprint;

    private static bool HasIcpPolicy(X509Certificate leaf) =>
        leaf.GetExtensionValue(X509Extensions.CertificatePolicies) is { } encoded &&
        CertificatePolicies.GetInstance(encoded.GetOctets()).GetPolicyInformation().Any(policy =>
        {
            var oid = policy.PolicyIdentifier.Id.Split('.');
            return oid.Length >= 7 && string.Join('.', oid.Take(5)) == "2.16.76.1.2" &&
                oid[5] is "1" or "2" or "3" or "4";
        });

    private static IEnumerable<Uri> DistributionPoints(X509Certificate certificate)
    {
        if (certificate.GetExtensionValue(X509Extensions.CrlDistributionPoints) is not { } extension)
            return [];
        return CrlDistPoint.GetInstance(extension.GetOctets()).GetDistributionPoints()
            .Select(x => x.DistributionPointName).OfType<DistributionPointName>()
            .Where(x => x.Type == DistributionPointName.FullName)
            .SelectMany(x => GeneralNames.GetInstance(x.Name).GetNames())
            .Where(x => x.TagNo == GeneralName.UniformResourceIdentifier)
            .Select(x => Uri.TryCreate(x.Name.ToString(), UriKind.Absolute, out var uri) ? uri : null)
            .OfType<Uri>().Where(CrlDownloader.IsEligible).Distinct();
    }
}
