using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace BookViewer;

// Keep your existing [Activity(...)] line if it differs from below
[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize
                         | ConfigChanges.Orientation
                         | ConfigChanges.UiMode
                         | ConfigChanges.ScreenLayout
                         | ConfigChanges.SmallestScreenSize
                         | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        HandleWidgetIntent(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleWidgetIntent(intent);
    }

    private static void HandleWidgetIntent(Intent? intent)
    {
        var folder = intent?.GetStringExtra("widget_open_book_folder");
        if (!string.IsNullOrEmpty(folder))
            BookViewer.Services.WidgetDataService.RequestOpenBookFromWidget(folder);
    }
}
