using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConnectionMonitor.App.ViewModels;
using ConnectionMonitor.Contracts;

namespace ConnectionMonitor.App.Services;

/// <summary>
/// Icone del tray generate a runtime: lo stesso simbolo dell'app (riquadro arrotondato con linea a impulso,
/// vedi tools/make-icon.cs) con il riquadro colorato secondo lo stato della connessione.
/// </summary>
public static class TrayIconFactory
{
    private const int Size = 32;

    /// <summary>La linea a impulso in coordinate relative (0–1), uguale a quella dell'icona dell'app.</summary>
    private static readonly Point[] Pulse =
    [
        new(0.15, 0.55), new(0.35, 0.55), new(0.44, 0.27), new(0.56, 0.77),
        new(0.65, 0.46), new(0.71, 0.55), new(0.85, 0.55),
    ];

    private static readonly Dictionary<ConnectionState, WindowIcon> Cache = [];

    public static WindowIcon For(ConnectionState state)
    {
        if (!Cache.TryGetValue(state, out var icon))
        {
            icon = Create(Palette.ForState(state));
            Cache[state] = icon;
        }

        return icon;
    }

    private static WindowIcon Create(IBrush fill)
    {
        // Il bitmap resta vivo per tutta la durata dell'app (è in cache), quindi non va disposto.
        var bitmap = new RenderTargetBitmap(new PixelSize(Size, Size));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawRectangle(fill, null, new Rect(0, 0, Size, Size), Size * 0.24, Size * 0.24);

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(Scale(Pulse[0]), isFilled: false);
                foreach (var p in Pulse.Skip(1))
                {
                    g.LineTo(Scale(p));
                }

                g.EndFigure(isClosed: false);
            }

            var pen = new Pen(Brushes.White, Size * 0.1, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, pen, geometry);
        }

        return new WindowIcon(bitmap);

        static Point Scale(Point p) => new(p.X * Size, p.Y * Size);
    }
}
