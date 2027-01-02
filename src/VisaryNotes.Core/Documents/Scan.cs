namespace VisaryNotes.Core.Documents;

/// <summary>Finds the sheet of paper in a photo and makes its background white, so that it prints like a copy.</summary>
public static class Scan
{
    /// <summary>Where the corners are taken to be when no sheet can be made out.</summary>
    private const double Inset = 0.04;

    /// <summary>
    /// The corners of the sheet as fractions of the photo: top left, top right, bottom right, bottom left. Paper is
    /// the large bright part around the middle. The corners can be moved by hand, so a guess may be wrong but must
    /// never be odd.
    /// </summary>
    /// <param name="light">The brightness of every pixel of a small copy of the photo, row by row.</param>
    public static (double X, double Y)[] Corners(byte[] light, int width, int height)
    {
        (double, double)[] whole = [(Inset, Inset), (1 - Inset, Inset), (1 - Inset, 1 - Inset), (Inset, 1 - Inset)];
        if (width < 16 || height < 16)
            return whole;
        var soft = Blur(light, width, height, Math.Max(1, Math.Min(width, height) / 60));
        var edge = Split(soft);
        var region = Middle(soft, width, height, edge);
        if (region is null)
            return whole;

        // The corners of a sheet that lies more or less straight are its farthest points along the two diagonals.
        Span<int> best = [int.MaxValue, int.MinValue, int.MinValue, int.MaxValue];
        var corners = new (double X, double Y)[4];
        var count = 0;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (!region[y * width + x])
                    continue;
                count++;
                if (x + y < best[0]) (best[0], corners[0]) = (x + y, (x, y));
                if (x - y > best[1]) (best[1], corners[1]) = (x - y, (x + 1, y));
                if (x + y > best[2]) (best[2], corners[2]) = (x + y, (x + 1, y + 1));
                if (x - y < best[3]) (best[3], corners[3]) = (x - y, (x, y + 1));
            }
        double area = 0;
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % 4]);
            area += (a.X * b.Y - b.X * a.Y) / 2;
        }
        // Too small, or not the shape of a sheet.
        if (area < width * height * 0.15 || count < area * 0.8 || count > area * 1.15)
            return whole;
        // A hair inside the edge, so that no line of the desk is left along the side of the page.
        var (midX, midY) = (corners.Average(c => c.X), corners.Average(c => c.Y));
        return [.. corners.Select(c => (Math.Clamp((midX + (c.X - midX) * 0.988) / width, 0, 1), Math.Clamp((midY + (c.Y - midY) * 0.988) / height, 0, 1)))];
    }

    private static byte[] Blur(byte[] light, int width, int height, int reach)
    {
        // Sums over every rectangle from the top left make the mean of any window four lookups.
        var sums = new int[(width + 1) * (height + 1)];
        for (var y = 0; y < height; y++)
            for (int x = 0, row = 0; x < width; x++)
            {
                row += light[y * width + x];
                sums[(y + 1) * (width + 1) + x + 1] = sums[y * (width + 1) + x + 1] + row;
            }
        var soft = new byte[light.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (l, t, r, b) = (Math.Max(0, x - reach), Math.Max(0, y - reach), Math.Min(width, x + reach + 1), Math.Min(height, y + reach + 1));
                soft[y * width + x] = (byte)((sums[b * (width + 1) + r] - sums[t * (width + 1) + r] - sums[b * (width + 1) + l] + sums[t * (width + 1) + l]) / ((r - l) * (b - t)));
            }
        return soft;
    }

    /// <summary>The brightness that best parts a picture into dark and light (Otsu's method).</summary>
    private static int Split(byte[] light)
    {
        var counts = new int[256];
        foreach (var v in light)
            counts[v]++;
        double all = 0, dark = 0, best = -1;
        for (var i = 0; i < 256; i++)
            all += i * (double)counts[i];
        var (below, at) = (0, 128);
        for (var i = 0; i < 255; i++)
        {
            below += counts[i];
            dark += i * (double)counts[i];
            if (below == 0 || below == light.Length)
                continue;
            var apart = dark / below - (all - dark) / (light.Length - below);
            var value = apart * apart * below * (light.Length - below);
            if (value > best)
                (best, at) = (value, i);
        }
        return at;
    }

    /// <summary>The largest light region that reaches into the middle of the picture, with its holes of print filled along each row.</summary>
    private static bool[]? Middle(byte[] light, int width, int height, int edge)
    {
        var seen = new bool[light.Length];
        bool[]? largest = null;
        var most = 0;
        var queue = new Queue<int>();
        for (var y = height / 3; y < height * 2 / 3; y++)
            for (var x = width / 3; x < width * 2 / 3; x++)
            {
                var start = y * width + x;
                if (seen[start] || light[start] <= edge)
                    continue;
                var region = new bool[light.Length];
                var count = 0;
                seen[start] = true;
                queue.Enqueue(start);
                while (queue.TryDequeue(out var p))
                {
                    region[p] = true;
                    count++;
                    var (px, py) = (p % width, p / width);
                    void Next(int n)
                    {
                        if (seen[n] || light[n] <= edge)
                            return;
                        seen[n] = true;
                        queue.Enqueue(n);
                    }
                    if (px > 0) Next(p - 1);
                    if (px < width - 1) Next(p + 1);
                    if (py > 0) Next(p - width);
                    if (py < height - 1) Next(p + width);
                }
                if (count > most)
                    (most, largest) = (count, region);
            }
        if (largest is null)
            return null;
        for (var y = 0; y < height; y++)
        {
            var row = largest.AsSpan(y * width, width);
            var (from, to) = (row.IndexOf(true), row.LastIndexOf(true));
            if (from >= 0)
                row[from..to].Fill(true);
        }
        return largest;
    }

    /// <summary>
    /// Evens out shadows and turns the paper white. Every part is compared with the brightness of the paper around it,
    /// so a page half in shade comes out the same on both sides.
    /// </summary>
    /// <param name="pixels">Colours as 0xAARRGGBB, changed in place.</param>
    /// <param name="colour">Keeps the colours, for stamps and pictures. Otherwise the page becomes grey.</param>
    public static void Clean(int[] pixels, int width, int height, bool colour)
    {
        // The paper's brightness is the bright end of each square, evened out between neighbours.
        var size = Math.Max(8, Math.Max(width, height) / 40);
        var (columns, rows) = ((width + size - 1) / size, (height + size - 1) / size);
        var paper = new float[columns * rows];
        var counts = new int[256];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                Array.Clear(counts);
                var total = 0;
                for (var y = r * size; y < Math.Min(height, (r + 1) * size); y += 2)
                    for (var x = c * size; x < Math.Min(width, (c + 1) * size); x += 2)
                    {
                        counts[Light(pixels[y * width + x])]++;
                        total++;
                    }
                var (left, level) = (total / 10, 255);
                while (level > 0 && (left -= counts[level]) >= 0)
                    level--;
                paper[r * columns + c] = level;
            }
        // A square full of print or a dark picture has no paper in it, and takes the brightness from around it.
        var around = new float[paper.Length];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                float top = 0;
                for (var y = Math.Max(0, r - 2); y <= Math.Min(rows - 1, r + 2); y++)
                    for (var x = Math.Max(0, c - 2); x <= Math.Min(columns - 1, c + 2); x++)
                        top = Math.Max(top, paper[y * columns + x]);
                around[r * columns + c] = Math.Max(40, Math.Max(paper[r * columns + c], top * 0.8f));
            }

        Parallel.For(0, height, y =>
        {
            var fy = Math.Clamp((y + 0.5f) / size - 0.5f, 0, rows - 1);
            var (r0, ry) = ((int)fy, fy - (int)fy);
            var r1 = Math.Min(rows - 1, r0 + 1);
            for (var x = 0; x < width; x++)
            {
                var fx = Math.Clamp((x + 0.5f) / size - 0.5f, 0, columns - 1);
                var (c0, cx) = ((int)fx, fx - (int)fx);
                var c1 = Math.Min(columns - 1, c0 + 1);
                var white = (around[r0 * columns + c0] * (1 - cx) + around[r0 * columns + c1] * cx) * (1 - ry) + (around[r1 * columns + c0] * (1 - cx) + around[r1 * columns + c1] * cx) * ry;
                var p = pixels[y * width + x];
                if (colour)
                {
                    pixels[y * width + x] = unchecked((int)0xFF000000) | Tone((p >> 16) & 255, white) << 16 | Tone((p >> 8) & 255, white) << 8 | Tone(p & 255, white);
                }
                else
                {
                    var v = Tone(Light(p), white);
                    pixels[y * width + x] = unchecked((int)0xFF000000) | v << 16 | v << 8 | v;
                }
            }
        });
    }

    public static int Light(int argb) => (((argb >> 16) & 255) * 77 + ((argb >> 8) & 255) * 150 + (argb & 255) * 29) >> 8;

    /// <summary>Near the paper's brightness becomes white, and print becomes darker.</summary>
    private static int Tone(int value, float white)
    {
        var v = value / white;
        v = (v - 0.25f) / (0.88f - 0.25f);
        return (int)(Math.Clamp(v, 0, 1) * 255);
    }
}

/// <summary>How a scanned page comes out.</summary>
public enum ScanLook
{
    /// <summary>Black on white, like a photocopy. The smallest file.</summary>
    Paper,
    /// <summary>White paper with the colours of stamps and pictures kept.</summary>
    Colour,
    /// <summary>As the camera saw it.</summary>
    Photo
}
