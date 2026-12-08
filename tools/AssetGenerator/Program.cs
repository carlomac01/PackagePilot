// Copyright (c) 2026 Carlo Cunanan.
// SPDX-License-Identifier: Apache-2.0

// Generates PackagePilot's original artwork: a stylised parcel in paper and sand tones on a navy tile with a muted blue
// sphere. The colours follow the README artwork (docs/images/src/theme.css). The design is defined entirely by the
// geometry below, so its provenance is this source file.

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PackagePilot.Tools.AssetGenerator;

internal static class Program
{
    // Palette shared with docs/images/src/theme.css.
    private static readonly Color Navy = Color.FromRgb(0x1E, 0x2C, 0x3A);
    private static readonly Color NavyLight = Color.FromRgb(0x27, 0x3A, 0x4D);
    private static readonly Color Blue = Color.FromRgb(0x3F, 0x64, 0x85);
    private static readonly Color BlueDark = Color.FromRgb(0x2F, 0x4D, 0x69);
    private static readonly Color BlueLight = Color.FromRgb(0x55, 0x7A, 0x9B);
    private static readonly Color Mist = Color.FromRgb(0xA9, 0xBC, 0xCB);
    private static readonly Color Paper = Color.FromRgb(0xF4, 0xEF, 0xE3);
    private static readonly Color Sand = Color.FromRgb(0xE9, 0xE1, 0xD1);
    private static readonly Color Line = Color.FromRgb(0xCF, 0xC5, 0xB0);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("Usage: AssetGenerator <app assets folder> [<installer assets folder>]");
            return 2;
        }

        var output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);

        if (args.Length == 2)
        {
            WriteInstallerAssets(Path.GetFullPath(args[1]));
        }

        // Square logos (icon on a tile).
        Save(RenderIcon(256), Path.Combine(output, "AppIcon.png"));
        Save(RenderIcon(88), Path.Combine(output, "Square44x44Logo.scale-200.png"));
        Save(RenderIcon(48, plated: false), Path.Combine(output, "Square44x44Logo.targetsize-48_altform-unplated.png"));
        Save(RenderIcon(24, plated: false), Path.Combine(output, "Square44x44Logo.targetsize-24_altform-unplated.png"));
        Save(RenderIcon(300), Path.Combine(output, "Square150x150Logo.scale-200.png"));
        Save(RenderIcon(100), Path.Combine(output, "StoreLogo.scale-200.png"));
        Save(RenderWide(620, 300), Path.Combine(output, "Wide310x150Logo.scale-200.png"));
        Save(RenderWide(1240, 600), Path.Combine(output, "SplashScreen.scale-200.png"));

        // Multi-resolution .ico for the executable and window.
        WriteIco(Path.Combine(output, "AppIcon.ico"), [16, 20, 24, 32, 40, 48, 64, 256]);

        Console.WriteLine($"Assets written to {output}");
        return 0;
    }

    /// <summary>
    /// Pictures for the installers: the setup program's logo, and the MSI dialogs' banner (493x58) and welcome
    /// picture (493x312). Windows Installer draws black text over the white areas.
    /// </summary>
    private static void WriteInstallerAssets(string output)
    {
        Directory.CreateDirectory(output);
        Save(RenderIcon(64), Path.Combine(output, "SetupLogo.png"));

        var banner = new DrawingVisual();
        using (var dc = banner.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 493, 58));
            DrawIcon(dc, new Rect(493 - 8 - 42, 8, 42, 42), plated: true);
        }

        SaveBmp(Rasterise(banner, 493, 58), Path.Combine(output, "WixUIBanner.bmp"));

        var dialog = new DrawingVisual();
        using (var dc = dialog.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 493, 312));
            var panel = new LinearGradientBrush(NavyLight, Navy, new Point(0, 0), new Point(1, 1));
            panel.Freeze();
            dc.DrawRectangle(panel, null, new Rect(0, 0, 164, 312));
            DrawIcon(dc, new Rect((164 - 96) / 2.0, 56, 96, 96), plated: false);
        }

        SaveBmp(Rasterise(dialog, 493, 312), Path.Combine(output, "WixUIDialog.bmp"));
    }

    private static void SaveBmp(BitmapSource bitmap, string path)
    {
        // Windows Installer dialogs expect plain 24-bit bitmaps.
        var encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {Path.GetFileName(path)} ({bitmap.PixelWidth}x{bitmap.PixelHeight})"));
    }

    private static RenderTargetBitmap RenderIcon(int size, bool plated = true)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            DrawIcon(dc, new Rect(0, 0, size, size), plated);
        }

        return Rasterise(visual, size, size);
    }

    private static RenderTargetBitmap RenderWide(int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var side = height * 0.6;
            DrawIcon(dc, new Rect((width - side) / 2, (height - side) / 2, side, side), plated: true);
        }

        return Rasterise(visual, width, height);
    }

    private static void DrawIcon(DrawingContext dc, Rect bounds, bool plated)
    {
        double X(double u) => bounds.X + (u * bounds.Width);
        double Y(double v) => bounds.Y + (v * bounds.Height);

        if (plated)
        {
            // Navy tile with one muted blue sphere in the top right, like the spheres on the website and README art.
            var radius = bounds.Width * 0.22;
            var tileShape = new RectangleGeometry(bounds, radius, radius);
            tileShape.Freeze();
            var tile = new LinearGradientBrush(NavyLight, Navy, new Point(0, 0), new Point(1, 1));
            tile.Freeze();
            dc.DrawGeometry(tile, null, tileShape);

            if (bounds.Width >= 40)
            {
                var sphere = new RadialGradientBrush(BlueLight, Blue) { GradientOrigin = new Point(0.3, 0.3), Center = new Point(0.4, 0.4) };
                sphere.Freeze();
                dc.PushClip(tileShape);
                dc.DrawEllipse(sphere, null, new Point(X(0.90), Y(0.08)), bounds.Width * 0.36, bounds.Width * 0.36);
                dc.Pop();
            }
        }

        // On the tile the parcel is paper and sand. Unplated icons sit on light or dark taskbars, so the parcel is
        // drawn in blues there instead.
        var (top, left, right, tape) = plated
            ? (Alpha(Paper, 1), Alpha(Sand, 1), Alpha(Line, 1), Alpha(Mist, 1))
            : (Alpha(Mist, 1), Alpha(Blue, 1), Alpha(BlueDark, 1), Alpha(Paper, 0.9));

        // Isometric parcel: three faces.
        Polygon(dc, top, (X(0.50), Y(0.22)), (X(0.80), Y(0.37)), (X(0.50), Y(0.52)), (X(0.20), Y(0.37)));
        Polygon(dc, left, (X(0.20), Y(0.37)), (X(0.50), Y(0.52)), (X(0.50), Y(0.84)), (X(0.20), Y(0.69)));
        Polygon(dc, right, (X(0.50), Y(0.52)), (X(0.80), Y(0.37)), (X(0.80), Y(0.69)), (X(0.50), Y(0.84)));

        // Tape across the lid and down the front, suggesting a sealed, ready-to-ship package.
        Polygon(dc, tape, (X(0.33), Y(0.305)), (X(0.39), Y(0.275)), (X(0.69), Y(0.425)), (X(0.63), Y(0.455)));
        Polygon(dc, tape, (X(0.63), Y(0.455)), (X(0.69), Y(0.425)), (X(0.69), Y(0.575)), (X(0.63), Y(0.605)));
    }

    private static SolidColorBrush Alpha(Color color, double opacity)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    private static void Polygon(DrawingContext dc, Brush brush, params (double X, double Y)[] points)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: true, isClosed: true);
            for (var i = 1; i < points.Length; i++)
            {
                context.LineTo(new Point(points[i].X, points[i].Y), isStroked: false, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    private static RenderTargetBitmap Rasterise(Visual visual, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] Encode(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void Save(BitmapSource bitmap, string path)
    {
        File.WriteAllBytes(path, Encode(bitmap));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {Path.GetFileName(path)} ({bitmap.PixelWidth}x{bitmap.PixelHeight})"));
    }

    /// <summary>Writes an ICO file whose images are stored as PNG (supported since Windows Vista).</summary>
    private static void WriteIco(string path, int[] sizes)
    {
        var images = sizes.Select(s => Encode(RenderIcon(s))).ToArray();
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);

        var offset = 6 + (16 * sizes.Length);
        for (var i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(images[i].Length);
            writer.Write(offset);
            offset += images[i].Length;
        }

        foreach (var image in images)
        {
            writer.Write(image);
        }

        Console.WriteLine($"  {Path.GetFileName(path)} ({string.Join(", ", sizes)})");
    }
}
