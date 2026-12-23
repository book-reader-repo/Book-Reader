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
```[cite: 24]

### 3. `BookViewer.Maui.csproj`
```xml
<Project Sdk="Microsoft.NET.Sdk">
    <PropertyGroup>
        <TargetFrameworks>net9.0-android;net9.0-ios;net9.0-maccatalyst</TargetFrameworks>

        <OutputType>Exe</OutputType>
        <UseMaui>true</UseMaui>
        <SingleProject>true</SingleProject>
        <ImplicitUsings>enable</ImplicitUsings>
        <Nullable>enable</Nullable>

        <!-- Default fallback language for .resx localization -->
        <NeutralLanguage>en</NeutralLanguage>

        <ApplicationTitle>BookViewer</ApplicationTitle>
        <ApplicationId>com.oxsolution.abacusviewer</ApplicationId>
        <ApplicationId Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'android'">com.bookviewer.android</ApplicationId>
        <ApplicationId Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios'">com.bookviewer.ios</ApplicationId>
        <ApplicationVersion>1</ApplicationVersion>
        <ApplicationDisplayVersion>1.0.0</ApplicationDisplayVersion>

        <!-- iOS -->
        <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net9.0-ios'">14.0</SupportedOSPlatformVersion>
        <CodesignEntitlements Condition="'$(TargetFramework)' == 'net9.0-ios'">Platforms/iOS/Entitlements.plist</CodesignEntitlements>

        <!-- Mac Catalyst -->
        <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net9.0-maccatalyst'">15.0</SupportedOSPlatformVersion>
        <CodesignEntitlements Condition="'$(TargetFramework)' == 'net9.0-maccatalyst'">Platforms/MacCatalyst/Entitlements.plist</CodesignEntitlements>

        <!-- Android -->
        <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net9.0-android'">21.0</SupportedOSPlatformVersion>
        <AndroidPackageFormat>apk</AndroidPackageFormat>
        <AndroidEnableProfiledAot>false</AndroidEnableProfiledAot>
        <AndroidUseAapt2>true</AndroidUseAapt2>
        <AndroidCreatePackagePerAbi>false</AndroidCreatePackagePerAbi>
        <AndroidEnableAssemblyCompression>false</AndroidEnableAssemblyCompression>
        <AndroidEnableAot>false</AndroidEnableAot>
        <EmbedAssembliesIntoApk>true</EmbedAssembliesIntoApk>
        <AndroidUseAssemblyStore>false</AndroidUseAssemblyStore>

        <!-- Windows -->
        <SupportedOSPlatformVersion Condition="'$(TargetFramework)' == 'net9.0-windows10.0.19041.0'">10.0.17763.0</SupportedOSPlatformVersion>
        <TargetPlatformMinVersion Condition="'$(TargetFramework)' == 'net9.0-windows10.0.19041.0'">10.0.17763.0</TargetPlatformMinVersion>
        <WindowsPackageType Condition="'$(TargetFramework)' == 'net9.0-windows10.0.19041.0'">None</WindowsPackageType>
    </PropertyGroup>

    <ItemGroup>
        <PackageReference Include="Microsoft.Maui.Controls" Version="9.0.0" />
        <PackageReference Include="Microsoft.Maui.Controls.Compatibility" Version="9.0.0" />
        <PackageReference Include="Microsoft.Extensions.Logging.Debug" Version="9.0.0" />
        <PackageReference Include="itext7" Version="8.0.5" />
        <PackageReference Include="itext7.pdfhtml" Version="5.0.5" />
        <PackageReference Include="itext7.bouncy-castle-adapter" Version="8.0.5" />
        <PackageReference Include="Portable.BouncyCastle" Version="1.9.0" />
    </ItemGroup>

    <ItemGroup>
        <MauiIcon Include="Resources\AppIcon\appicon.svg" ForegroundFile="Resources\AppIcon\appiconfg.svg" Color="#512BD4" />
        <MauiSplashScreen Include="Resources\Splash\splash.svg" Color="#512BD4" BaseSize="128,128" />
        <MauiImage Include="Resources\Images\*" />
        <MauiFont Include="Resources\Fonts\*" />
        <MauiAsset Include="Resources\Raw\**" LogicalName="%(RecursiveDir)%(Filename)%(Extension)" />
    </ItemGroup>

    <!-- Keep standalone XcodeGen widget sources out of MAUI globbing -->
    <ItemGroup>
        <None Remove="Widgets\**" />
    </ItemGroup>

    <ItemGroup Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios'">
        <PackageReference Include="WidgetCenterProxyBinding" Version="1.0.11" />
    </ItemGroup>

    <!-- Embed compiled iOS WidgetKit extension when built by GitHub Actions -->
    <ItemGroup Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios' And Exists('Platforms/iOS/BookViewerWidgets/Release-iphoneos/BookViewerWidgets.appex')">
        <AdditionalAppExtensions Include="Platforms/iOS/BookViewerWidgets">
            <Name>BookViewerWidgets</Name>
            <BuildOutput>Release-iphoneos</BuildOutput>
        </AdditionalAppExtensions>
    </ItemGroup>
    <ItemGroup Condition="$([MSBuild]::GetTargetPlatformIdentifier('$(TargetFramework)')) == 'ios' And !Exists('Platforms/iOS/BookViewerWidgets/Release-iphoneos/BookViewerWidgets.appex') And Exists('Platforms/iOS/BookViewerWidgets/Release-iphonesimulator/BookViewerWidgets.appex')">
        <AdditionalAppExtensions Include="Platforms/iOS/BookViewerWidgets">
            <Name>BookViewerWidgets</Name>
            <BuildOutput>Release-iphonesimulator</BuildOutput>
        </AdditionalAppExtensions>
    </ItemGroup>
</Project>
```[cite: 11]
