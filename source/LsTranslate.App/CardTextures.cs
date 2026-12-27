using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LsTranslate.Core;

namespace LsTranslate.App;

internal static class CardTextures
{
    private static BitmapSource Decode(byte[] bytes)
    {
        var (extension, width, height) = CardTexture.Inspect(bytes);
        using var input = new MemoryStream(bytes, writable:false);
        BitmapDecoder decoder = extension == "png"
            ? new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
            : new JpegBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count != 1) throw new InvalidDataException();
        var image = decoder.Frames[0];
        if (image.PixelWidth != width || image.PixelHeight != height) throw new InvalidDataException();
        image.Freeze();
        return image;
    }

    internal static Brush? Load(CardTexture? option, string root)
    {
        if (option == null || option.Mode == "off") return null;
        string? asset = option.Mode switch
        {
            "grunge" => "grunge.png",
            "obsidian" => "01-Obsidian-Cyan.png",
            "amber" => "02-Amber-Industrial.png",
            "red" => "03-Red-Alert.png",
            "local" => null,
            _ => throw new InvalidDataException()
        };
        if (option.Opacity == 0) return null;
        byte[] bytes;
        if (asset != null)
        {
            using var input = Application.GetResourceStream(new Uri("Assets/" + asset, UriKind.Relative)).Stream;
            bytes = CardTexture.Read(input);
        }
        else bytes = CardTexture.Read(CardTexture.ManagedPath(root, option.File));
        var brush = new ImageBrush(Decode(bytes)) { Stretch = Stretch.UniformToFill, Opacity = option.Opacity };
        brush.Freeze();
        return brush;
    }

    internal static byte[] Pick(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
            throw new InvalidDataException();
        var bytes = CardTexture.Read(path);
        Decode(bytes);
        return bytes;
    }

    internal static string Import(string root, byte[] bytes)
    {
        var format = CardTexture.Inspect(bytes);
        string name = Convert.ToHexStringLower(SHA256.HashData(bytes)) + "." + format.Extension;
        string target = CardTexture.ManagedPath(root, name, create: true);
        if (File.Exists(target) && CardTexture.Read(target).AsSpan().SequenceEqual(bytes)) return name;
        string scratch = CardTexture.LocalPath(target + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(bytes);
            CardTexture.ManagedPath(root, name);
            File.Move(scratch,target,overwrite:false);
        }
        finally { File.Delete(scratch); }
        return name;
    }
}
