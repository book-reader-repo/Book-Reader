using Android.App;
using Android.Appwidget;
using Android.Content;
using Application = Android.App.Application;

namespace BookViewer.Platforms.Android.Widgets
{
    public static class WidgetUpdater
    {
        public static void UpdateAll()
        {
            var ctx = Application.Context;
            if (ctx == null) return;

            var mgr = AppWidgetManager.GetInstance(ctx);
            if (mgr == null) return;

            TriggerUpdate(ctx, mgr, Java.Lang.Class.FromType(typeof(ContinueReadingWidgetProvider)));
            TriggerUpdate(ctx, mgr, Java.Lang.Class.FromType(typeof(ReadingTimeWidgetProvider)));
        }

        private static void TriggerUpdate(Context ctx, AppWidgetManager mgr, Java.Lang.Class providerClass)
        {
            var ids = mgr.GetAppWidgetIds(new ComponentName(ctx, providerClass));
            if (ids == null || ids.Length == 0) return;

            var intent = new Intent(ctx, providerClass);
            intent.SetAction(AppWidgetManager.ActionAppwidgetUpdate);
            intent.PutExtra(AppWidgetManager.ExtraAppwidgetIds, ids);
            ctx.SendBroadcast(intent);
        }
    }
}
