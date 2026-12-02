// SPDX-License-Identifier: AGPL-3.0-only
using Foundation;
using Assinador.iOS.Services;
using UIKit;

namespace Assinador.iOS;

[Register("AppDelegate")]
public sealed class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

#if NATIVE_SMOKE_TEST
    public override void OnActivated(UIApplication application)
    {
        base.OnActivated(application);
        NativeSmoke.RunIfRequested();
    }
#endif

    public override bool OpenUrl(UIApplication application, NSUrl url, NSDictionary options)
    {
        if (!url.IsFileUrl || !string.Equals(Path.GetExtension(url.Path), ".pdf", StringComparison.OrdinalIgnoreCase))
            return base.OpenUrl(application, url, options);

        var services = IPlatformApplication.Current?.Services;
        if (services is null)
            return false;
        services.GetRequiredService<NativeDocuments>().ReceiveOpenUrl(url);
        return true;
    }
}
