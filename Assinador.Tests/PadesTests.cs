// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Assinador.Core.Pdf;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Signatures;
using BcCertificate = Org.BouncyCastle.X509.X509Certificate;
using Path = System.IO.Path;

namespace Assinador.Tests;

public sealed class PadesTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("assinador-tests-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly byte[] Seal = Convert.FromHexString(
        "89504E470D0A1A0A0000000D4948445200000001000000010804000000B51C0C020000000B4944415478DA6364F80F00010501012718E3660000000049454E44AE426082");

    [Fact]
    public void SignsRsaAndEcAndPreservesTheOriginalRevision()
    {
        var original = CreatePdf();
        var first = Path.Combine(directory, "rsa.pdf");
        var second = Path.Combine(directory, "ec.pdf");
        var originalBytes = File.ReadAllBytes(original);
        using var rsa = RSA.Create(2048);
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var (rsaKey, rsaCertificate) = Identity(rsa);
        var (ecKey, ecCertificate) = Identity(ec);
        var position = new SignaturePlacement(1, .2f, .3f, .4f, .12f);
        var signer = new PadesSigner();
        var firstName = signer.Sign(original, first, rsaKey, [rsaCertificate], Seal, position, DateTimeOffset.Now, "", "", Token);
        var secondName = signer.Sign(first, second, ecKey, [ecCertificate], Seal, position.Move(.2f, .6f),
            DateTimeOffset.Now, "Revisão", "Brasil", Token);

        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.True(File.ReadAllBytes(first).AsSpan().StartsWith(originalBytes));
        Assert.True(File.ReadAllBytes(second).AsSpan().StartsWith(File.ReadAllBytes(first)));
        using var pdf = new PdfDocument(new PdfReader(second));
        var signatures = new SignatureUtil(pdf);
        Assert.Equal(new[] { firstName, secondName }, signatures.GetSignatureNames());
        foreach (var name in signatures.GetSignatureNames())
        {
            Assert.True(signatures.ReadSignatureData(name).VerifySignatureIntegrityAndAuthenticity());
            Assert.Equal(PdfName.ETSI_CAdES_DETACHED, signatures.GetSignatureDictionary(name).GetAsName(PdfName.SubFilter));
        }
        Assert.True(signatures.SignatureCoversWholeDocument(secondName));
        var independent = Environment.GetEnvironmentVariable("ASSINADOR_PDFSIG_OUTPUT");
        if (!string.IsNullOrEmpty(independent))
            File.Copy(second, independent, overwrite: true);
    }

    [Theory]
    [InlineData(0, 90, 380, 160, 60)]
    [InlineData(90, 130, 140, 40, 240)]
    [InlineData(180, 170, 200, 160, 60)]
    [InlineData(270, 250, 260, 40, 240)]
    public void VisibleFieldUsesTheRotatedCropBox(int rotation, float x, float y, float width, float height)
    {
        var input = CreatePdf(rotation);
        var target = Path.Combine(directory, "signed.pdf");
        using var rsa = RSA.Create(2048);
        var (key, certificate) = Identity(rsa);
        var p = new SignaturePlacement(1, .2f, .3f, .4f, .1f);
        new PadesSigner().Sign(input, target, key, [certificate], Seal, p, DateTimeOffset.Now, "", "", Token);
        using var signed = new PdfDocument(new PdfReader(target));
        var widget = Assert.Single(signed.GetPage(1).GetAnnotations());
        var rect = widget.GetRectangle().ToRectangle();
        Assert.Equal(x, rect.GetX(), .001f);
        Assert.Equal(y, rect.GetY(), .001f);
        Assert.Equal(width, rect.GetWidth(), .001f);
        Assert.Equal(height, rect.GetHeight(), .001f);
        var appearance = widget.GetAppearanceDictionary().GetAsStream(PdfName.N);
        Assert.NotNull(appearance);
        var bounds = appearance.GetAsArray(PdfName.BBox).ToRectangle();
        Assert.Equal(0, bounds.GetX(), .001f);
        Assert.Equal(0, bounds.GetY(), .001f);
        Assert.Equal(width, bounds.GetWidth(), .001f);
        Assert.Equal(height, bounds.GetHeight(), .001f);
        var frame = appearance.GetAsDictionary(PdfName.Resources).GetAsDictionary(PdfName.XObject)
            .GetAsStream(new PdfName("FRM"));
        Assert.NotNull(frame);
        var layers = frame.GetAsDictionary(PdfName.Resources).GetAsDictionary(PdfName.XObject);
        Assert.Equal(PdfName.Form, layers.GetAsStream(new PdfName("n0")).GetAsName(PdfName.Subtype));
        var sealLayer = layers.GetAsStream(new PdfName("n2"));
        Assert.Equal(PdfName.Form, sealLayer.GetAsName(PdfName.Subtype));
        var images = sealLayer.GetAsDictionary(PdfName.Resources).GetAsDictionary(PdfName.XObject);
        var image = Assert.Single(images.KeySet());
        Assert.Equal(PdfName.Image, images.GetAsStream(image).GetAsName(PdfName.Subtype));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsDocumentOrFieldLocks(bool fieldLock)
    {
        var input = CreatePdf(lockType: fieldLock ? PdfName.FieldMDP : PdfName.DocMDP);
        var target = Path.Combine(directory, "signed.pdf");
        using var rsa = RSA.Create(2048);
        var (key, certificate) = Identity(rsa);
        Assert.Throws<InvalidDataException>(() => new PadesSigner().Sign(input, target, key, [certificate], Seal,
            SignaturePlacement.Default(1, 1), DateTimeOffset.Now, "", "", Token));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void DeletesOnlyOutputItCreatedWhenSigningFails()
    {
        var input = CreatePdf();
        var previous = File.ReadAllBytes(input);
        var target = Path.Combine(directory, "signed.pdf");
        var signer = new PadesSigner();
        using var rsa = RSA.Create(2048);
        var (key, certificate) = Identity(rsa);
        var placement = SignaturePlacement.Default(1, 1);
        Assert.ThrowsAny<Exception>(() => signer.Sign(input, target, new ExternalKey("RSA", _ => throw new IOException()),
            [certificate], Seal, placement, DateTimeOffset.Now, "", "", Token));
        Assert.False(File.Exists(target));
        File.WriteAllText(target, "existente");
        Assert.Throws<IOException>(() => signer.Sign(input, target, key, [certificate], Seal, placement, DateTimeOffset.Now, "", "", Token));
        Assert.Equal("existente", File.ReadAllText(target));
        Assert.Equal(previous, File.ReadAllBytes(input));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => signer.Sign(input, target, key, [certificate], Seal, placement,
            DateTimeOffset.Now, "", "", cancel.Token));
    }

    [Fact]
    public void DiscardsCompletedWorkingCopyIfCancelledDuringSigning()
    {
        var input = CreatePdf();
        var target = Path.Combine(directory, "signed.pdf");
        using var rsa = RSA.Create(2048);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var (key, certificate) = Identity(rsa);
        var cancelAfterSigning = new ExternalKey("RSA", message =>
        {
            var signature = key.Sign(message);
            cancellation.Cancel();
            return signature;
        });
        Assert.Throws<OperationCanceledException>(() => new PadesSigner().Sign(input, target, cancelAfterSigning,
            [certificate], Seal, SignaturePlacement.Default(1, 1), DateTimeOffset.Now, "", "", cancellation.Token));
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(input));
    }

    [Fact]
    public void RejectsInvalidAndEncryptedPdfsAndOutOfBoundsPlacement()
    {
        var invalid = Path.Combine(directory, "invalid.pdf");
        File.WriteAllText(invalid, "dados inválidos");
        Assert.ThrowsAny<Exception>(() => PadesSigner.PageCount(invalid));
        var input = Path.Combine(directory, "protected.pdf");
        using (var pdf = new PdfDocument(new PdfWriter(input, new WriterProperties().SetStandardEncryption(
            "teste"u8.ToArray(), "proprietário"u8.ToArray(), 0, EncryptionConstants.ENCRYPTION_AES_128))))
            pdf.AddNewPage();
        Assert.Throws<InvalidDataException>(() => PadesSigner.PageCount(input));
        Assert.Throws<ArgumentException>(() => new SignaturePlacement(1, .9f, 0, .2f, .1f));
    }

    private string CreatePdf(int rotation = 0, PdfName? lockType = null)
    {
        var path = Path.Combine(directory, Guid.NewGuid() + ".pdf");
        using var pdf = new PdfDocument(new PdfWriter(path));
        pdf.AddNewPage(new PageSize(500, 800)).SetCropBox(new Rectangle(10, 20, 400, 600)).SetRotation(rotation);
        if (lockType == PdfName.DocMDP)
        {
            var perms = new PdfDictionary();
            perms.Put(PdfName.DocMDP, new PdfDictionary());
            pdf.GetCatalog().Put(PdfName.Perms, perms);
        }
        if (lockType == PdfName.FieldMDP)
        {
            var method = new PdfDictionary();
            method.Put(PdfName.TransformMethod, PdfName.FieldMDP);
            var signature = new PdfDictionary();
            signature.Put(PdfName.ByteRange, new PdfArray(new[] { 0, 1, 2, 3 }));
            signature.Put(PdfName.Contents, new PdfString("00"));
            signature.Put(PdfName.Reference, new PdfArray(method));
            var field = new PdfDictionary();
            field.Put(PdfName.FT, PdfName.Sig);
            field.Put(PdfName.T, new PdfString("Campo bloqueado"));
            field.Put(PdfName.V, signature);
            var form = new PdfDictionary();
            form.Put(PdfName.Fields, new PdfArray(field.MakeIndirect(pdf)));
            pdf.GetCatalog().Put(PdfName.AcroForm, form);
        }
        return path;
    }

    private static (ExternalKey Key, BcCertificate Certificate) Identity(AsymmetricAlgorithm key)
    {
        var dn = new X500DistinguishedName("CN=Certificado de teste");
        var request = key switch
        {
            RSA rsa => new CertificateRequest(dn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            ECDsa ec => new CertificateRequest(dn, ec, HashAlgorithmName.SHA256),
            _ => throw new ArgumentException(nameof(key))
        };
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return (key switch
        {
            RSA rsa => new ExternalKey("RSA", data => rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)),
            ECDsa ec => new ExternalKey("ECDSA", data => ec.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)),
            _ => throw new ArgumentException(nameof(key))
        }, new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(cert.RawData));
    }

    public void Dispose() => Directory.Delete(directory, true);

    private sealed class ExternalKey(string algorithm, Func<byte[], byte[]> sign) : IExternalSignature
    {
        public string GetDigestAlgorithmName() => "SHA-256";
        public string GetSignatureAlgorithmName() => algorithm;
        public ISignatureMechanismParams? GetSignatureMechanismParameters() => null;
        public byte[] Sign(byte[] message) => sign(message);
    }
}
