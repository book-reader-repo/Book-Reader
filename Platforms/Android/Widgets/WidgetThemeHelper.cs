using Android.Content;
using Android.Content.Res;
using Android.Widget;

namespace BookViewer.Platforms.Android.Widgets
{
    internal static class WidgetThemeHelper
    {
        public static bool IsDarkMode(Context context)
        {
            var config = context.Resources?.Configuration;
            return config != null && (config.UiMode & UiMode.NightMask) == UiMode.NightYes;
        }

        public static int ResolveLayout(Context context, string baseName, int fallbackLayoutId, bool isDark)
        {
            if (isDark && context.Resources != null)
            {
                int darkId = context.Resources.GetIdentifier($"{baseName}_dark", "layout", context.PackageName);
                if (darkId != 0)
                    return darkId;
            }
            return fallbackLayoutId;
        }

        public static void ApplyDarkDrawableIfExists(Context context, RemoteViews views, int viewId, string drawableBaseName)
        {
            if (context.Resources == null) return;

            int darkDrawableId = context.Resources.GetIdentifier($"{drawableBaseName}_dark", "drawable", context.PackageName);
            if (darkDrawableId != 0)
                views.SetInt(viewId, "setBackgroundResource", darkDrawableId);
        }
    }
}
