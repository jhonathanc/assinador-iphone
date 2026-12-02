// SPDX-License-Identifier: AGPL-3.0-only
using CoreGraphics;
using Foundation;
using Assinador.Core.Pdf;
using iText.Forms;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Annot;
using UIKit;
using ApplePdfDocument = PdfKit.PdfDocument;
using ITextPdfDocument = iText.Kernel.Pdf.PdfDocument;
using PdfDisplayBox = PdfKit.PdfDisplayBox;

namespace Assinador.iOS.Services;

public sealed record RenderedPage(UIImage Image, float AspectRatio);

public sealed class PdfPreviewRenderer
{
    public RenderedPage Render(string path, int pageNumber)
    {
        using var url = NSUrl.FromFilename(path);
        using var document = new ApplePdfDocument(url);
        if (document.IsLocked || pageNumber < 1 || pageNumber > document.PageCount)
            throw new InvalidDataException("Não foi possível visualizar a página do PDF.");
        using var page = document.GetPage(pageNumber - 1)
            ?? throw new InvalidDataException("Não foi possível visualizar a página do PDF.");
        var crop = page.GetBoundsForBox(PdfDisplayBox.Crop);
        var media = page.GetBoundsForBox(PdfDisplayBox.Media);
        crop = CGRect.Intersect(crop, media);
        var rotation = (int)((page.Rotation % 360 + 360) % 360);
        var rotated = rotation % 180 != 0;
        var w = rotated ? crop.Height : crop.Width;
        var h = rotated ? crop.Width : crop.Height;
        if (!double.IsFinite((double)w) || !double.IsFinite((double)h) || w <= 0 || h <= 0)
            throw new InvalidDataException("A página não tem uma área visível válida.");
        var scale = 1600.0 / Math.Max((double)w, (double)h);
        var size = new CGSize(Math.Max(1, (double)w * scale), Math.Max(1, (double)h * scale));

        page.DisplaysAnnotations = true;
        var image = rotation == 0 ? null : RenderRotatedForm(path, pageNumber, size);
        return new(image ?? page.GetThumbnail(size, PdfDisplayBox.Crop), (float)(w / h));
    }

    private static UIImage? RenderRotatedForm(string path, int pageNumber, CGSize size)
    {
        using var source = new ITextPdfDocument(new PdfFileReader(path));
        var hasAppearance = source.GetPage(pageNumber).GetAnnotations().Any(annotation =>
            PdfName.Widget.Equals(annotation.GetSubtype()) && HasVisibleAppearance(annotation));
        if (!hasAppearance)
            return null;

        // PDFKit can skip widget appearances on rotated pages. Draw the
        // appearances in an isolated, one-page copy used only for this raster.
        using var buffer = new MemoryStream();
        using (var preview = new ITextPdfDocument(new PdfWriter(buffer)))
        {
            source.CopyPagesTo(pageNumber, pageNumber, preview, new PdfPageFormCopier());
            var form = PdfAcroForm.GetAcroForm(preview, false);
            if (form is null)
                return null;
            var signatures = form.GetAllFormFields()
                .Where(field => PdfName.Sig.Equals(field.Value.GetFormType()) &&
                    field.Value.GetWidgets() is { Count: 1 } widgets && HasVisibleAppearance(widgets[0]))
                .Select(field => field.Key)
                .ToArray();
            if (signatures.Length == 0)
                return null;
            form.SetGenerateAppearance(false);
            foreach (var field in signatures)
                form.PartialFormFlattening(field);
            form.FlattenFields();
        }
        using var data = NSData.FromArray(buffer.ToArray());
        using var document = new ApplePdfDocument(data);
        using var page = document.GetPage(0);
        if (page is null)
            return null;
        page.DisplaysAnnotations = true;
        return page.GetThumbnail(size, PdfDisplayBox.Crop);
    }

    private static bool HasVisibleAppearance(PdfAnnotation annotation)
    {
        const int hidden = PdfAnnotation.HIDDEN | PdfAnnotation.INVISIBLE | PdfAnnotation.NO_VIEW;
        return (annotation.GetFlags() & hidden) == 0 &&
            annotation.GetAppearanceDictionary()?.ContainsKey(PdfName.N) == true;
    }
}
