#:package System.Drawing.Common
#:property PublishAot=false
#:property TreatWarningsAsErrors=false

// Genera l'icona dell'app (src/ConnectionMonitor.App/Assets/app.ico) e un'anteprima PNG a 256 px.
// Uso, dalla cartella del progetto:  dotnet run tools/make-icon.cs
// Il disegno (riquadro arrotondato + linea a impulso) è lo stesso di TrayIconFactory nell'app.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

#pragma warning disable CA1416 // System.Drawing: lo strumento gira solo su Windows

var outDir = Path.Combine("src", "ConnectionMonitor.App", "Assets");
Directory.CreateDirectory(outDir);

int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
var pngs = sizes.Select(s => (Size: s, Png: Render(s))).ToList();

using (var ico = File.Create(Path.Combine(outDir, "app.ico")))
using (var w = new BinaryWriter(ico))
{
    // ICONDIR + una ICONDIRENTRY per dimensione, poi i PNG (formato supportato da Windows Vista in poi).
    w.Write((ushort)0);
    w.Write((ushort)1);
    w.Write((ushort)pngs.Count);
    var offset = 6 + (16 * pngs.Count);
    foreach (var (size, png) in pngs)
    {
        w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)(size >= 256 ? 0 : size));
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write((ushort)1);
        w.Write((ushort)32);
        w.Write(png.Length);
        w.Write(offset);
        offset += png.Length;
    }

    foreach (var (_, png) in pngs)
    {
        w.Write(png);
    }
}

File.WriteAllBytes(Path.Combine(outDir, "app-256.png"), pngs[^1].Png);
Console.WriteLine($"Scritto {Path.Combine(outDir, "app.ico")} ({string.Join(", ", sizes)} px)");

static byte[] Render(int size)
{
    using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(bitmap))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        // Riquadro arrotondato con sfumatura blu, dall'alto a sinistra al basso a destra.
        var inset = size <= 24 ? 0f : size * 0.03f;
        var rect = new RectangleF(inset, inset, size - (2 * inset), size - (2 * inset));
        var radius = rect.Width * 0.24f;
        using var tile = RoundedRect(rect, radius);
        using var fill = new LinearGradientBrush(rect, Color.FromArgb(0x25, 0x63, 0xEB), Color.FromArgb(0x06, 0xB6, 0xD4), 45f);
        g.FillPath(fill, tile);

        // Linea a impulso: piatta, picco in alto, picco in basso, di nuovo piatta.
        PointF[] pulse =
        [
            new(0.15f, 0.55f), new(0.35f, 0.55f), new(0.44f, 0.27f), new(0.56f, 0.77f),
            new(0.65f, 0.46f), new(0.71f, 0.55f), new(0.85f, 0.55f),
        ];
        var points = pulse.Select(p => new PointF(rect.X + (p.X * rect.Width), rect.Y + (p.Y * rect.Height))).ToArray();
        var stroke = Math.Max(1.6f, size * (size <= 24 ? 0.11f : 0.085f));
        using var pen = new Pen(Color.White, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, points);
    }

    using var stream = new MemoryStream();
    bitmap.Save(stream, ImageFormat.Png);
    return stream.ToArray();
}

static GraphicsPath RoundedRect(RectangleF r, float radius)
{
    var d = radius * 2;
    var path = new GraphicsPath();
    path.AddArc(r.X, r.Y, d, d, 180, 90);
    path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    path.CloseFigure();
    return path;
}
