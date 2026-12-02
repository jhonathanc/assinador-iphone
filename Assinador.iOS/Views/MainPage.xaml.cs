// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.iOS.Services;
using Assinador.iOS.ViewModels;

namespace Assinador.iOS.Views;

public partial class MainPage : ContentPage
{
    private readonly EditorViewModel model;
    private readonly NativeDocuments documents;
    private readonly AppleCertificateStore certificates;
    private bool managing;

    public MainPage(EditorViewModel model, NativeDocuments documents, AppleCertificateStore certificates)
    {
        InitializeComponent();
        BindingContext = this.model = model;
        this.documents = documents;
        this.certificates = certificates;
        Preview.Moved += model.Move;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(EditorViewModel.Status))
                SemanticScreenReader.Default.Announce(model.Status);
        };
        documents.OpenRequested += OpenFromFiles;
        Loaded += (_, _) => OpenFromFiles();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        OpenFromFiles();
    }

    private async void OpenFromFiles()
    {
        if (!model.Ready || managing || !IsLoaded)
            return;
        using var url = documents.TakeOpenUrl();
        if (url is not null)
            await model.RunAsync("Abrindo PDF…", token => model.OpenAsync(url, token), "Não foi possível abrir este PDF.");
    }

    private async void OpenPdf(object? sender, EventArgs e) =>
        await model.RunAsync("Selecione um PDF no app Arquivos.", async token =>
        {
            using var url = await documents.PickPdfAsync();
            if (url is null)
            {
                model.Message("Seleção de PDF cancelada.");
                return;
            }
            await model.OpenAsync(url, token);
        }, "Não foi possível abrir este PDF.");

    private async void ManageCertificates(object? sender, EventArgs e)
    {
        if (!model.Ready || managing)
            return;
        managing = true;
        IsEnabled = false;
        try { await ShowCertificatesAsync(forSigning: false); }
        catch (Exception) { model.Message("Não foi possível abrir a área de certificados."); }
        finally
        {
            managing = false;
            IsEnabled = true;
            OpenFromFiles();
        }
    }

    private async void Sign(object? sender, EventArgs e)
    {
        if (!model.CanSign || managing)
            return;
        await model.RunAsync("Escolha a pasta da cópia assinada.", async token =>
        {
            model.ResetSeal();
            using var folder = await documents.PickFolderAsync();
            if (folder is null)
            {
                model.Message("Assinatura cancelada. O PDF original foi preservado.");
                return;
            }
            token.ThrowIfCancellationRequested();
            model.Message("Selecione o certificado para esta assinatura.");
            var identity = await ShowCertificatesAsync(forSigning: true);
            if (identity is null)
            {
                model.Message("Assinatura cancelada. O PDF original foi preservado.");
                return;
            }
            await model.SignAsync(folder, identity, token);
        }, "Não foi possível concluir a assinatura. O PDF original foi preservado.");
        OpenFromFiles();
    }

    private async Task<StoredIdentity?> ShowCertificatesAsync(bool forSigning)
    {
        var page = new CertificatesPage(documents, certificates, forSigning);
        await Navigation.PushModalAsync(page);
        return await page.Completion;
    }

    private async void Previous(object? sender, EventArgs e) => await model.ChangePageAsync(-1);
    private async void Next(object? sender, EventArgs e) => await model.ChangePageAsync(1);
    private void Resize(object? sender, ValueChangedEventArgs e) => model.Resize(e.NewValue);
    private void Cancel(object? sender, EventArgs e) => model.Cancel();

    private async void Diagnostics(object? sender, EventArgs e)
    {
        if (model.Qualification is { } result)
            await DisplayAlertAsync("Verificação de revogação",
                result.Explanation + "\n\n" + string.Join("\n", result.Details), "Fechar");
    }

    private async void About(object? sender, EventArgs e)
    {
        var open = await DisplayAlertAsync("Assinador PDF · Código aberto",
            "Utiliza iText Community 9.6.0, © Apryse Group NV, sob GNU AGPL v3. " +
            "O aplicativo processa o PDF e a chave privada no dispositivo. A rede do assinador é usada para consultar listas públicas de revogação.",
            "Código-fonte", "Fechar");
        if (open)
            await Launcher.Default.OpenAsync(new Uri("https://github.com/jhonathanc/assinador-iphone"));
    }
}
