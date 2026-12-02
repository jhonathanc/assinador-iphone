// SPDX-License-Identifier: AGPL-3.0-only
using System.ComponentModel;
using Assinador.Core.Pdf;
using Assinador.Core.Trust;
using Assinador.iOS.Services;
using Foundation;
using UIKit;

namespace Assinador.iOS.ViewModels;

public sealed class EditorViewModel(
    PadesSigner signer, AppleCertificateStore certificates, IcpBrasilTrust trust, PdfPreviewRenderer renderer, SealPainter seals)
    : INotifyPropertyChanged
{
    private readonly string session = NativeDocuments.CreateSession();
    private CancellationTokenSource? active;
    private string? source;
    private RenderedPage? preview;
    private int pageCount;

    public string FileName { get; private set; } = "Nenhum PDF selecionado";
    public string Status { get; private set; } = "Abra um PDF, posicione o selo e toque em Assinar.";
    public string Reason { get; set; } = "";
    public string Location { get; set; } = "";
    public UIImage? PdfImage => preview?.Image;
    public UIImage? SealImage { get; private set; }
    public SignaturePlacement? Placement { get; private set; }
    public Qualification? Qualification { get; private set; }

    public bool Ready => active is null;
    public bool Busy => !Ready;
    public bool CanSign => Ready && source is not null && Placement is not null;
    public bool HasDiagnostics => Ready && Qualification?.Details.Count > 0;
    public bool CanGoBack => CanSign && Placement?.Page > 1;
    public bool CanGoForward => CanSign && Placement?.Page < pageCount;
    public string PageLabel => $"Página {Placement?.Page ?? 0} de {pageCount}";
    public double SealWidth => (Placement?.Width ?? .7) * 100;
    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task RunAsync(string status, Func<CancellationToken, Task> operation, string fallback)
    {
        if (!Ready)
            return;
        var cancellation = new CancellationTokenSource();
        active = cancellation;
        Message(status);
        Changed();
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) { Message("Operação cancelada. O PDF original foi preservado."); }
        catch (RevokedCertificateException ex) { Message(ex.Message); }
        catch (InvalidDataException ex) { Message(ex.Message); }
        catch (Exception) { Message(fallback); }
        finally
        {
            active = null;
            cancellation.Dispose();
            Changed();
        }
    }

    public void Cancel() => active?.Cancel();

    public void Message(string status)
    {
        Status = status;
        Changed(nameof(Status));
    }

    public async Task OpenAsync(NSUrl url, CancellationToken token)
    {
        var staged = Path.Combine(session, $"{Guid.NewGuid():N}.pdf");
        RenderedPage? rendered = null;
        try
        {
            Message("Abrindo PDF…");
            var count = await Task.Run(() =>
            {
                NativeDocuments.CopyPdf(url, staged, token);
                token.ThrowIfCancellationRequested();
                return PadesSigner.PageCount(staged);
            }, token);
            rendered = await Task.Run(() => renderer.Render(staged, 1), token);
            token.ThrowIfCancellationRequested();
            var oldSource = source;
            source = staged;
            pageCount = count;
            FileName = url.LastPathComponent ?? "documento.pdf";
            DisplayPage(rendered, 1);
            rendered = null;
            if (oldSource is not null)
                File.Delete(oldSource);
            Message("Toque no PDF ou arraste o selo. Ajuste o tamanho antes de assinar.");
        }
        finally
        {
            rendered?.Image.Dispose();
            if (staged != source)
                File.Delete(staged);
        }
    }

    public Task ChangePageAsync(int direction) => RunAsync("Carregando página…", async token =>
    {
        if (source is null || Placement is null)
            return;
        var page = Placement.Value.Page + direction;
        if (page < 1 || page > pageCount)
            return;
        var rendered = await Task.Run(() => renderer.Render(source, page), token);
        if (token.IsCancellationRequested)
        {
            rendered.Image.Dispose();
            token.ThrowIfCancellationRequested();
        }
        DisplayPage(rendered, page);
        Message("Posicione o selo nesta página.");
    }, "Não foi possível carregar a página.");

    public void Move(SignaturePlacement position)
    {
        if (CanSign)
        {
            Placement = position;
            Changed(nameof(Placement));
        }
    }

    public void Resize(double percent)
    {
        if (CanSign && preview is not null && Placement is { } position)
            Move(position.Resize((float)percent / 100, preview.AspectRatio));
    }

    public void ResetSeal()
    {
        Qualification = null;
        var previous = SealImage;
        SealImage = seals.Placeholder();
        Changed();
        previous?.Dispose();
    }

    public async Task SignAsync(NSUrl folder, StoredIdentity identity, CancellationToken token)
    {
        var input = source ?? throw new InvalidDataException("Abra um PDF para assinar.");
        var placement = Placement ?? throw new InvalidDataException("Posicione o selo para assinar.");
        var date = DateTimeOffset.Now;
        Message("Verificando certificado, cadeia e revogação…");
        var qualification = await Task.Run(() => trust.EvaluateAsync(identity.Chain, date, token), token);
        token.ThrowIfCancellationRequested();

        var image = seals.Render(identity.Holder, date, qualification);
        var old = SealImage;
        SealImage = image;
        Qualification = qualification;
        Changed();
        old?.Dispose();

        using var png = image.AsPNG() ?? throw new InvalidDataException("Não foi possível criar o selo.");
        var seal = png.ToArray();
        var target = Path.Combine(session, $"{Guid.NewGuid():N}.pdf");
        var reason = Reason?.Trim() ?? "";
        var location = Location?.Trim() ?? "";
        try
        {
            Message("Confirme sua identidade para assinar o PDF.");
            using var key = await certificates.OpenForSigningAsync(identity, token);
            Message("Assinando e salvando a cópia…");
            var name = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                signer.Sign(input, target, key, qualification.Chain, seal, placement, date, reason, location, token);
                return NativeDocuments.Export(folder, target, FileName, token);
            }, token);
            Message($"Cópia assinada salva como {name}. {qualification.Explanation}");
        }
        finally
        {
            File.Delete(target);
        }
    }

    private void DisplayPage(RenderedPage page, int number)
    {
        var previous = preview;
        preview = page;
        Placement = SignaturePlacement.Default(number, page.AspectRatio);
        ResetSeal();
        previous?.Image.Dispose();
    }

    private void Changed(string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
