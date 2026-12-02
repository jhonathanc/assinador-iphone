// SPDX-License-Identifier: AGPL-3.0-only
using iText.Kernel.Geom;

namespace Assinador.Core.Pdf;

public readonly record struct SignaturePlacement
{
    public int Page { get; }
    public float Left { get; }
    public float Top { get; }
    public float Width { get; }
    public float Height { get; }

    public SignaturePlacement(int page, float left, float top, float width, float height)
    {
        if (page < 1 || !float.IsFinite(left) || !float.IsFinite(top) ||
            !float.IsFinite(width) || !float.IsFinite(height) || left < 0 || top < 0 ||
            width is <= 0 or > 1 || height is <= 0 or > 1 || left + width > 1.00001f || top + height > 1.00001f)
            throw new ArgumentException("Posição do selo fora da área visível da página.");
        (Page, Left, Top, Width, Height) = (page, left, top, width, height);
    }

    public SignaturePlacement Move(float left, float top) =>
        new(Page, Math.Clamp(left, 0, 1 - Width), Math.Clamp(top, 0, 1 - Height), Width, Height);

    public SignaturePlacement Resize(float fraction, float pageRatio, float maximumHeight = .95f)
    {
        var width = Math.Clamp(fraction, .2f, .95f);
        var height = width * pageRatio * 460 / 1800;
        var factor = Math.Min(1, maximumHeight / height);
        width *= factor;
        height *= factor;
        return new(Page, Math.Min(Left, 1 - width), Math.Min(Top, 1 - height), width, height);
    }

    public static SignaturePlacement Default(int page, float pageRatio) =>
        new SignaturePlacement(page, .05f, 0, .7f, .1f).Resize(.7f, pageRatio, .9f)
            .AtBottom();

    private SignaturePlacement AtBottom() => Move(Left, 1 - Height - .05f);

    public Rectangle ToPdfRectangle(Rectangle crop, int rotation)
    {
        var right = Left + Width;
        var bottom = Top + Height;
        var (x, y, w, h) = (((rotation % 360) + 360) % 360) switch
        {
            0 => (Left, 1 - bottom, Width, Height),
            90 => (Top, Left, Height, Width),
            180 => (1 - right, Top, Width, Height),
            270 => (1 - bottom, 1 - right, Height, Width),
            _ => throw new InvalidDataException("Rotação de página não suportada.")
        };
        return new(crop.GetX() + x * crop.GetWidth(), crop.GetY() + y * crop.GetHeight(),
            w * crop.GetWidth(), h * crop.GetHeight());
    }
}
