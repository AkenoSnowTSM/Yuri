using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Yuri.Localization;
using Yuri.Storage;

namespace Yuri.Services.Agent;

internal sealed record WindowMatch(
    IntPtr Handle,
    string Title,
    string ProcessName,
    int ProcessId,
    bool IsMinimized,
    int Score,
    int Order);

internal sealed record ScreenCaptureResult(
    byte[]? PngData,
    int Width,
    int Height,
    int OriginalWidth,
    int OriginalHeight,
    string? Error)
{
    public bool Success => PngData is not null && Error is null;

    public static ScreenCaptureResult Fail(string error) =>
        new(null, 0, 0, 0, 0, error);
}

internal static class ScreenCaptureService
{
    public const int MaxStoredScreenshots = 20;

    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "MSCTFIME UI",
        "IME"
    };

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static bool IsSupported => OperatingSystem.IsWindows();

    public static IReadOnlyList<WindowMatch> FindWindows(string windowQuery, string processQuery)
    {
        if (!IsSupported) return Array.Empty<WindowMatch>();

        var foreground = GetForegroundWindow();
        var matches = new List<WindowMatch>();
        var order = 0;

        EnumWindows((handle, _) =>
        {
            var index = order++;
            if (!TryDescribeWindow(handle, out var candidate)) return true;

            var score = ScoreCandidate(candidate, windowQuery, processQuery);
            if (score <= 0) return true;
            if (handle == foreground) score += 5;

            matches.Add(candidate with { Score = score, Order = index });
            return true;
        }, IntPtr.Zero);

        return matches
            .OrderByDescending(match => match.Score)
            .ThenBy(match => match.Order)
            .ToList();
    }

    public static IReadOnlyList<string> GetVisibleWindowTitles(int maxCount)
    {
        if (!IsSupported || maxCount <= 0) return Array.Empty<string>();

        var titles = new List<string>();
        EnumWindows((handle, _) =>
        {
            if (titles.Count >= maxCount) return false;
            if (!TryDescribeWindow(handle, out var candidate)) return true;
            titles.Add($"{candidate.Title} ({candidate.ProcessName}.exe)");
            return true;
        }, IntPtr.Zero);

        return titles;
    }

    public static bool IsWindowAlive(IntPtr handle) =>
        IsSupported && handle != IntPtr.Zero && IsWindow(handle);

    public static bool IsWindowMinimized(IntPtr handle) =>
        IsSupported && handle != IntPtr.Zero && IsIconic(handle);

    public static ScreenCaptureResult CaptureWindow(IntPtr handle, int maxWidth, int maxHeight)
    {
        if (!IsSupported)
            return ScreenCaptureResult.Fail(Loc.T("exec.393"));

        if (!IsWindow(handle))
            return ScreenCaptureResult.Fail("window is not available");

        if (!GetWindowBounds(handle, out var frameRect, out var windowRect))
            return ScreenCaptureResult.Fail("window bounds are not available");

        var windowWidth = windowRect.Right - windowRect.Left;
        var windowHeight = windowRect.Bottom - windowRect.Top;
        if (windowWidth <= 0 || windowHeight <= 0)
            return ScreenCaptureResult.Fail("window has no visible area");

        var pixels = CaptureWithPrintWindow(handle, windowWidth, windowHeight);
        var width = windowWidth;
        var height = windowHeight;

        if (pixels is null)
        {
            var frameWidth = frameRect.Right - frameRect.Left;
            var frameHeight = frameRect.Bottom - frameRect.Top;
            if (frameWidth <= 0 || frameHeight <= 0)
            {
                frameRect = windowRect;
                frameWidth = windowWidth;
                frameHeight = windowHeight;
            }

            pixels = CaptureFromScreen(frameRect.Left, frameRect.Top, frameWidth, frameHeight);
            if (pixels is null)
                return ScreenCaptureResult.Fail("PrintWindow and BitBlt failed");

            width = frameWidth;
            height = frameHeight;
        }
        else
        {
            var cropX = frameRect.Left - windowRect.Left;
            var cropY = frameRect.Top - windowRect.Top;
            var cropWidth = frameRect.Right - frameRect.Left;
            var cropHeight = frameRect.Bottom - frameRect.Top;
            if (cropWidth > 0 && cropHeight > 0
                && cropX >= 0 && cropY >= 0
                && cropX + cropWidth <= width && cropY + cropHeight <= height
                && (cropWidth != width || cropHeight != height))
            {
                pixels = CropBgra(pixels, width, height, cropX, cropY, cropWidth, cropHeight);
                width = cropWidth;
                height = cropHeight;
            }
        }

        return FinishCapture(pixels, width, height, maxWidth, maxHeight);
    }

    public static ScreenCaptureResult CaptureScreen(int maxWidth, int maxHeight)
    {
        if (!IsSupported)
            return ScreenCaptureResult.Fail(Loc.T("exec.393"));

        var width = GetSystemMetrics(SM_CXSCREEN);
        var height = GetSystemMetrics(SM_CYSCREEN);
        if (width <= 0 || height <= 0)
            return ScreenCaptureResult.Fail("screen size is not available");

        var pixels = CaptureFromScreen(0, 0, width, height);
        if (pixels is null)
            return ScreenCaptureResult.Fail("BitBlt failed");

        return FinishCapture(pixels, width, height, maxWidth, maxHeight);
    }

    public static string SaveScreenshot(byte[] pngData, string prefix)
    {
        var directory = AppPaths.ScreenshotsDirectory;
        Directory.CreateDirectory(directory);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var path = Path.Combine(directory, $"{prefix}-{stamp}-{suffix}.png");
        File.WriteAllBytes(path, pngData);
        PruneScreenshots(directory, MaxStoredScreenshots);
        return path;
    }

    public static bool IsScreenshotPath(string fullPath)
    {
        try
        {
            var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.ScreenshotsDirectory));
            var path = Path.GetFullPath(fullPath);
            if (!path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;
            return string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static ScreenCaptureResult FinishCapture(byte[] pixels, int width, int height, int maxWidth, int maxHeight)
    {
        ForceOpaque(pixels);

        var originalWidth = width;
        var originalHeight = height;
        var (targetWidth, targetHeight) = FitWithin(width, height, maxWidth, maxHeight);
        if (targetWidth != width || targetHeight != height)
        {
            pixels = ResizeBgra(pixels, width, height, targetWidth, targetHeight);
            width = targetWidth;
            height = targetHeight;
        }

        var png = EncodePng(pixels, width, height);
        return new ScreenCaptureResult(png, width, height, originalWidth, originalHeight, null);
    }

    private static bool TryDescribeWindow(IntPtr handle, out WindowMatch match)
    {
        match = null!;
        if (!IsWindowVisible(handle)) return false;
        if (IsCloaked(handle)) return false;

        var exStyle = GetWindowLong(handle, GWL_EXSTYLE);
        if ((exStyle & WS_EX_TOOLWINDOW) != 0) return false;

        if (IgnoredWindowClasses.Contains(GetClassName(handle))) return false;

        var title = GetWindowTitle(handle);
        if (title.Length == 0) return false;

        if (!GetWindowRect(handle, out var rect)) return false;
        if (rect.Right - rect.Left < 1 || rect.Bottom - rect.Top < 1) return false;

        GetWindowThreadProcessId(handle, out var processId);
        var processName = GetProcessName((int)processId);
        if (processName.Length == 0) return false;

        match = new WindowMatch(handle, title, processName, (int)processId, IsIconic(handle), 0, 0);
        return true;
    }

    private static int ScoreCandidate(WindowMatch candidate, string windowQuery, string processQuery)
    {
        var processFilter = NormalizeProcessName(processQuery);
        if (processFilter.Length > 0
            && !string.Equals(candidate.ProcessName, processFilter, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var query = windowQuery.Trim();
        if (query.Length == 0)
            return 60;

        var score = 0;
        if (string.Equals(candidate.Title, query, StringComparison.OrdinalIgnoreCase))
            score = 100;
        else if (candidate.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            score = 80;
        else if (candidate.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            score = 60;

        var normalizedQuery = NormalizeProcessName(query);
        if (normalizedQuery.Length > 0)
        {
            if (string.Equals(candidate.ProcessName, normalizedQuery, StringComparison.OrdinalIgnoreCase))
                score = Math.Max(score, 70);
            else if (candidate.ProcessName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                score = Math.Max(score, 50);
        }

        return score;
    }

    private static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var trimmed = name.Trim().Trim('"');
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed.Trim();
    }

    private static bool IsCloaked(IntPtr handle)
    {
        try
        {
            var result = DwmGetWindowAttributeInt(handle, DWMWA_CLOAKED, out var cloaked, sizeof(int));
            return result == 0 && cloaked != 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool GetWindowBounds(IntPtr handle, out RECT frame, out RECT window)
    {
        frame = default;
        if (!GetWindowRect(handle, out window)) return false;

        frame = window;
        try
        {
            if (DwmGetWindowAttributeRect(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var dwm, Marshal.SizeOf<RECT>()) == 0
                && dwm.Right > dwm.Left && dwm.Bottom > dwm.Top)
            {
                frame = dwm;
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return true;
    }

    private static string GetWindowTitle(IntPtr handle)
    {
        var length = GetWindowTextLength(handle);
        if (length <= 0) return "";

        var builder = new StringBuilder(length + 1);
        var copied = GetWindowText(handle, builder, builder.Capacity);
        return copied > 0 ? builder.ToString(0, copied).Trim() : "";
    }

    private static string GetClassName(IntPtr handle)
    {
        var builder = new StringBuilder(256);
        var length = GetClassNameCore(handle, builder, builder.Capacity);
        return length > 0 ? builder.ToString(0, length) : "";
    }

    private static string GetProcessName(int processId)
    {
        if (processId <= 0) return "";

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return "";
        }
    }

    private static byte[]? CaptureWithPrintWindow(IntPtr handle, int width, int height)
    {
        var hdcWindow = GetWindowDC(handle);
        if (hdcWindow == IntPtr.Zero) return null;

        var hdcMem = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;
        try
        {
            hdcMem = CreateCompatibleDC(hdcWindow);
            if (hdcMem == IntPtr.Zero) return null;

            hBitmap = CreateCompatibleBitmap(hdcWindow, width, height);
            if (hBitmap == IntPtr.Zero) return null;

            oldBitmap = SelectObject(hdcMem, hBitmap);
            if (oldBitmap == IntPtr.Zero) return null;

            var ok = PrintWindow(handle, hdcMem, PW_RENDERFULLCONTENT);
            if (!ok)
                ok = PrintWindow(handle, hdcMem, 0);

            // GetDIBits requires the bitmap to be deselected from the device context.
            SelectObject(hdcMem, oldBitmap);
            oldBitmap = IntPtr.Zero;

            return ok ? ReadBitmapPixels(hdcWindow, hBitmap, width, height) : null;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && hdcMem != IntPtr.Zero)
                SelectObject(hdcMem, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero)
                DeleteDC(hdcMem);
            ReleaseDC(handle, hdcWindow);
        }
    }

    private static byte[]? CaptureFromScreen(int x, int y, int width, int height)
    {
        var hdcScreen = GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero) return null;

        var hdcMem = IntPtr.Zero;
        var hBitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;
        try
        {
            hdcMem = CreateCompatibleDC(hdcScreen);
            if (hdcMem == IntPtr.Zero) return null;

            hBitmap = CreateCompatibleBitmap(hdcScreen, width, height);
            if (hBitmap == IntPtr.Zero) return null;

            oldBitmap = SelectObject(hdcMem, hBitmap);
            if (oldBitmap == IntPtr.Zero) return null;

            var ok = BitBlt(hdcMem, 0, 0, width, height, hdcScreen, x, y, SRCCOPY | CAPTUREBLT);

            SelectObject(hdcMem, oldBitmap);
            oldBitmap = IntPtr.Zero;

            return ok ? ReadBitmapPixels(hdcScreen, hBitmap, width, height) : null;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && hdcMem != IntPtr.Zero)
                SelectObject(hdcMem, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero)
                DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static byte[]? ReadBitmapPixels(IntPtr hdc, IntPtr hBitmap, int width, int height)
    {
        var info = new BITMAPINFO();
        info.bmiHeader.biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>();
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB;

        var pixels = new byte[width * height * 4];
        var lines = GetDIBits(hdc, hBitmap, 0, (uint)height, pixels, ref info, DIB_RGB_COLORS);
        return lines == height ? pixels : null;
    }

    private static byte[] CropBgra(byte[] source, int sourceWidth, int sourceHeight, int x, int y, int width, int height)
    {
        var sourceStride = sourceWidth * 4;
        var targetStride = width * 4;
        var result = new byte[targetStride * height];
        for (var row = 0; row < height; row++)
        {
            Buffer.BlockCopy(
                source,
                (y + row) * sourceStride + x * 4,
                result,
                row * targetStride,
                targetStride);
        }

        return result;
    }

    private static void ForceOpaque(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
            pixels[i] = 255;
    }

    private static (int Width, int Height) FitWithin(int width, int height, int maxWidth, int maxHeight)
    {
        if (width <= maxWidth && height <= maxHeight) return (width, height);

        var scale = Math.Min((double)maxWidth / width, (double)maxHeight / height);
        var scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        return (Math.Min(scaledWidth, maxWidth), Math.Min(scaledHeight, maxHeight));
    }

    private static byte[] ResizeBgra(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        var result = new byte[width * height * 4];
        var xRatio = (double)sourceWidth / width;
        var yRatio = (double)sourceHeight / height;

        for (var y = 0; y < height; y++)
        {
            var sourceY = y * yRatio;
            var y0 = Math.Min((int)sourceY, sourceHeight - 1);
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = sourceY - y0;
            var row0 = y0 * sourceWidth * 4;
            var row1 = y1 * sourceWidth * 4;
            var targetRow = y * width * 4;

            for (var x = 0; x < width; x++)
            {
                var sourceX = x * xRatio;
                var x0 = Math.Min((int)sourceX, sourceWidth - 1);
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = sourceX - x0;

                var i00 = row0 + x0 * 4;
                var i10 = row0 + x1 * 4;
                var i01 = row1 + x0 * 4;
                var i11 = row1 + x1 * 4;

                var w00 = (1 - fx) * (1 - fy);
                var w10 = fx * (1 - fy);
                var w01 = (1 - fx) * fy;
                var w11 = fx * fy;

                var target = targetRow + x * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = source[i00 + channel] * w00
                                + source[i10 + channel] * w10
                                + source[i01 + channel] * w01
                                + source[i11 + channel] * w11;
                    result[target + channel] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                }

                result[target + 3] = 255;
            }
        }

        return result;
    }

    private static byte[] EncodePng(byte[] bgra, int width, int height)
    {
        var stride = width * 4;
        var rowLength = 1 + width * 3;
        var raw = new byte[height * rowLength];
        var position = 0;
        for (var y = 0; y < height; y++)
        {
            raw[position++] = 0;
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var pixel = row + x * 4;
                raw[position++] = bgra[pixel + 2];
                raw[position++] = bgra[pixel + 1];
                raw[position++] = bgra[pixel];
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        var header = new byte[13];
        WriteUInt32(header, 0, (uint)width);
        WriteUInt32(header, 4, (uint)height);
        header[8] = 8;
        header[9] = 2;
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;

        using var png = new MemoryStream();
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var typeBytes = Encoding.ASCII.GetBytes(type);
        WriteUInt32(stream, (uint)data.Length);
        stream.Write(typeBytes);
        stream.Write(data);
        WriteUInt32(stream, ComputeCrc(typeBytes, data));
    }

    private static void WriteUInt32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var current = index;
            for (var bit = 0; bit < 8; bit++)
                current = (current & 1) != 0 ? 0xEDB88320u ^ (current >> 1) : current >> 1;
            table[index] = current;
        }

        return table;
    }

    private static uint ComputeCrc(byte[] type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in type)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void PruneScreenshots(string directory, int maxFiles)
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles("*.png");
            if (files.Length <= maxFiles) return;

            foreach (var file in files.OrderByDescending(file => file.LastWriteTimeUtc).Skip(maxFiles))
            {
                try
                {
                    file.Delete();
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassNameCore(IntPtr handle, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr handle, int index);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr handle, IntPtr hdc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr handle, IntPtr hdc, uint flags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr gdiObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr destination,
        int x,
        int y,
        int width,
        int height,
        IntPtr source,
        int sourceX,
        int sourceY,
        uint operation);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hBitmap,
        uint startScan,
        uint scanLines,
        [Out] byte[] bits,
        ref BITMAPINFO info,
        uint usage);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeRect(
        IntPtr handle,
        int attribute,
        out RECT value,
        int size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(
        IntPtr handle,
        int attribute,
        out int value,
        int size);
}
