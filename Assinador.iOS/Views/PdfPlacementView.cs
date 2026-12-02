// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Pdf;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Handlers;
using UIKit;

namespace Assinador.iOS.Views;

public sealed class PdfPlacementView : View
{
    public static readonly BindableProperty PdfImageProperty = BindableProperty.Create(nameof(PdfImage), typeof(UIImage), typeof(PdfPlacementView));
    public static readonly BindableProperty SealImageProperty = BindableProperty.Create(nameof(SealImage), typeof(UIImage), typeof(PdfPlacementView));
    public static readonly BindableProperty PlacementProperty = BindableProperty.Create(nameof(Placement), typeof(SignaturePlacement?), typeof(PdfPlacementView));

    public UIImage? PdfImage { get => (UIImage?)GetValue(PdfImageProperty); set => SetValue(PdfImageProperty, value); }
    public UIImage? SealImage { get => (UIImage?)GetValue(SealImageProperty); set => SetValue(SealImageProperty, value); }
    public SignaturePlacement? Placement { get => (SignaturePlacement?)GetValue(PlacementProperty); set => SetValue(PlacementProperty, value); }

    public event Action<SignaturePlacement>? Moved;
    internal void Move(SignaturePlacement position) => Moved?.Invoke(position);
}

public sealed class PdfPlacementHandler() : ViewHandler<PdfPlacementView, PdfCanvas>(Mapping)
{
    private static readonly IPropertyMapper<PdfPlacementView, PdfPlacementHandler> Mapping =
        new PropertyMapper<PdfPlacementView, PdfPlacementHandler>(ViewHandler.ViewMapper)
        {
            [nameof(PdfPlacementView.PdfImage)] = Redraw,
            [nameof(PdfPlacementView.SealImage)] = Redraw,
            [nameof(PdfPlacementView.Placement)] = Redraw,
            [nameof(PdfPlacementView.IsEnabled)] = Redraw
        };

    protected override PdfCanvas CreatePlatformView() => new();

    private static void Redraw(PdfPlacementHandler handler, PdfPlacementView view)
    {
        handler.PlatformView.Editor = view;
        handler.PlatformView.UserInteractionEnabled = view.IsEnabled;
        handler.PlatformView.SetNeedsDisplay();
    }

    protected override void DisconnectHandler(PdfCanvas platformView)
    {
        platformView.Editor = null;
        base.DisconnectHandler(platformView);
    }
}

public sealed class PdfCanvas : UIView
{
    private CGPoint? dragOffset;
    internal PdfPlacementView? Editor { get; set; }

    public PdfCanvas()
    {
        ContentMode = UIViewContentMode.Redraw;
        BackgroundColor = UIColor.FromRGB(226, 232, 240);
        IsAccessibilityElement = true;
        AccessibilityLabel = "Prévia do PDF. Toque ou arraste o selo para escolher o local da assinatura.";
    }

    public override void Draw(CGRect rect)
    {
        if (Editor?.PdfImage is not { } pdf || !TryPageBounds(out var page))
            return;
        pdf.Draw(page);
        if (Editor.Placement is not { } position)
            return;
        var frame = SealBounds(page, position);
        Editor.SealImage?.Draw(frame);
        using var color = UIColor.FromRGB(0, 102, 210);
        using var line = UIBezierPath.FromRect(frame);
        color.SetStroke();
        line.LineWidth = 2;
        line.Stroke();
    }

    public override void TouchesBegan(NSSet touches, UIEvent? evt)
    {
        var touch = (touches.AnyObject as UITouch)?.LocationInView(this);
        if (Editor is not { IsEnabled: true, Placement: { } position } || touch is not { } point ||
            !TryPageBounds(out var page) || !page.Contains(point))
            return;
        var seal = SealBounds(page, position);
        dragOffset = seal.Contains(point)
            ? new CGPoint(point.X - seal.X, point.Y - seal.Y)
            : new CGPoint(seal.Width / 2, seal.Height / 2);
        Move(point);
    }

    public override void TouchesMoved(NSSet touches, UIEvent? evt)
    {
        if (touches.AnyObject is UITouch touch)
            Move(touch.LocationInView(this));
    }

    public override void TouchesEnded(NSSet touches, UIEvent? evt) => dragOffset = null;
    public override void TouchesCancelled(NSSet touches, UIEvent? evt) => dragOffset = null;

    private void Move(CGPoint point)
    {
        if (dragOffset is not { } offset || Editor is not { IsEnabled: true, Placement: { } position } ||
            !TryPageBounds(out var page))
            return;
        Editor.Move(position.Move((float)((point.X - offset.X - page.X) / page.Width),
            (float)((point.Y - offset.Y - page.Y) / page.Height)));
    }

    private bool TryPageBounds(out CGRect page)
    {
        page = CGRect.Empty;
        if (Editor?.PdfImage is not { } image || Bounds.Width <= 24 || Bounds.Height <= 24)
            return false;
        var scale = Math.Min((double)((Bounds.Width - 24) / image.Size.Width), (double)((Bounds.Height - 24) / image.Size.Height));
        var w = image.Size.Width * scale;
        var h = image.Size.Height * scale;
        page = new CGRect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
        return true;
    }

    private static CGRect SealBounds(CGRect page, SignaturePlacement p) =>
        new(page.X + p.Left * page.Width, page.Y + p.Top * page.Height, p.Width * page.Width, p.Height * page.Height);
}
