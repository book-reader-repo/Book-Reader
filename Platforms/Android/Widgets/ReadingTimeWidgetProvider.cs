using Android.App;
using Android.Appwidget;
using Android.Content;
using Android.Views;
using Android.Widget;
using BookViewer.Services;
using System.Linq;
using AndroidColor = Android.Graphics.Color;
using Resource = global::BookViewer.Maui.Resource;

namespace BookViewer.Platforms.Android.Widgets
{
    [BroadcastReceiver(Label = "Reading Time", Exported = true)]
    [IntentFilter(new[] { "android.appwidget.action.APPWIDGET_UPDATE" })]
    [MetaData("android.appwidget.provider", Resource = "@xml/widget_reading_time_info")]
    public class ReadingTimeWidgetProvider : AppWidgetProvider
    {
        public override void OnUpdate(Context? context, AppWidgetManager? appWidgetManager, int[]? appWidgetIds)
        {
            if (context == null || appWidgetManager == null || appWidgetIds == null) return;

            var state = ContinueReadingWidgetProvider.ReadState(context);
            var top4 = state.BookTimes
                .Where(b => b.TotalSeconds > 0)
                .OrderByDescending(b => b.TotalSeconds)
                .Take(4)
                .ToList();

            bool isDark = WidgetThemeHelper.IsDarkMode(context);
            int layoutId = WidgetThemeHelper.ResolveLayout(
                context, "widget_reading_time", Resource.Layout.widget_reading_time, isDark);
            bool usingDedicatedDarkLayout = isDark && layoutId != Resource.Layout.widget_reading_time;

            var primaryDark = AndroidColor.ParseColor("#F2EFE9");
            var secondaryDark = AndroidColor.ParseColor("#A3A098"); // tweak to match your TextSecondaryDark

            int[] rowIds = { Resource.Id.rt_row_1, Resource.Id.rt_row_2, Resource.Id.rt_row_3, Resource.Id.rt_row_4 };
            int[] titleIds = { Resource.Id.rt_title_1, Resource.Id.rt_title_2, Resource.Id.rt_title_3, Resource.Id.rt_title_4 };
            int[] timeIds = { Resource.Id.rt_time_1, Resource.Id.rt_time_2, Resource.Id.rt_time_3, Resource.Id.rt_time_4 };

            foreach (var widgetId in appWidgetIds)
            {
                var views = new RemoteViews(context.PackageName, layoutId);
                views.SetTextViewText(Resource.Id.rt_total_badge, WidgetDataService.FormatDuration(state.GrandTotalSeconds));

                if (isDark && !usingDedicatedDarkLayout)
                {
                    WidgetThemeHelper.ApplyDarkDrawableIfExists(context, views, Resource.Id.widget_rt_root, "widget_bg");
                    WidgetThemeHelper.ApplyDarkDrawableIfExists(context, views, Resource.Id.rt_total_badge, "widget_pill_bg");
                }

                for (int i = 0; i < 4; i++)
                {
                    if (isDark && !usingDedicatedDarkLayout)
                    {
                        views.SetTextColor(titleIds[i], primaryDark);
                        views.SetTextColor(timeIds[i], secondaryDark);
                    }

                    if (i < top4.Count)
                    {
                        views.SetViewVisibility(rowIds[i], ViewStates.Visible);
                        views.SetTextViewText(titleIds[i], $"{i + 1}. {top4[i].Title}");
                        views.SetTextViewText(timeIds[i], WidgetDataService.FormatDuration(top4[i].TotalSeconds));
                    }
                    else
                    {
                        views.SetViewVisibility(rowIds[i], i == 0 && top4.Count == 0 ? ViewStates.Visible : ViewStates.Gone);
                        if (i == 0 && top4.Count == 0)
                        {
                            views.SetTextViewText(titleIds[0], "Start reading to track time");
                            views.SetTextViewText(timeIds[0], "0m");
                        }
                    }
                }

                var launchIntent = new Intent(context, typeof(MainActivity));
                launchIntent.SetFlags(ActivityFlags.NewTask | ActivityFlags.ClearTop | ActivityFlags.SingleTop);
                var pending = PendingIntent.GetActivity(
                    context,
                    widgetId + 1000,
                    launchIntent,
                    PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

                views.SetOnClickPendingIntent(Resource.Id.widget_rt_root, pending);
                appWidgetManager.UpdateAppWidget(widgetId, views);
            }
        }
    }
}
