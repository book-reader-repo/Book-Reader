using BookViewer.Services;
using Foundation;
using System;
using System.Web;
using UIKit;

namespace BookViewer.Maui; // match the exact namespace in MauiProgram.cs & Program.cs

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool OpenUrl(UIApplication application, NSUrl url, NSDictionary options)
    {
        if (url?.AbsoluteString is string raw &&
            Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Scheme, "bookviewer", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(uri.Host, "refresh", StringComparison.OrdinalIgnoreCase))
            {
                WidgetDataService.RefreshFromApp();
                return true;
            }

            if (string.Equals(uri.Host, "resume", StringComparison.OrdinalIgnoreCase))
            {
                var query = HttpUtility.ParseQueryString(uri.Query);
                var folder = query["folder"];
                if (!string.IsNullOrEmpty(folder))
                {
                    WidgetDataService.RequestOpenBookFromWidget(folder);
                    return true;
                }
            }
        }

        return base.OpenUrl(application, url, options);
    }
}
