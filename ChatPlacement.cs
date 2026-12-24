using System;
using System.Drawing;

namespace AdAstra;

internal static class ChatPlacement
{
    // GetWindowRect includes the invisible resize border, even at the screen origin.
    internal static bool AtCorner(Point location, Rectangle bounds, Rectangle work, int border) =>
        Near(location, bounds.Location, border) || Near(location, work.Location, border);

    private static bool Near(Point a, Point b, int border) =>
        Math.Abs((long)a.X - b.X) <= border && Math.Abs((long)a.Y - b.Y) <= border;

    internal static Point? Fit(Point saved, Size size, Rectangle work, int border)
    {
        var allowed = Rectangle.Inflate(work, border, border);
        if (!allowed.Contains(saved)) return null; // The saved monitor is no longer attached.
        return new Point(Math.Min(saved.X, Math.Max(work.Left, allowed.Right - size.Width)),
            Math.Min(saved.Y, Math.Max(work.Top, allowed.Bottom - size.Height)));
    }

    internal static Rectangle FitSize(Rectangle frame, Rectangle client, Size saved, Rectangle work, int extra)
    {
        // Fit the visible client area, not the invisible resize margins or hidden footer.
        int left = client.Left - frame.Left, right = frame.Right - client.Right;
        int bottom = frame.Bottom - client.Bottom;
        int width = Math.Min(saved.Width, work.Width + left + right);
        int height = Math.Min(saved.Height, work.Height + bottom);
        int x = Math.Clamp(frame.Left, work.Left - left, work.Right + right - width);
        int y = Math.Clamp(frame.Top, work.Top, work.Bottom + bottom - height);
        return new Rectangle(x, y, width, height + extra);
    }

    internal static Point NextToMain(Rectangle main, Size size, Rectangle work)
    {
        int x = main.Right;
        if (x + size.Width > work.Right) x = main.Left - size.Width;
        if (x < work.Left) x = work.Left + (work.Width - size.Width) / 2;
        return new Point(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - size.Width)),
            Math.Clamp(main.Top, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));
    }
}
