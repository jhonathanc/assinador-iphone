// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Certificates;
using Org.BouncyCastle.X509;

namespace Assinador.Core.Trust;

public sealed record TrustMaterial(
    IReadOnlyList<X509Certificate> IcpRoots,
    IReadOnlyList<X509Certificate> GovAuthorities)
{
    public const string GovRootFingerprint = "163BD003BC0DF2BEAB88174B6D5B450B6E1DC973A64B2DC2A33218544F49EF4E";

    public static TrustMaterial Load()
    {
        var library = typeof(TrustMaterial).Assembly;
        X509Certificate[] LoadPrefix(string prefix) => library.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(name =>
            {
                using var stream = library.GetManifestResourceStream(name)!;
                return new X509CertificateParser().ReadCertificate(stream);
            }).ToArray();
        var material = new TrustMaterial(LoadPrefix("Trust.ICP."), LoadPrefix("Trust.Gov."));
        if (material.IcpRoots.Count != 6 || material.GovAuthorities.Count != 3 ||
            material.GovAuthorities.Count(c => CertificateIdentity.Fingerprint(c) == GovRootFingerprint) != 1)
            throw new InvalidDataException("As âncoras públicas incluídas estão incompletas.");
        return material;
    }
}
