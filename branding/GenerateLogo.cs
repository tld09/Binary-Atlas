using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class GenerateLogo
{
    private static readonly Color Navy = Color.FromArgb(16, 37, 47);
    private static readonly Color Mint = Color.FromArgb(191, 249, 227);
    private static readonly int[] IconSizes = { 16, 24, 32, 48, 64, 128, 256 };

    private static void Main(string[] args)
    {
        string folder = args.Length == 0 ? "." : args[0];
        string logoPath = Path.Combine(folder, "BinaryAtlas-logo.png");

        if (args.Length > 1)
        {
            using (var source = new Bitmap(args[1]))
            using (var artwork = NormalizePalette(source))
                artwork.Save(logoPath, ImageFormat.Png);
        }

        using (var logo = new Bitmap(logoPath))
            WriteIcon(logo, Path.Combine(folder, "BinaryAtlas.ico"));
    }

    private static Bitmap NormalizePalette(Bitmap source)
    {
        const int size = 1024;
        using (var ink = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb))
        {
            // Retain the light silhouette and globe as a single ink color.
            for (int y = 0; y < source.Height; y++)
            {
                for (int x = 0; x < source.Width; x++)
                {
                    Color pixel = source.GetPixel(x, y);
                    int coverage = Math.Max(0, Math.Min(255, (pixel.G - 66) * 255 / 149));
                    ink.SetPixel(x, y, Color.FromArgb(coverage * pixel.A / 255, Mint));
                }
            }

            var artwork = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics canvas = Graphics.FromImage(artwork))
            using (var background = new SolidBrush(Navy))
            using (var tile = new GraphicsPath())
            {
                const int inset = 18;
                const int diameter = 320;
                const int farEdge = size - inset - diameter;
                tile.AddArc(inset, inset, diameter, diameter, 180, 90);
                tile.AddArc(farEdge, inset, diameter, diameter, 270, 90);
                tile.AddArc(farEdge, farEdge, diameter, diameter, 0, 90);
                tile.AddArc(inset, farEdge, diameter, diameter, 90, 90);
                tile.CloseFigure();

                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
                canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
                canvas.FillPath(background, tile);
                canvas.SetClip(tile);
                canvas.DrawImage(ink, new Rectangle(0, 0, size, size));
            }
            return artwork;
        }
    }

    private static void WriteIcon(Bitmap logo, string path)
    {
        var frames = new byte[IconSizes.Length][];
        for (int i = 0; i < IconSizes.Length; i++)
            frames[i] = EncodeFrame(logo, IconSizes[i]);

        using (var icon = new BinaryWriter(File.Create(path)))
        {
            icon.Write((ushort)0);
            icon.Write((ushort)1);
            icon.Write((ushort)frames.Length);
            int offset = 6 + 16 * frames.Length;

            for (int i = 0; i < frames.Length; i++)
            {
                byte dimension = (byte)(IconSizes[i] == 256 ? 0 : IconSizes[i]);
                icon.Write(dimension);
                icon.Write(dimension);
                icon.Write((ushort)0);
                icon.Write((ushort)1);
                icon.Write((ushort)32);
                icon.Write(frames[i].Length);
                icon.Write(offset);
                offset += frames[i].Length;
            }

            foreach (byte[] frame in frames)
                icon.Write(frame);
        }
    }

    private static byte[] EncodeFrame(Bitmap logo, int size)
    {
        using (var frame = new Bitmap(size, size, PixelFormat.Format32bppArgb))
        using (Graphics canvas = Graphics.FromImage(frame))
        using (var data = new MemoryStream())
        {
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.DrawImage(logo, new Rectangle(0, 0, size, size));
            frame.Save(data, ImageFormat.Png);
            return data.ToArray();
        }
    }
}
