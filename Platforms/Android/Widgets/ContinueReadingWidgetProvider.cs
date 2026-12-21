using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Graphics;
using Android.Widget;
using BookViewer.Services;
using System.IO;
using System.Text.Json;

namespace BookViewer.Platforms.Android.Widgets
{
    [BroadcastReceiver(Label = "Continue Reading", Exported = true)]
    [IntentFilter(new[] { "android.appwidget.action.APPWIDGET_UPDATE" })]
    [MetaData("android.appwidget.provider", Resource = "@xml/widget_continue_reading_info")]
    public class ContinueReadingWidgetProvider : AppWidgetProvider
    {
        public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
        {
            if (context == null || appWidgetManager == null || appWidgetIds == null) return;

            var state = ReadState(context);

            foreach (var widgetId in appWidgetIds)
            {
                var views = new RemoteViews(context.PackageName, Resource.Layout.widget_continue_reading);

                if (string.IsNullOrEmpty(state.LastBookFolder))
                {
                    views.SetTextViewText(Resource.Id.widget_cr_title, "No book opened yet");
                    views.SetTextViewText(Resource.Id.widget_cr_subtitle, "Tap to open your bookshelf");
                }
                else
                {
                    views.SetTextViewText(Resource.Id.widget_cr_title, state.LastBookTitle);
                    string subtitle = state.LastPageIndex >= 0 && state.LastTotalPages > 0
                        ? $"Page {state.LastPageIndex + 1} of {state.LastTotalPages}"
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
