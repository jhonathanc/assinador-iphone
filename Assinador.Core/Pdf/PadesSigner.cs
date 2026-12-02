// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Certificates;
using iText.Bouncycastle;
using iText.Bouncycastle.X509;
using iText.Bouncycastleconnector;
using iText.Commons.Bouncycastle.Cert;
using iText.Forms;
using iText.IO.Image;
using iText.Kernel.Exceptions;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas;
using iText.Kernel.Pdf.Xobject;
using iText.Signatures;
using Org.BouncyCastle.X509;
using Path = System.IO.Path;

namespace Assinador.Core.Pdf;

public sealed class PadesSigner
{
    public const long MaximumPdfBytes = 40L * 1024 * 1024;

    static PadesSigner() => BouncyCastleFactoryCreator.SetFactory(new BouncyCastleFactory());

    public static int PageCount(string path)
    {
        CheckSize(path);
        using var document = Open(path);
        var count = document.GetNumberOfPages();
        if (count < 1)
            throw new InvalidDataException("O PDF não contém páginas.");
        return count;
    }

    public string Sign(string source, string target, IExternalSignature key, IReadOnlyList<X509Certificate> chain,
        byte[] seal, SignaturePlacement placement, DateTimeOffset date, string reason, string location,
        CancellationToken cancellationToken = default)
    {
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O destino deve ser diferente do PDF original.");
        CheckSize(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (chain.Count == 0)
            throw new InvalidDataException("O certificado não possui cadeia de certificação.");
        CertificateRules.ValidateHolder(chain[0], date);
        foreach (var certificate in chain)
            certificate.CheckValidity(date.UtcDateTime);

        using var input = Open(source);
        var inputSignatures = new SignatureUtil(input);
        var previous = inputSignatures.GetSignatureNames();
        if (input.GetCatalog().GetPdfObject().GetAsDictionary(PdfName.Perms)?.ContainsKey(PdfName.DocMDP) == true)
            throw new InvalidDataException("Este PDF é certificado e possui restrições. Use um PDF que permita uma nova assinatura.");
        if (previous.Any(name => HasFieldLock(inputSignatures.GetSignatureDictionary(name))))
            throw new InvalidDataException("O PDF possui bloqueios de campos assinados e não pode ser alterado por este aplicativo.");
        if (placement.Page < 1 || placement.Page > input.GetNumberOfPages())
            throw new InvalidDataException("Página inexistente.");

        var page = input.GetPage(placement.Page);
        var crop = page.GetCropBox();
        var media = page.GetMediaBox();
        var left = Math.Max(crop.GetLeft(), media.GetLeft());
        var bottom = Math.Max(crop.GetBottom(), media.GetBottom());
        var right = Math.Min(crop.GetRight(), media.GetRight());
        var top = Math.Min(crop.GetTop(), media.GetTop());
        if (right <= left || top <= bottom)
            throw new InvalidDataException("A página não tem uma área visível válida.");
        var visible = new Rectangle(left, bottom, right - left, top - bottom);
        var rotation = (page.GetRotation() % 360 + 360) % 360;
        var image = ImageDataFactory.Create(seal);

        var name = $"Ass-{Guid.NewGuid():D}";
        var properties = new SignerProperties()
            .SetFieldName(name)
            .SetClaimedSignDate(date.LocalDateTime)
            .SetReason(string.IsNullOrWhiteSpace(reason) ? "Assinatura digital" : reason)
            .SetLocation(location)
            .SetCertificationLevel(AccessPermissions.UNSPECIFIED)
            .SetPageNumber(placement.Page)
            .SetPageRect(placement.ToPdfRectangle(visible, rotation));
        var owned = false;
        try
        {
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                using var reader = new PdfFileReader(source);
                var signer = new PdfSigner(reader, output, new StampingProperties().UseAppendMode())
                    .SetSignerProperties(properties);
                signer.SetSignatureEvent(new SealAppearance(signer.GetDocument(), name, image, rotation));
                // Same detached signing call as PdfPadesSigner.SignWithBaselineBProfile.
                signer.SignDetached(new BouncyCastleDigest(), key,
                    chain.Select(x => (IX509Certificate)new X509CertificateBC(x)).ToArray(),
                    null, null, null, 0, PdfSigner.CryptoStandard.CADES);
            }
            cancellationToken.ThrowIfCancellationRequested();
            using var signed = Open(target);
            var signatures = new SignatureUtil(signed);
            if (signatures.GetSignatureNames().Count != previous.Count + 1 ||
                !previous.All(signatures.GetSignatureNames().Contains) ||
                !signatures.SignatureCoversWholeDocument(name) ||
                !PdfName.ETSI_CAdES_DETACHED.Equals(signatures.GetSignatureDictionary(name).GetAsName(PdfName.SubFilter)) ||
                !signatures.ReadSignatureData(name).VerifySignatureIntegrityAndAuthenticity())
                throw new InvalidDataException("A verificação criptográfica do PDF assinado falhou.");
            cancellationToken.ThrowIfCancellationRequested();
            return name;
        }
        catch
        {
            if (owned)
                File.Delete(target);
            throw;
        }
    }

