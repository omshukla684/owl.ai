using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OwlAI.Native;

public readonly record struct ScreenSnapshot(byte[] PngBytes, int Width, int Height);

public static class ScreenCaptureService
{
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;
    private const int SRCCOPY = 0x00CC0020;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(
        IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
        IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

    /// <summary>
    /// Captures the primary display as a PNG. Because Owl AI uses WDA_EXCLUDEFROMCAPTURE,
    /// Windows automatically omits Owl AI's overlay from the captured frame.
    /// </summary>
    public static ScreenSnapshot CapturePrimaryScreenPng(int maxWidth = 1600)
    {
        int screenWidth = GetSystemMetrics(SM_CXSCREEN);
        int screenHeight = GetSystemMetrics(SM_CYSCREEN);
        if (screenWidth <= 0 || screenHeight <= 0)
            throw new InvalidOperationException("Unable to query primary screen dimensions.");

        IntPtr desktopDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            desktopDc = GetDC(IntPtr.Zero);
            if (desktopDc == IntPtr.Zero)
                throw new InvalidOperationException("GetDC(desktop) failed.");

            memDc = CreateCompatibleDC(desktopDc);
            hBitmap = CreateCompatibleBitmap(desktopDc, screenWidth, screenHeight);
            oldBitmap = SelectObject(memDc, hBitmap);

            if (!BitBlt(memDc, 0, 0, screenWidth, screenHeight, desktopDc, 0, 0, SRCCOPY))
                throw new InvalidOperationException("BitBlt screen capture failed.");

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            if (source.PixelWidth > maxWidth && maxWidth > 0)
            {
                double scale = (double)maxWidth / source.PixelWidth;
                source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }

            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);

            return new ScreenSnapshot(ms.ToArray(), source.PixelWidth, source.PixelHeight);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            if (desktopDc != IntPtr.Zero)
                ReleaseDC(IntPtr.Zero, desktopDc);
        }
    }
}

