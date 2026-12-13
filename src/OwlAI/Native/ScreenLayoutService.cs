using System.Windows;
using OwlAI.Models;

namespace OwlAI.Native;

public readonly record struct ZoneBounds(double Left, double Top, double Width, double Height);

public static class ScreenLayoutService
{
    /// <summary>
    /// Divides the screen work area into a 3x2 grid (6 zones) and returns bounds for the requested zone.
    /// </summary>
    public static ZoneBounds CalculateZoneBounds(Rect workArea, ScreenZone zone, double gap = 8.0)
    {
        if (zone == ScreenZone.Free)
        {
            return new ZoneBounds(workArea.Left + 80, workArea.Top + 60, Math.Min(820, workArea.Width - 160), Math.Min(540, workArea.Height - 120));
        }

        int index = (int)zone - 1; // 0..5
        int col = index % 3;        // 0, 1, 2
        int row = index / 3;        // 0, 1

        double cellWidth = (workArea.Width - gap * 4) / 3.0;
        double cellHeight = (workArea.Height - gap * 3) / 2.0;

        double left = workArea.Left + gap + col * (cellWidth + gap);
        double top = workArea.Top + gap + row * (cellHeight + gap);

        return new ZoneBounds(
            Math.Round(left),
            Math.Round(top),
            Math.Max(320, Math.Round(cellWidth)),
            Math.Max(240, Math.Round(cellHeight)));
    }

    public static string GetZoneLabel(ScreenZone zone) => zone switch
    {
        ScreenZone.TopLeft => "Top Left (1/6)",
        ScreenZone.TopCenter => "Top Center (2/6)",
        ScreenZone.TopRight => "Top Right (3/6)",
        ScreenZone.BottomLeft => "Bottom Left (4/6)",
        ScreenZone.BottomCenter => "Bottom Center (5/6)",
        ScreenZone.BottomRight => "Bottom Right (6/6)",
        _ => "Free"
    };
}

