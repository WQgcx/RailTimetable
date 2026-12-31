using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

// The source raster covers 68–142 E and 14–58 N in geographic (WGS84) coordinates.
internal static class RailTerrain
{
    private const float West = 68, East = 142, South = 14, North = 58;
    private sealed class Raster
    {
        internal int Width, Height, Stride;
        internal byte[] Pixels;
    }

    private static readonly Lazy<Raster> source = new Lazy<Raster>(ReadRaster);

    private static Raster ReadRaster()
    {
        using (var stream = typeof(RailTerrain).Assembly.GetManifestResourceStream("china-relief.jpg"))
        using (var image = new Bitmap(stream))
        {
            var rect = new Rectangle(0, 0, image.Width, image.Height);
            var bits = image.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var raster = new Raster { Width = rect.Width, Height = rect.Height, Stride = bits.Stride,
                    Pixels = new byte[bits.Stride * rect.Height] };
                Marshal.Copy(bits.Scan0, raster.Pixels, 0, raster.Pixels.Length);
                return raster;
            }
            finally { image.UnlockBits(bits); }
        }
    }

    // Longitude depends only on x and latitude only on y for the map's Mercator projection.
    internal static byte[] Render(int width, int height, Func<double,double,PointF> unproject)
    {
        var src = source.Value;
        var xs = new int[width];
        var fx = new int[width];
        for (int x = 0; x < width; x++)
        {
            double lon = unproject(x + .5, height * .5).X;
            double col = (lon - West) * src.Width / (East - West) - .5;
            xs[x] = (int)Math.Floor(col);
            fx[x] = (int)((col - xs[x]) * 256);
        }
        using (var image = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        {
            var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                var line = new byte[bits.Stride];
                for (int y = 0; y < height; y++)
                {
                    double lat = unproject(width * .5, y + .5).Y;
                    double row = (North - lat) * src.Height / (North - South) - .5;
                    int sy = (int)Math.Floor(row), fy = (int)((row - sy) * 256);
                    for (int x = 0; x < width; x++)
                    {
                        int sx = xs[x], at = x * 3;
                        if (sx < 0 || sx + 1 >= src.Width || sy < 0 || sy + 1 >= src.Height)
                        {
                            line[at] = 238; line[at + 1] = 243; line[at + 2] = 244;
                            continue;
                        }
                        int p = sy * src.Stride + sx * 3, ax = fx[x];
                        for (int k = 0; k < 3; k++, p++)
                        {
                            int a = (256 - ax) * src.Pixels[p] + ax * src.Pixels[p + 3];
                            int b = (256 - ax) * src.Pixels[p + src.Stride] + ax * src.Pixels[p + src.Stride + 3];
                            line[at + k] = (byte)(((256 - fy) * a + fy * b + 32768) >> 16);
                        }
                    }
                    Marshal.Copy(line, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), bits.Stride);
                }
            }
            finally { image.UnlockBits(bits); }
            using (var bytes = new MemoryStream())
            {
                image.Save(bytes, ImageFormat.Jpeg);
                return bytes.ToArray();
            }
        }
    }
}
