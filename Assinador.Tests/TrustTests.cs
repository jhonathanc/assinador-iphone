// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Certificates;
using Assinador.Core.Trust;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace Assinador.Tests;

public sealed class TrustTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly Uri LeafUrl = new("https://lcr.example.com/titular.crl");
    private static readonly Uri IssuerUrl = new("https://lcr.example.com/emissora.crl");
    private readonly string directory = Directory.CreateTempSubdirectory("assinador-crl-").FullName;
    private CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CompletePkixAndFreshCrlsQualifyAndRemainUsableOffline()
    {
        var fixture = Chain();
        var cache = new VerifiedCrlCache(directory);
        var loads = 0;
        var trust = Trust(fixture, cache, uri =>
        {
            loads++;
            return fixture.Crl(uri).GetEncoded();
        });
        var qualified = await trust.EvaluateAsync(fixture.Certificates, Now, Token);
        Assert.True(qualified.Qualified, string.Join(" ", qualified.Details));
        Assert.True(qualified.ShowValidatorLink);
        Assert.Equal(2, loads);
        var offline = Trust(fixture, cache, _ => throw new HttpRequestException());
        Assert.True((await offline.EvaluateAsync(fixture.Certificates, Now, Token)).Qualified);
        Assert.False((await offline.EvaluateAsync(fixture.Certificates, Now.AddDays(2), Token)).Qualified);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("bad-signature")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-scope")]
    [InlineData("critical")]
    public async Task IncompleteRevocationRemovesQualificationAndRetainsRecognizedRoot(string failure)
    {
        var fixture = Chain();
        var anotherKey = NewKey();
        var trust = Trust(fixture, new(directory), uri =>
        {
            if (uri != LeafUrl)
                return fixture.Crl(uri).GetEncoded();

            return failure switch
            {
                "offline" => throw new HttpRequestException(),
                "expired" => CreateCrl(fixture.Issuer, thisUpdate: Now.AddDays(-2), nextUpdate: Now.AddDays(-1)).GetEncoded(),
                "future" => CreateCrl(fixture.Issuer, thisUpdate: Now.AddHours(1), nextUpdate: Now.AddDays(1)).GetEncoded(),
                "bad-signature" => CreateCrl(fixture.Issuer, signer: anotherKey.Private).GetEncoded(),
                "wrong-issuer" => CreateCrl(fixture.Root).GetEncoded(),
                "wrong-scope" => CreateCrl(fixture.Issuer, fixture.Leaf.Certificate,
                    idp: new IssuingDistributionPoint(new DistributionPointName(Names(IssuerUrl)), false, false, null, false, false)).GetEncoded(),
                _ => CreateCrl(fixture.Issuer, unknownCritical: true).GetEncoded()
            };
        });
        var result = await trust.EvaluateAsync(fixture.Certificates, Now, Token);
        Assert.False(result.Qualified);
        Assert.True(result.ShowValidatorLink);
        Assert.Equal(CertificateRoot.IcpBrasil, result.Root);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AConfirmedRevocationBlocksEvenWithoutAnotherCrlOrPolicy(bool leafRevoked)
    {
        var fixture = Chain(policy: false);
        var trust = Trust(fixture, new(directory), uri =>
        {
            if (leafRevoked ? uri == LeafUrl : uri == IssuerUrl)
                return fixture.Crl(uri, revoked: true).GetEncoded();
            throw new HttpRequestException();
        });
        await Assert.ThrowsAsync<RevokedCertificateException>(() => trust.EvaluateAsync(fixture.Certificates, Now, Token));
    }

    [Fact]
    public async Task ARevokedCertificateInAValidCachedCrlIsBlocked()
    {
        var fixture = Chain();
        var cache = new VerifiedCrlCache(directory);
        cache.Store(LeafUrl, fixture.Crl(LeafUrl, revoked: true));
        await Assert.ThrowsAsync<RevokedCertificateException>(() =>
            Trust(fixture, cache, _ => throw new HttpRequestException()).EvaluateAsync(fixture.Certificates, Now, Token));
    }

    [Fact]
    public async Task RejectsBadCachedSignatureAndRetriesPublicList()
    {
        var fixture = Chain();
        var cache = new VerifiedCrlCache(directory);
        cache.Store(LeafUrl, CreateCrl(fixture.Issuer, signer: NewKey().Private));
        var downloads = new List<Uri>();
        var trust = Trust(fixture, cache, uri =>
        {
            downloads.Add(uri);
            return fixture.Crl(uri).GetEncoded();
        });
        Assert.True((await trust.EvaluateAsync(fixture.Certificates, Now, Token)).Qualified);
        Assert.Contains(LeafUrl, downloads);
    }

    [Fact]
    public async Task ImportedRootsDoNotBecomeAnchorsAndPolicyIsRequired()
    {
        var fixture = Chain(policy: false);
        var trust = Trust(fixture, new(directory), uri => fixture.Crl(uri).GetEncoded());
        var result = await trust.EvaluateAsync(fixture.Certificates, Now, Token);
        Assert.False(result.Qualified);
        Assert.Contains("política", result.Explanation);
        var unknown = new IcpBrasilTrust(new([], []), new(directory), (_, _) => throw new InvalidOperationException());
        var untrusted = await unknown.EvaluateAsync(fixture.Certificates, Now, Token);
        Assert.Equal(CertificateRoot.Unknown, untrusted.Root);
        Assert.False(untrusted.ShowValidatorLink);
    }

    [Fact]
    public async Task IdentifiesEmbeddedGovRootByDerAndRejectsAnImpostorWithTheSameName()
    {
        var material = TrustMaterial.Load();
        Assert.Equal(6, material.IcpRoots.Count);
        var root = Assert.Single(material.GovAuthorities, x => CertificateIdentity.Fingerprint(x) == TrustMaterial.GovRootFingerprint);
        var issuer = Assert.Single(material.GovAuthorities, x => !x.Equals(root) && x.IssuerDN.Equivalent(root.SubjectDN));
        // A bundled authority is deliberately refused as a signer before it could receive any classification.
        Assert.Throws<InvalidDataException>(() => CertificateRules.ValidateHolder(issuer, Now));
        var impostor = Issue(root.SubjectDN.ToString(), null, true);
        var leaf = Issue("CN=Titular sintético", impostor, false, LeafUrl);
        var trust = new IcpBrasilTrust(material, new(directory), (_, _) => throw new InvalidOperationException());
        var result = await trust.EvaluateAsync([leaf.Certificate, impostor.Certificate], Now, Token);
        Assert.False(result.ShowValidatorLink);
        Assert.Equal(CertificateRoot.Unknown, result.Root);
    }

    [Theory]
    [InlineData(true, "CNPJ: 12.345.678/0001-90")]
    [InlineData(false, "CPF: 123.456.789-01")]
    public void ExtractsOtherNameWithPriorityForCnpj(bool legalEntity, string expected)
    {
        var names = new List<GeneralName>
        {
            new(GeneralName.OtherName, new OtherName(new DerObjectIdentifier("2.16.76.1.3.1"), new DerOctetString("0101199012345678901"u8.ToArray())))
        };
        if (legalEntity)
            names.Add(new(GeneralName.OtherName, new OtherName(new DerObjectIdentifier("2.16.76.1.3.3"), new DerUtf8String("12345678000190"))));
        var identity = Issue("CN=Pessoa de teste:10987654321", null, false, names: new GeneralNames(names.ToArray()));
        var display = CertificateIdentity.From(identity.Certificate);
        Assert.Equal("Pessoa de teste", display.Name);
        Assert.Equal(expected, display.Document);
    }

    [Fact]
    public void RejectsExpiredFutureAndAuthorities()
    {
        var fixture = Chain();
        Assert.Throws<InvalidDataException>(() => CertificateRules.ValidateHolder(fixture.Leaf.Certificate, Now.AddDays(50)));
        Assert.Throws<InvalidDataException>(() => CertificateRules.ValidateHolder(fixture.Leaf.Certificate, Now.AddDays(-50)));
        Assert.Throws<InvalidDataException>(() => CertificateRules.ValidateHolder(fixture.Issuer.Certificate, Now));
    }

    private static IcpBrasilTrust Trust(Fixture fixture, VerifiedCrlCache cache, Func<Uri, byte[]> load) =>
        new(new([fixture.Root.Certificate], []), cache, (uri, _) => Task.FromResult(load(uri)));

    private static Fixture Chain(bool policy = true)
    {
        var root = Issue("CN=Raiz de teste", null, true);
        var issuer = Issue("CN=Emissora de teste", root, true, IssuerUrl);
        return new(root, issuer, Issue("CN=Titular de teste", issuer, false, LeafUrl, policy));
    }

    private static Identity Issue(string subject, Identity? issuer, bool ca,
        Uri? crl = null, bool policy = true, GeneralNames? names = null)
    {
        var key = NewKey();
        var generator = new X509V3CertificateGenerator();
        var dn = new X509Name(subject);
        generator.SetSerialNumber(new BigInteger(1, Guid.NewGuid().ToByteArray()));
        generator.SetSubjectDN(dn);
        generator.SetIssuerDN(issuer?.Certificate.SubjectDN ?? dn);
        generator.SetNotBefore(Now.AddDays(-5).UtcDateTime);
        generator.SetNotAfter(Now.AddDays(30).UtcDateTime);
        generator.SetPublicKey(key.Public);
        generator.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(ca));
        generator.AddExtension(X509Extensions.KeyUsage, true, new KeyUsage(ca
            ? KeyUsage.KeyCertSign | KeyUsage.CrlSign : KeyUsage.DigitalSignature));
        if (policy && !ca)
            generator.AddExtension(X509Extensions.CertificatePolicies, false,
                new CertificatePolicies(new PolicyInformation(new DerObjectIdentifier("2.16.76.1.2.1.99"))));
        if (crl is not null)
            generator.AddExtension(X509Extensions.CrlDistributionPoints, false,
                new CrlDistPoint([new DistributionPoint(new DistributionPointName(Names(crl)), null, null)]));
        if (names is not null)
            generator.AddExtension(X509Extensions.SubjectAlternativeName, false, names);
        return new(key, generator.Generate(new Asn1SignatureFactory("SHA256WITHRSA", issuer?.Key.Private ?? key.Private)));
    }

    private static GeneralNames Names(Uri uri) => new(new GeneralName(GeneralName.UniformResourceIdentifier, uri.AbsoluteUri));

    private static X509Crl CreateCrl(Identity issuer, X509Certificate? revoked = null,
        DateTimeOffset? thisUpdate = null, DateTimeOffset? nextUpdate = null,
        AsymmetricKeyParameter? signer = null, IssuingDistributionPoint? idp = null, bool unknownCritical = false)
    {
        var crl = new X509V2CrlGenerator();
        crl.SetIssuerDN(issuer.Certificate.SubjectDN);
        crl.SetThisUpdate((thisUpdate ?? Now.AddHours(-1)).UtcDateTime);
        crl.SetNextUpdate((nextUpdate ?? Now.AddHours(8)).UtcDateTime);
        if (revoked is not null)
            crl.AddCrlEntry(revoked.SerialNumber, Now.AddMinutes(-20).UtcDateTime, CrlReason.KeyCompromise);
        if (idp is not null)
            crl.AddExtension(X509Extensions.IssuingDistributionPoint, true, idp);
        if (unknownCritical)
            crl.AddExtension(new DerObjectIdentifier("1.2.3.4.999"), true, DerNull.Instance);
        return crl.Generate(new Asn1SignatureFactory("SHA256WITHRSA", signer ?? issuer.Key.Private));
    }

    private static AsymmetricCipherKeyPair NewKey()
    {
        var generator = new RsaKeyPairGenerator();
        generator.Init(new KeyGenerationParameters(new SecureRandom(), 2048));
        return generator.GenerateKeyPair();
    }

    private sealed record Identity(AsymmetricCipherKeyPair Key, X509Certificate Certificate);
    private sealed record Fixture(Identity Root, Identity Issuer, Identity Leaf)
    {
        public X509Certificate[] Certificates => [Leaf.Certificate, Issuer.Certificate, Root.Certificate];
        public X509Crl Crl(Uri uri, bool revoked = false) => uri == LeafUrl
            ? CreateCrl(Issuer, revoked ? Leaf.Certificate : null)
            : CreateCrl(Root, revoked ? Issuer.Certificate : null);
    }

    public void Dispose() => Directory.Delete(directory, true);
}
