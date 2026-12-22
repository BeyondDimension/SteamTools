namespace BD.WTTS.Converters;

public sealed class NameToFontFamilyConverter : IValueConverter
{
    static readonly ConcurrentDictionary<string, FontFamily> cache = new(StringComparer.Ordinal);

    public static FontFamily Resolve(string? fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName))
            return App.DefaultFontFamily;

        return cache.GetOrAdd(fontName, static s =>
        {
            try
            {
                return FontFamily.Parse(s);
            }
            catch
            {
                return App.DefaultFontFamily;
            }
        });
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Resolve(value as string);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value;
    }
}