    private static void CheckSize(string path)
    {
        if (new FileInfo(path).Length > MaximumPdfBytes)
            throw new InvalidDataException("O PDF excede o limite de 40 MB.");
    }

    private static PdfDocument Open(string path)
    {
        var reader = new PdfFileReader(path);
        try
        {
            var document = new PdfDocument(reader);
            if (!reader.IsEncrypted())
                return document;
            document.Close();
            throw new InvalidDataException("PDFs protegidos por senha ou criptografia não são atendidos.");
        }
        catch (BadPasswordException)
        {
            reader.Close();
            throw new InvalidDataException("PDFs protegidos por senha ou criptografia não são atendidos.");
        }
        catch
        {
            reader.Close();
            throw;
        }
    }

    private static bool HasFieldLock(PdfDictionary signature)
    {
        var references = signature.GetAsArray(PdfName.Reference);
        if (references is null)
            return false;
        for (var i = 0; i < references.Size(); i++)
        {
            if (PdfName.FieldMDP.Equals(references.GetAsDictionary(i)?.GetAsName(PdfName.TransformMethod)))
                return true;
        }
        return false;
    }

    private sealed class SealAppearance(PdfDocument document, string name, ImageData image, int rotation)
        : PdfSigner.ISignatureEvent
    {
        public void GetSignatureDictionary(PdfSignature signature)
        {
            var widget = PdfAcroForm.GetAcroForm(document, false).GetField(name).GetWidgets().Single();
            var rectangle = widget.GetRectangle().ToRectangle();
            var width = rectangle.GetWidth();
            var height = rectangle.GetHeight();
            var bounds = new Rectangle(width, height);
            var sealLayer = new PdfFormXObject(bounds);
            var canvas = new PdfCanvas(sealLayer, document);

            // Keep the appearance BBox in the widget's coordinates and counter
            // the page rotation inside the form before the revision is signed.
            switch (rotation)
            {
                case 90: canvas.ConcatMatrix(0, 1, -1, 0, width, 0); break;
                case 180: canvas.ConcatMatrix(-1, 0, 0, -1, width, height); break;
                case 270: canvas.ConcatMatrix(0, -1, 1, 0, 0, height); break;
            }
            var rotated = rotation % 180 != 0;
            var visualWidth = rotated ? height : width;
            var visualHeight = rotated ? width : height;
            var scale = Math.Min(visualWidth / image.GetWidth(), visualHeight / image.GetHeight());
            var imageWidth = image.GetWidth() * scale;
            var imageHeight = image.GetHeight() * scale;
            canvas.AddImageWithTransformationMatrix(image, imageWidth, 0, 0, imageHeight,
                (visualWidth - imageWidth) / 2, (visualHeight - imageHeight) / 2, false);

            // Acrobat expects the signature graphic in a layered appearance.
            var background = new PdfFormXObject(bounds);
            new PdfCanvas(background, document).WriteLiteral("% DSBlank\n");
            var frame = new PdfFormXObject(bounds);
            var frameCanvas = new PdfCanvas(frame, document);
            DrawLayer(frameCanvas, new PdfName("n0"), background);
            DrawLayer(frameCanvas, new PdfName("n2"), sealLayer);
            var appearance = new PdfFormXObject(bounds);
            DrawLayer(new PdfCanvas(appearance, document), new PdfName("FRM"), frame);

            widget.SetNormalAppearance(appearance.GetPdfObject());
            widget.SetModified();
        }

        private static void DrawLayer(PdfCanvas canvas, PdfName name, PdfFormXObject layer)
        {
            canvas.GetResources().AddForm(layer, name);
            canvas.SaveState().WriteLiteral($"{name} Do\n").RestoreState();
        }
    }
}
