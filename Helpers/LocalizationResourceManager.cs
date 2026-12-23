using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Resources;

namespace BookViewer.Helpers;

public class LocalizationResourceManager : INotifyPropertyChanged
{
    public static LocalizationResourceManager Instance { get; } = new();

    private static readonly ResourceManager _resourceManager = new(
        "BookViewer.Maui.Resources.Strings.AppResources",
        typeof(LocalizationResourceManager).Assembly);

    private CultureInfo _culture = CultureInfo.CurrentUICulture;

    private LocalizationResourceManager() { }

    public string this[string key] =>
        _resourceManager.GetString(key, _culture) ?? key;

    public string GetString(string key) => this[key];

    public void SetCulture(CultureInfo culture)
    {
        _culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
