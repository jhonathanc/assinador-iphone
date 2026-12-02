// SPDX-License-Identifier: AGPL-3.0-only
namespace Assinador.iOS.Views;

public partial class PasswordPage : ContentPage
{
    private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<string?> Completion => result.Task;

    public PasswordPage() => InitializeComponent();

    private async void Accept(object? sender, EventArgs e)
    {
        if (string.IsNullOrEmpty(Password.Text))
        {
            await DisplayAlertAsync("Senha obrigatória", "Informe a senha do arquivo PKCS#12.", "OK");
            return;
        }
        await FinishAsync(Password.Text);
    }

    private async void Cancel(object? sender, EventArgs e) => await FinishAsync(null);

    private async Task FinishAsync(string? password)
    {
        if (!ImportButton.IsEnabled)
            return;
        ImportButton.IsEnabled = CancelButton.IsEnabled = false;
        Password.Text = "";
        Password.Unfocus();
        await Navigation.PopModalAsync();
        result.TrySetResult(password);
    }
}
