using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;

namespace WinOptimizer.App;

/// <summary>All visible text comes through here. Raising Item[] re-reads every bound string.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly ResourceManager Resources = new("WinOptimizer.App.Strings", typeof(Loc).Assembly);
    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public CultureInfo Culture { get; private set; } = CultureInfo.CurrentUICulture;

    public string this[string key] => Resources.GetString(key, Culture) ?? $"!{key}!";

    public static string T(string key) => Instance[key];

    public static string F(string key, params object[] args) => string.Format(Instance.Culture, T(key), args);

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return string.Format(Instance.Culture, unit == 0 ? "{0:N0} {1}" : "{0:N1} {1}", value, units[unit]);
    }

    public void Use(string language)
    {
        Culture = CultureInfo.GetCultureInfo(language == "es" ? "es-ES" : "en-US");
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Culture;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }
}

/// <summary>XAML: {app:T nav.storage}</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
