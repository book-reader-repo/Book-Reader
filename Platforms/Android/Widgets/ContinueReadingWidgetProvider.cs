using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.Widget;
using BookViewer.Helpers;
using BookViewer.Services;
using System.IO;
using System.Text.Json;
using AndroidColor = Android.Graphics.Color;
using Resource = global::BookViewer.Maui.Resource;

namespace BookViewer.Platforms.Android.Widgets
{
    [BroadcastReceiver(Label = "@string/widget_cr_label", Exported = true)]
    [IntentFilter(new[] { "android.appwidget.action.APPWIDGET_UPDATE" })]
    [MetaData("android.appwidget.provider", Resource = "@xml/widget_continue_reading_info")]
    public class ContinueReadingWidgetProvider : AppWidgetProvider
    {
        public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
        {
            if (context == null || appWidgetManager == null || appWidgetIds == null) return;

            var state = ReadState(context);
            bool isDark = WidgetThemeHelper.IsDarkMode(context);
            int layoutId = WidgetThemeHelper.ResolveLayout(
                context, "widget_continue_reading", Resource.Layout.widget_continue_reading, isDark);
            bool usingDedicatedDarkLayout = isDark && layoutId != Resource.Layout.widget_continue_reading;

            var primaryDark = AndroidColor.ParseColor("#F2EFE9");
            var secondaryDark = AndroidColor.ParseColor("#A3A098"); // tweak to match your TextSecondaryDark

            foreach (var widgetId in appWidgetIds)
            {
                var views = new RemoteViews(context.PackageName, layoutId);

                if (isDark && !usingDedicatedDarkLayout)
                {
                    WidgetThemeHelper.ApplyDarkDrawableIfExists(context, views, Resource.Id.widget_cr_root, "widget_bg");
                    views.SetTextColor(Resource.Id.widget_cr_title, primaryDark);
                    views.SetTextColor(Resource.Id.widget_cr_subtitle, secondaryDark);
                }

                if (string.IsNullOrEmpty(state.LastBookFolder))
                {
                    views.SetTextViewText(Resource.Id.widget_cr_title, LocalizationResourceManager.Instance["Widget_Cr_NoBookTitle"]);
                    views.SetTextViewText(Resource.Id.widget_cr_subtitle, LocalizationResourceManager.Instance["Widget_Cr_NoBookSubtitle"]);
                }
                else
                {
                    views.SetTextViewText(Resource.Id.widget_cr_title, state.LastBookTitle);
                    string subtitle = state.LastPageIndex >= 0 && state.LastTotalPages > 0
                        ? string.Format(LocalizationResourceManager.Instance["Widget_Cr_PageOf"], state.LastPageIndex + 1, state.LastTotalPages)
                        : state.LastBookIdLabel;
                    views.SetTextViewText(Resource.Id.widget_cr_subtitle, subtitle);

                    if (!string.IsNullOrEmpty(state.LastCoverPath) && File.Exists(state.LastCoverPath))
                    {
                        var bmp = BitmapFactory.DecodeFile(state.LastCoverPath);
                        if (bmp != null)
                            views.SetImageViewBitmap(Resource.Id.widget_cr_cover, bmp);
                    }
                }

                var launchIntent = new Intent(context, typeof(MainActivity));
                launchIntent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
                if (!string.IsNullOrEmpty(state.LastBookFolder))
                    launchIntent.PutExtra("widget_open_book_folder", state.LastBookFolder);

                var pending = PendingIntent.GetActivity(
                    context,
                    widgetId,
                    launchIntent,
                    PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

                views.SetOnClickPendingIntent(Resource.Id.widget_cr_root, pending);
                appWidgetManager.UpdateAppWidget(widgetId, views);
            }
        }

        internal static WidgetState ReadState(Context context)
        {
            try
            {
                var path = System.IO.Path.Combine(context.FilesDir!.AbsolutePath, "widget_state.json");
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<WidgetState>(File.ReadAllText(path)) ?? new WidgetState();
            }
            catch { }
            return new WidgetState();
        }
    }
}
