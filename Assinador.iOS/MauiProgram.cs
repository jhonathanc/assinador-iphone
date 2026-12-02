// SPDX-License-Identifier: AGPL-3.0-only
using Assinador.Core.Pdf;
using Assinador.Core.Trust;
using Assinador.iOS.Services;
using Assinador.iOS.ViewModels;
using Assinador.iOS.Views;

namespace Assinador.iOS;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        NativeDocuments.CleanOldSessions();
        var builder = MauiApp.CreateBuilder()
            .UseMauiApp<App>()
            .ConfigureMauiHandlers(handlers => handlers.AddHandler<PdfPlacementView, PdfPlacementHandler>());
        builder.Services.AddSingleton<NativeDocuments>();
        builder.Services.AddSingleton<AppleCertificateStore>();
        builder.Services.AddSingleton<CrlDownloader>();
        builder.Services.AddSingleton(services => new IcpBrasilTrust(TrustMaterial.Load(),
            new VerifiedCrlCache(Path.Combine(FileSystem.CacheDirectory, "verified-crls")),
            services.GetRequiredService<CrlDownloader>().DownloadAsync));
        builder.Services.AddSingleton<PadesSigner>();
        builder.Services.AddSingleton<PdfPreviewRenderer>();
        builder.Services.AddSingleton<SealPainter>();
        builder.Services.AddSingleton<EditorViewModel>();
        builder.Services.AddSingleton<MainPage>();
        return builder.Build();
    }
}

public sealed class App(MainPage main) : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        UserAppTheme = AppTheme.Light;
        return new Window(new NavigationPage(main));
    }
}
