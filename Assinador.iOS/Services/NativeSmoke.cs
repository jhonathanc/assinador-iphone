// SPDX-License-Identifier: AGPL-3.0-only
#if NATIVE_SMOKE_TEST
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Assinador.Core.Pdf;
using CoreGraphics;
using Foundation;
using iText.Kernel.Colors;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using UIKit;
using Path = System.IO.Path;

namespace Assinador.iOS.Services;

/// <summary>Synthetic fixtures, built only with NativeSmokeTest=true.</summary>
internal static class NativeSmoke
{
    private static int started;
    private const string Secret = "senha-sintetica-de-teste";
    private static readonly string Folder = Path.Combine(FileSystem.CacheDirectory, "assinador-smoke");

    public static async void RunIfRequested()
    {
        if (NSBundle.MainBundle.BundleIdentifier != "com.jhonju.assinador.smoke")
            return;
        var phase = Environment.GetEnvironmentVariable("ASSINADOR_SMOKE_PHASE");
        if (phase is not ("import" or "restart") || Interlocked.Exchange(ref started, 1) != 0)
            return;
        var import = phase == "import";
        var verdict = Path.Combine(Folder, $"{phase}.txt");
        var stage = "início";
        Console.WriteLine($"Assinador smoke: fase {phase}");
        try
        {
            Directory.CreateDirectory(Folder);
            var store = new AppleCertificateStore();
            void Report(string step)
            {
                stage = step;
                Console.WriteLine($"Assinador smoke: {step}");
            }
            if (import)
            {
                await Task.Run(() => ImportFixtures(store, Report));
            }
            else
            {
                using var image = new SealPainter().Placeholder();
                using var png = image.AsPNG()!;
                var bytes = png.ToArray();
                await Task.Run(() => SignAndDelete(store, bytes, Report));
            }
            File.WriteAllText(verdict, "PASS");
        }
        catch (Exception ex)
        {
            var failure = $"FAIL {stage}: {ex.GetType().Name}: {ex.Message}";
            Console.Error.WriteLine(ex);
            File.WriteAllText(verdict, failure);
        }
    }

    private static void ImportFixtures(AppleCertificateStore store, Action<string> stage)
    {
        stage("preparação");
        Require(store.List().Count == 0);
        var root = NewIdentity("RSA", ca: true, name: "Raiz sintética");
        var issuer = NewIdentity("RSA", ca: true, name: "Emissora sintética", issuer: root);
        var rsa = NewIdentity("RSA", issuer: issuer);
        var ec = NewIdentity("EC");
        stage("corrompido");
        MustFail(() => store.Import([1, 2, 3], Secret));
        stage("sem chave");
        MustFail(() => WithPfx(Pfx([], rsa.Certificate), bytes => store.Import(bytes, Secret)));
        stage("mais de uma identidade");
        MustFail(() => WithPfx(Pfx([rsa, ec]), bytes => store.Import(bytes, Secret)));
        stage("AC");
        MustFail(() => WithPfx(Pfx([NewIdentity("RSA", ca: true)]), bytes => store.Import(bytes, Secret)));
        stage("vencido");
        MustFail(() => WithPfx(Pfx([NewIdentity("RSA", days: -50)]), bytes => store.Import(bytes, Secret)));
        stage("validade futura");
        MustFail(() => WithPfx(Pfx([NewIdentity("RSA", days: 10)]), bytes => store.Import(bytes, Secret)));
        stage("RSA e senha incorreta");
        WithPfx(Pfx([rsa]), bytes =>
        {
            MustFail(() => store.Import(bytes, "incorreta"));
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try
            {
                store.Import(bytes, Secret, cancel.Token);
                throw new InvalidOperationException("Cancelamento não foi observado.");
            }
            catch (OperationCanceledException) { }
            var imported = store.Import(bytes, Secret);
            Require(imported.Algorithm == "RSA" && imported.Chain.Contains(issuer.Certificate));
            MustFail(() => store.Import(bytes, Secret));
        });
        stage("ECDSA");
        WithPfx(Pfx([ec]), bytes => Require(store.Import(bytes, Secret).Algorithm == "ECDSA"));
        Require(store.List().Count == 2);
    }

