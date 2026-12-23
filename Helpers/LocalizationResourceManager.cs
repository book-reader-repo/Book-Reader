using System.ComponentModel;
using System.Globalization;
using BookViewer.Maui.Resources.Strings;

namespace BookViewer.Helpers;

public class LocalizationResourceManager : INotifyPropertyChanged
{
    public static LocalizationResourceManager Instance { get; } = new();

    private LocalizationResourceManager()
    {
        AppResources.Culture = CultureInfo.CurrentUICulture;
    }

    public string this[string key] =>
        AppResources.ResourceManager.GetString(key, AppResources.Culture) ?? key;

    public void SetCulture(CultureInfo culture)
    {
        AppResources.Culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
