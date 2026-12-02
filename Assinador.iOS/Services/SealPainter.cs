// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using Assinador.Core.Certificates;
using Assinador.Core.Trust;
using CoreGraphics;
using Foundation;
using UIKit;
using System.Runtime.InteropServices;

namespace Assinador.iOS.Services;

public sealed class SealPainter
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");

    public UIImage Placeholder() => Render(
        new("SIGNATÁRIO DO CERTIFICADO", "CPF/CNPJ conforme certificado"), DateTimeOffset.Now, null);

    public UIImage Render(CertificateIdentity identity, DateTimeOffset date, Qualification? qualification)
    {
        using var format = UIGraphicsImageRendererFormat.DefaultFormat;
        format.Scale = 1;
        format.Opaque = true;
        using var renderer = new UIGraphicsImageRenderer(new CGSize(1800, 460), format);
        return renderer.CreateImage(output =>
        {
            var context = output.CGContext;
            context.SetFillColor(1, 1, 1, 1);
            context.FillRect(new CGRect(0, 0, 1800, 460));

            using var gray = UIColor.FromRGB(137, 148, 160);
            using var blue = UIColor.FromRGB(0, 72, 145);
            using var darkBlue = UIColor.FromRGB(0, 53, 115);
            gray.SetStroke();
            using (var frame = UIBezierPath.FromRoundedRect(new CGRect(3, 3, 1794, 454), 32))
            {
                frame.LineWidth = 3;
                frame.Stroke();
            }
            context.SetLineWidth(3);
            context.MoveTo(565, 65);
            context.AddLineToPoint(565, 398);
            context.StrokePath();

            blue.SetStroke();
            using (var shackle = UIBezierPath.FromRoundedRect(new CGRect(72, 150, 64, 86), 32))
            {
                shackle.LineWidth = 13;
                shackle.Stroke();
            }
            using (var body = UIBezierPath.FromRoundedRect(new CGRect(48, 198, 112, 94), 17))
            using (var space = CGColorSpace.CreateDeviceRGB())
            using (var gradient = new CGGradient(space, [blue.CGColor, darkBlue.CGColor]))
            {
                context.SaveState();
                body.AddClip();
                context.DrawLinearGradient(gradient, new CGPoint(0, 195), new CGPoint(0, 295), 0);
                context.RestoreState();
            }
            UIColor.White.SetStroke();
            using (var checkmark = new UIBezierPath())
            {
                checkmark.LineWidth = 14;
                checkmark.LineJoinStyle = CGLineJoin.Round;
                checkmark.MoveTo(new CGPoint(74, 242));
                checkmark.AddLineTo(new CGPoint(94, 261));
                checkmark.AddLineTo(new CGPoint(139, 219));
                checkmark.Stroke();
            }

            DrawText("assinatura", 177, 205, 76, true, blue);
            DrawText("digital", 177, 280, 76, true, blue);
            using var green = UIColor.FromRGB(29, 160, 58);
            using var yellow = UIColor.FromRGB(255, 210, 0);
            using var lightBlue = UIColor.FromRGB(0, 115, 255);
            var colors = new[] { green, yellow, lightBlue };
            for (var i = 0; i < colors.Length; i++)
            {
                colors[i].SetFill();
                var x = 178 + i * 113;
                using var band = new UIBezierPath();
                band.MoveTo(new CGPoint(x + 25, 319));
                band.AddLineTo(new CGPoint(x + 138, 319));
                band.AddLineTo(new CGPoint(x + 113, 354));
                band.AddLineTo(new CGPoint(x, 354));
                band.ClosePath();
                band.Fill();
            }

            var showLink = qualification?.ShowValidatorLink == true;
            var first = showLink ? 111 : 145;
            DrawText(identity.Name.ToUpper(Culture), 615, first, 58, true, UIColor.Black, 1125);
            DrawText(identity.Document, 615, first + 68, 46, false, UIColor.Black, 1125);
            var time = date.ToString("dd/MM/yyyy HH:mm:ss", Culture);
            var offset = date.ToString("zzz", Culture).Replace(":", "");
            DrawText(qualification is null ? "Data: definida ao assinar" : $"Data: {time} {offset}",
                615, first + 136, 46, false, UIColor.Black, 1125);
            if (showLink)
                DrawText("Verifique em https://validar.iti.gov.br", 615, first + 204, 46, false, UIColor.Black, 1125);
            DrawText(qualification?.SealText ?? "Certificado escolhido ao assinar", 615, first + (showLink ? 272 : 204),
                46, false, UIColor.Black, 1125);
        });
    }

    private static void DrawText(string value, NFloat x, NFloat baseline, NFloat size, bool bold, UIColor color,
        NFloat width = default)
    {
        using var text = new NSString(value);
        using var font = (bold ? UIFont.BoldSystemFontOfSize(size) : UIFont.SystemFontOfSize(size))
            ?? throw new InvalidDataException("Não foi possível carregar a fonte do selo.");
        var attrs = new UIStringAttributes { Font = font, ForegroundColor = color };
        var measured = text.GetSizeUsingAttributes(attrs).Width;
        if (width > 0 && measured > width)
        {
            using var fitted = (bold ? UIFont.BoldSystemFontOfSize(size * width / measured) :
                UIFont.SystemFontOfSize(size * width / measured))
                ?? throw new InvalidDataException("Não foi possível ajustar a fonte do selo.");
            attrs.Font = fitted;
            text.DrawString(new CGPoint(x, baseline - fitted.Ascender), attrs);
        }
        else
            text.DrawString(new CGPoint(x, baseline - font.Ascender), attrs);
    }
}