    private static void SignAndDelete(AppleCertificateStore store, byte[] seal, Action<string> stage)
    {
        stage("recuperação após reiniciar processo");
        var identities = store.List();
        Require(identities.Count == 2 && identities.All(x => x.HasPrivateKey));
        var rsa = identities.Single(x => x.Algorithm == "RSA");
        var ec = identities.Single(x => x.Algorithm == "ECDSA");
        var original = Path.Combine(Folder, "entrada.pdf");
        var first = Path.Combine(Folder, "rsa.pdf");
        var second = Path.Combine(Folder, "coassinado.pdf");
        File.Delete(first);
        File.Delete(second);
        using (var pdf = new PdfDocument(new PdfWriter(original)))
            pdf.AddNewPage(new PageSize(500, 800)).SetCropBox(new Rectangle(15, 25, 450, 700)).SetRotation(90);
        var signer = new PadesSigner();
        var position = new SignaturePlacement(1, .2f, .25f, .6f, .23f);
        stage("leitura estrita do PDF original");
        // This fixture is smaller than the tokenizer's 1 KiB search window.
        var trailer = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(original).AsSpan(1));
        Console.WriteLine($"startxref pesquisado por cultura e por byte: {trailer.LastIndexOf("startxref")} / {trailer.LastIndexOf("startxref", StringComparison.Ordinal)}");
        VerifyPdfStructure(original);
        stage("PAdES RSA");
        using (var key = store.OpenForSmokeTest(rsa))
            signer.Sign(original, first, key, rsa.Chain, seal, position, DateTimeOffset.Now, "", "");
        stage("leitura estrita da revisão RSA");
        VerifyPdfStructure(first);
        stage("coassinatura PAdES ECDSA");
        using (var key = store.OpenForSmokeTest(ec))
            signer.Sign(first, second, key, ec.Chain, seal, position.Move(.2f, .62f), DateTimeOffset.Now, "", "");
        stage("validação das duas assinaturas");
        using (var signed = new PdfDocument(new PdfFileReader(second)))
        {
            var signatures = new iText.Signatures.SignatureUtil(signed);
            Require(signatures.GetSignatureNames().Count == 2);
            Require(signatures.GetSignatureNames().All(x => signatures.ReadSignatureData(x).VerifySignatureIntegrityAndAuthenticity()));
        }
        VerifyVisibleSeal(signer, store, rsa, seal, stage);
        stage("exclusão");
        store.Delete(rsa);
        Require(store.List().Single().Id == ec.Id);
        MustFail(() => store.OpenForSmokeTest(rsa));
        store.Delete(ec);
        Require(store.List().Count == 0);
    }

    private static void VerifyPdfStructure(string path)
    {
        using var reader = new PdfFileReader(path).SetStrictnessLevel(PdfReader.StrictnessLevel.CONSERVATIVE);
        using var document = new PdfDocument(reader);
        Require(!reader.HasFixedXref() && !reader.HasRebuiltXref());
    }

    private static void VerifyVisibleSeal(PadesSigner signer, AppleCertificateStore store, StoredIdentity rsa, byte[] seal,
        Action<string> stage)
    {
        using var key = store.OpenForSmokeTest(rsa);
        var renderer = new PdfPreviewRenderer();
        foreach (var rotation in new[] { 0, 90, 180, 270 })
        {
            stage($"prévia e selo com PDFKit em {rotation}°");
            var source = Path.Combine(Folder, $"rot-{rotation}-orig.pdf");
            var target = Path.Combine(Folder, $"rot-{rotation}-assinado.pdf");
            File.Delete(target);
            var crop = new Rectangle(40, 60, 500, 680);
            var reference = new SignaturePlacement(1, .07f, .82f, .08f, .05f);
            using (var pdf = new PdfDocument(new PdfWriter(source)))
            {
                var original = pdf.AddNewPage(new PageSize(600, 800)).SetCropBox(crop).SetRotation(rotation);
                new PdfCanvas(original).SetFillColor(ColorConstants.RED)
                    .Rectangle(reference.ToPdfRectangle(crop, rotation)).Fill();
            }
            var ratio = rotation % 180 == 0 ? 500f / 680 : 680f / 500;
            var position = new SignaturePlacement(1, .12f, .24f, .7f, .7f * ratio * 460 / 1800);
            signer.Sign(source, target, key, rsa.Chain, seal, position, DateTimeOffset.Now, "", "");
            var signedBytes = File.ReadAllBytes(target);
            using var page = renderer.Render(target, 1).Image;
            Require(signedBytes.AsSpan().SequenceEqual(File.ReadAllBytes(target)));
            var (red, green, blue) = Pixel(page, position.Left + position.Width * .058f,
                position.Top + position.Height * .49f);
            var (pageRed, pageGreen, pageBlue) = Pixel(page,
                reference.Left + reference.Width / 2, reference.Top + reference.Height / 2);
            if (blue <= red + 40 || blue <= green + 20 || pageRed <= pageGreen + 80 || pageRed <= pageBlue + 80)
            {
                using var preview = page.AsPNG();
                using var url = NSUrl.FromFilename(Path.Combine(Folder, $"rot-{rotation}-previa.png"));
                preview?.Save(url, false);
                throw new InvalidOperationException(
                    $"Prévia divergente. Selo RGB({red}, {green}, {blue}), página RGB({pageRed}, {pageGreen}, {pageBlue}).");
            }
        }
    }

    private static (byte Red, byte Green, byte Blue) Pixel(UIImage image, float x, float y)
    {
        using var raster = image.CGImage ?? throw new InvalidOperationException("PDFKit não retornou pixels.");
        using var space = CGColorSpace.CreateDeviceRGB();
        using var pixel = new CGBitmapContext(IntPtr.Zero, 1, 1, 8, 4, space, CGImageAlphaInfo.PremultipliedLast);
        var column = (int)(raster.Width * x);
        var row = (int)(raster.Height * y);
        pixel.TranslateCTM(-column, row - (int)raster.Height + 1);
        pixel.DrawImage(new CGRect(0, 0, raster.Width, raster.Height), raster);
        return (Marshal.ReadByte(pixel.Data), Marshal.ReadByte(pixel.Data, 1), Marshal.ReadByte(pixel.Data, 2));
    }

    private static void WithPfx(byte[] bytes, Action<byte[]> action)
    {
        try { action(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void MustFail(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("O teste esperava a rejeição do certificado.");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("A condição do teste não foi satisfeita.");
    }

    private static byte[] Pfx(Identity[] identities, X509Certificate? certOnly = null)
    {
        var store = new Pkcs12StoreBuilder().SetUseDerEncoding(true).Build();
        foreach (var identity in identities)
            store.SetKeyEntry(identity.Name, new AsymmetricKeyEntry(identity.Key.Private),
                identity.Chain.Select(x => new X509CertificateEntry(x)).ToArray());
        if (certOnly is not null)
            store.SetCertificateEntry("somente-publico", new X509CertificateEntry(certOnly));
        using var output = new MemoryStream();
        var password = Secret.ToCharArray();
        try
        {
            store.Save(output, password, new SecureRandom());
            return output.ToArray();
        }
        finally { Array.Clear(password); }
    }

    private static Identity NewIdentity(string algorithm, bool ca = false, int days = -1, string? name = null,
        Identity? issuer = null)
    {
        var generator = GeneratorUtilities.GetKeyPairGenerator(algorithm);
        var random = new SecureRandom();
        generator.Init(new KeyGenerationParameters(random, algorithm == "RSA" ? 2048 : 256));
        var key = generator.GenerateKeyPair();
        var certificate = new X509V3CertificateGenerator();
        var subject = new X509Name($"CN={name ?? $"Assinador Smoke {algorithm}"}");
        certificate.SetSerialNumber(new BigInteger(1, Guid.NewGuid().ToByteArray()));
        certificate.SetSubjectDN(subject);
        certificate.SetIssuerDN(issuer?.Certificate.SubjectDN ?? subject);
        certificate.SetNotBefore(DateTime.UtcNow.AddDays(days));
        certificate.SetNotAfter(DateTime.UtcNow.AddDays(days + 2));
        certificate.SetPublicKey(key.Public);
        certificate.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(ca));
        certificate.AddExtension(X509Extensions.KeyUsage, true, new KeyUsage(ca ? KeyUsage.KeyCertSign : KeyUsage.DigitalSignature));
        var signature = issuer is not null || algorithm == "RSA" ? "SHA256WITHRSA" : "SHA256WITHECDSA";
        var leaf = certificate.Generate(new Asn1SignatureFactory(signature, issuer?.Key.Private ?? key.Private));
        return new(algorithm, key, leaf, [leaf, .. issuer?.Chain ?? []]);
    }

    private sealed record Identity(string Name, AsymmetricCipherKeyPair Key, X509Certificate Certificate, X509Certificate[] Chain);
}
#endif
