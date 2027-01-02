using Android.Graphics;
using VisaryNotes.Core.Documents;
using File = System.IO.File;
using Paint = Android.Graphics.Paint;
using Path = Android.Graphics.Path;

namespace VisaryNotes.App.Platforms.Android;

/// <summary>The pixel work of scanning: reading photos, straightening the sheet and cleaning it up.</summary>
public static class ScanImages
{
    /// <summary>Longest edge of a photo while it is worked on, and of a finished page: about 200 dots per inch on A4.</summary>
    private const int PhotoEdge = 2600, PageEdge = 2300;

    /// <summary>Reads a photo of any kind the phone knows, upright and no larger than needed, and keeps it as a JPEG.</summary>
    public static void Import(string from, string to)
    {
        using var photo = Read(from, PhotoEdge);
        Save(photo, to, 90);
        photo.Recycle();
    }

    public static (double X, double Y)[] Corners(string path)
    {
        using var small = Read(path, 320);
        var (w, h) = (small.Width, small.Height);
        var pixels = new int[w * h];
        small.GetPixels(pixels, 0, w, 0, 0, w, h);
        small.Recycle();
        return Scan.Corners(pixels.Select(p => (byte)Scan.Light(p)).ToArray(), w, h);
    }

    /// <summary>Cuts the sheet out of its photo, pulls it straight, turns it and cleans it.</summary>
    /// <param name="corners">Top left, top right, bottom right, bottom left, as fractions of the photo.</param>
    /// <param name="turn">0, 90, 180 or 270 to the right.</param>
    public static (int Width, int Height) Make(string photo, string page, (double X, double Y)[] corners, int turn, ScanLook look)
    {
        using var source = Read(photo, PhotoEdge);
        var from = corners.SelectMany(c => new[] { (float)(c.X * source.Width), (float)(c.Y * source.Height) }).ToArray();
        double Length(int a, int b) => Math.Sqrt(Math.Pow(from[a * 2] - from[b * 2], 2) + Math.Pow(from[a * 2 + 1] - from[b * 2 + 1], 2));
        var (w, h) = (Math.Max(Length(0, 1), Length(3, 2)), Math.Max(Length(0, 3), Length(1, 2)));
        var scale = Math.Min(1, PageEdge / Math.Max(w, h));
        var (width, height) = (Math.Max(16, (int)(w * scale)), Math.Max(16, (int)(h * scale)));
        if (turn % 180 != 0)
            (width, height) = (height, width);
        float[] to = [0, 0, width, 0, width, height, 0, height];
        // Turning to the right puts the sheet's first corner where the next one was.
        to = [.. to[(turn / 90 * 2)..], .. to[..(turn / 90 * 2)]];

        using var made = Bitmap.CreateBitmap(width, height, Bitmap.Config.Argb8888!)!;
        using (var canvas = new Canvas(made))
        using (var matrix = new Matrix())
        using (var paint = new Paint(PaintFlags.FilterBitmap))
        {
            canvas.DrawColor(global::Android.Graphics.Color.White);
            matrix.SetPolyToPoly(from, 0, to, 0, 4);
            canvas.DrawBitmap(source, matrix, paint);
        }
        source.Recycle();
        if (look != ScanLook.Photo)
        {
            var pixels = new int[width * height];
            made.GetPixels(pixels, 0, width, 0, 0, width, height);
            Scan.Clean(pixels, width, height, colour: look == ScanLook.Colour);
            made.SetPixels(pixels, 0, width, 0, 0, width, height);
        }
        Save(made, page, 78);
        made.Recycle();
        return (width, height);
    }

    /// <summary>Words as a mark for a PDF page, drawn as shapes, for scripts PDF's own letters do not cover. Null when nothing shows.</summary>
    public static string? WordsAsShape(string text)
    {
        const float size = 200;
        using var paint = new Paint(PaintFlags.AntiAlias) { TextSize = size };
        var all = new List<(char, double[])>();
        var y = 0f;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            using var path = new Path();
            paint.GetTextPath(line, 0, line.Length, 0, y, path);
            y += size * (float)PdfText.LineHeight;
            // Points along the outlines. A new outline starts where the distance covered does not grow.
            var points = path.Approximate(0.5f)!;
            for (var i = 0; i + 2 < points.Length; i += 3)
            {
                var starts = i == 0 || points[i] <= points[i - 3];
                if (starts && i > 0)
                    all.Add(('Z', []));
                all.Add((starts ? 'M' : 'L', [points[i + 1], points[i + 2]]));
            }
            if (points.Length > 3)
                all.Add(('Z', []));
        }
        return PageStamps.Shape(all, size);
    }

    private static Bitmap Read(string path, int edge)
    {
        using var source = ImageDecoder.CreateSource(new Java.IO.File(path));
        return ImageDecoder.DecodeBitmap(source, new Smaller(edge))!;
    }

    private static void Save(Bitmap bitmap, string path, int quality)
    {
        using (var stream = File.Create(path + ".part"))
            bitmap.Compress(Bitmap.CompressFormat.Jpeg!, quality, stream);
        File.Move(path + ".part", path, overwrite: true);
    }

    private sealed class Smaller(int edge) : Java.Lang.Object, ImageDecoder.IOnHeaderDecodedListener
    {
        public void OnHeaderDecoded(ImageDecoder decoder, ImageDecoder.ImageInfo info, ImageDecoder.Source source)
        {
            // Pixels can only be read from memory the app owns.
            decoder.Allocator = ImageDecoderAllocator.Software;
            var (w, h) = (info.Size.Width, info.Size.Height);
            if (Math.Max(w, h) > edge)
                decoder.SetTargetSize(Math.Max(1, (int)((long)w * edge / Math.Max(w, h))), Math.Max(1, (int)((long)h * edge / Math.Max(w, h))));
        }
    }
}
