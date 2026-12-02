// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Security.Cryptography;
using Assinador.Core.Certificates;
using Assinador.iOS.Services;
using MauiIos = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific;

namespace Assinador.iOS.Views;

public partial class CertificatesPage : ContentPage
{
    private readonly NativeDocuments documents;
    private readonly AppleCertificateStore certificates;
    private readonly bool forSigning;
    private readonly TaskCompletionSource<StoredIdentity?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool busy;
    private bool loaded;
    private CancellationTokenSource? importCancellation;

    public CertificatesPage(NativeDocuments documents, AppleCertificateStore certificates, bool forSigning)
    {
        InitializeComponent();
        this.documents = documents;
        this.certificates = certificates;
        this.forSigning = forSigning;
        Instructions.Text = forSigning ? "Selecione o certificado para esta assinatura." : "Toque em um certificado para ver os dados ou excluí-lo.";
        CloseButton.Text = forSigning ? "Cancelar" : "Fechar";
    }

    public Task<StoredIdentity?> Completion => result.Task;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (loaded)
            return;
        loaded = true;
        await RunAsync(RefreshAsync);
    }

    private async Task RefreshAsync() => List.ItemsSource = await Task.Run(certificates.List);

    private async void Close(object? sender, EventArgs e)
    {
        if (importCancellation is { } cancellation)
        {
            CloseButton.IsEnabled = false;
            cancellation.Cancel();
            return;
        }
        if (!busy)
            await FinishAsync(null);
    }

    private async Task FinishAsync(StoredIdentity? identity)
    {
        await Navigation.PopModalAsync();
        result.TrySetResult(identity);
    }

    private async void Import(object? sender, EventArgs e) => await RunAsync(async () =>
    {
        using var url = await documents.PickCertificateAsync();
        if (url is null)
            return;
        var prompt = new PasswordPage();
        await Navigation.PushModalAsync(prompt);
        var password = await prompt.Completion;
        if (password is null)
            return;
        using var cancellation = new CancellationTokenSource();
        importCancellation = cancellation;
        CloseButton.Text = "Cancelar";
        CloseButton.IsEnabled = true;
        try
        {
            StatusLabel.Text = "Importando certificado…";
            var identity = await Task.Run(() =>
            {
                var data = NativeDocuments.ReadCertificate(url, cancellation.Token);
                try { return certificates.Import(data, password, cancellation.Token); }
                finally { CryptographicOperations.ZeroMemory(data); }
            });
            var linked = CertificateRules.AvailableChain(identity.Certificate, identity.Chain);
            StatusLabel.Text = CertificateRules.IsSelfSigned(linked[^1])
                ? "Certificado importado." : "Certificado importado. A cadeia fornecida está incompleta.";
            await RefreshAsync();
        }
        catch (OperationCanceledException) { StatusLabel.Text = "Importação cancelada."; }
        finally
        {
            password = null;
            importCancellation = null;
            CloseButton.Text = forSigning ? "Cancelar" : "Fechar";
        }
    });

    private async void Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not StoredIdentity identity)
            return;
        List.SelectedItem = null;
        await RunAsync(async () =>
        {
            string? choice;
            if (forSigning && identity.HasPrivateKey && identity.Validity == "Válido")
            {
                const string confirm = "Confirmar identidade e assinar";
                choice = await DisplayActionSheetAsync(identity.Label, "Cancelar", null,
                    confirm, "Ver informações");
                if (choice == confirm)
                    await FinishAsync(identity);
                else if (choice == "Ver informações")
                    await ShowDetailsAsync(identity, allowDeletion: false);
            }
            else
                await ShowDetailsAsync(identity, allowDeletion: !forSigning);
        });
    }

    private async Task ShowDetailsAsync(StoredIdentity identity, bool allowDeletion)
    {
        var page = new CertificateDetailsPage(identity, allowDeletion);
        await Navigation.PushModalAsync(page);
        if (!await page.DeleteConfirmed)
            return;
        await Task.Run(() => certificates.Delete(identity));
        StatusLabel.Text = "Certificado excluído.";
        await RefreshAsync();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        CloseButton.IsEnabled = List.IsEnabled = ImportButton.IsEnabled = false;
        try { await action(); }
        catch (InvalidDataException ex) { StatusLabel.Text = ex.Message; }
        catch (Exception) { StatusLabel.Text = "Não foi possível concluir a operação com o certificado."; }
        finally
        {
            busy = false;
            CloseButton.IsEnabled = List.IsEnabled = ImportButton.IsEnabled = true;
        }
    }
}

internal sealed class CertificateDetailsPage : ContentPage
{
    private readonly TaskCompletionSource<bool> confirmed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Button close;
    private readonly Button delete;

    public Task<bool> DeleteConfirmed => confirmed.Task;

    public CertificateDetailsPage(StoredIdentity identity, bool allowDeletion)
    {
        MauiIos.Page.SetModalPresentationStyle(On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>(),
            MauiIos.UIModalPresentationStyle.FullScreen);
        SafeAreaEdges = SafeAreaEdges.All;
        BackgroundColor = Color.FromArgb("#F8FAFC");
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        var certificate = identity.Certificate;
        var fields = new (string Key, string Value)[]
        {
            ("Titular", identity.Holder.Name), ("CPF ou CNPJ", identity.Holder.Document),
            ("Autoridade emissora", certificate.IssuerDN.GetValueList(Org.BouncyCastle.Asn1.X509.X509Name.CN)
                .FirstOrDefault() ?? certificate.IssuerDN.ToString()),
            ("Número de série", certificate.SerialNumber.ToString(16).ToUpperInvariant()),
            ("Início da validade", certificate.NotBefore.ToLocalTime().ToString("g", culture)),
            ("Fim da validade", certificate.NotAfter.ToLocalTime().ToString("g", culture)),
            ("Situação", identity.Validity), ("Algoritmo", identity.Algorithm),
            ("Impressão digital SHA-256", identity.Id),
            ("Chave privada", identity.HasPrivateKey ? "Disponível no Keychain" : "Indisponível")
        };
        var values = new VerticalStackLayout { Spacing = 6 };
        foreach (var (key, value) in fields)
        {
            values.Children.Add(new Label { Text = key, FontAttributes = FontAttributes.Bold });
            values.Children.Add(new Label { Text = value, LineBreakMode = LineBreakMode.CharacterWrap });
        }
        close = new Button { Text = "Fechar" };
        delete = new Button { Text = "Excluir certificado", IsVisible = allowDeletion, TextColor = Colors.DarkRed };
        close.Clicked += async (_, _) => await FinishAsync(false);
        delete.Clicked += async (_, _) =>
        {
            if (await DisplayAlertAsync("Excluir certificado?", "Remove a identidade e a referência da chave deste aplicativo.",
                    "Excluir", "Cancelar"))
                await FinishAsync(true);
        };
        var grid = new Grid { Padding = 18, RowSpacing = 8, RowDefinitions =
        {
            new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)
        } };
        grid.Add(new Label { Text = "Informações do certificado", FontSize = 21, FontAttributes = FontAttributes.Bold }, 0, 0);
        grid.Add(new ScrollView { Content = values }, 0, 1);
        grid.Add(delete, 0, 2);
        grid.Add(close, 0, 3);
        Content = grid;
    }

    private async Task FinishAsync(bool deleteConfirmed)
    {
        if (!close.IsEnabled)
            return;
        close.IsEnabled = delete.IsEnabled = false;
        await Navigation.PopModalAsync();
        confirmed.TrySetResult(deleteConfirmed);
    }
}
