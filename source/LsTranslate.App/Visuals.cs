using System.Windows;
using System.Windows.Media;
using LsTranslate.Core;

namespace LsTranslate.App;

internal static class Visuals
{
    internal static readonly HashSet<string> Installed = Fonts.SystemFontFamilies.Select(f=>f.Source)
        .Where(Appearance.SafeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    internal static FontFamily Family(Face? face, string fallback="Yu Gothic UI, Meiryo")
    {
        var name=Appearance.Resolve(face?.Family,Installed);
        return new FontFamily(name == null ? (face?.Family == null ? fallback : "Yu Gothic UI, Meiryo") :
            name + ", Yu Gothic UI, Meiryo");
    }

    internal static void Set(Palette theme)
    {
        foreach(var (key,hex) in theme.Colors)
        {
            var brush=new SolidColorBrush(Color.FromRgb(Convert.ToByte(hex[1..3],16),
                Convert.ToByte(hex[3..5],16),Convert.ToByte(hex[5..7],16)));
            brush.Freeze();
            Application.Current.Resources[key]=brush;
        }
    }
}
