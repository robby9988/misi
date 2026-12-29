using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.Multimodal;

/// <summary>2D integer point in overlay-local or virtual-desktop pixel coordinates.</summary>
public readonly record struct SnapPoint(int X, int Y);

/// <summary>Normalized integer rectangle (Width >= 0, Height >= 0).</summary>
public readonly record struct SnapRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static SnapRect FromPoints(SnapPoint a, SnapPoint b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        var right = Math.Max(a.X, b.X);
        var bottom = Math.Max(a.Y, b.Y);
        return new SnapRect(left, top, right - left, bottom - top);
    }

    public SnapRect ClampTo(int maxWidth, int maxHeight)
    {
        if (maxWidth <= 0 || maxHeight <= 0) return new SnapRect(0, 0, 0, 0);
        var x1 = Math.Clamp(X, 0, maxWidth);
        var y1 = Math.Clamp(Y, 0, maxHeight);
        var x2 = Math.Clamp(Right, 0, maxWidth);
        var y2 = Math.Clamp(Bottom, 0, maxHeight);
        return new SnapRect(x1, y1, Math.Max(0, x2 - x1), Math.Max(0, y2 - y1));
    }
}

/// <summary>BGRA8 color for annotation rendering.</summary>
public readonly record struct SnapColor(byte R, byte G, byte B, byte A = 255)
{
    public static readonly SnapColor Red = new(239, 68, 68, 255);
    public static readonly SnapColor HighlightYellow = new(250, 204, 21, 110);
}

/// <summary>Supported annotation primitives on the frozen-screen Snap overlay.</summary>
public enum SnapToolKind
{
    Select,
    Rectangle,
    Arrow,
    Pen,
    Highlight,
    Mosaic,
}

/// <summary>Immutable annotation primitive stored in the undo/redo stack.</summary>
public sealed record SnapAnnotation(
    SnapToolKind Kind,
    SnapColor Color,
    int Thickness,
    IReadOnlyList<SnapPoint> Points)
{
    public SnapRect BoundingRect
    {
        get
        {
            if (Points.Count == 0) return new SnapRect(0, 0, 0, 0);
            int minX = Points[0].X, maxX = Points[0].X;
            int minY = Points[0].Y, maxY = Points[0].Y;
            for (int i = 1; i < Points.Count; i++)
            {
                if (Points[i].X < minX) minX = Points[i].X;
                if (Points[i].X > maxX) maxX = Points[i].X;
                if (Points[i].Y < minY) minY = Points[i].Y;
                if (Points[i].Y > maxY) maxY = Points[i].Y;
            }
            return new SnapRect(minX, minY, maxX - minX, maxY - minY);
        }
    }
}

/// <summary>Maps between Windows virtual desktop coordinates (which may be negative on multi-monitor setups) and 0-based image pixels.</summary>
public sealed record VirtualDesktopMapper(int VirtualLeft, int VirtualTop, int VirtualWidth, int VirtualHeight)
{
    public SnapPoint ScreenToImage(SnapPoint screenPoint) =>
        new(
            Math.Clamp(screenPoint.X - VirtualLeft, 0, Math.Max(0, VirtualWidth - 1)),
            Math.Clamp(screenPoint.Y - VirtualTop, 0, Math.Max(0, VirtualHeight - 1)));

    public SnapPoint ImageToScreen(SnapPoint imagePoint) =>
        new(imagePoint.X + VirtualLeft, imagePoint.Y + VirtualTop);

    public SnapRect ScreenRectToImageRect(SnapRect screenRect)
    {
        var shifted = new SnapRect(
            screenRect.X - VirtualLeft,
            screenRect.Y - VirtualTop,
            screenRect.Width,
            screenRect.Height);
        return shifted.ClampTo(VirtualWidth, VirtualHeight);
    }
}

/// <summary>Manages Snap selection rectangle, annotation list, and undo/redo history.</summary>
public sealed class SnapAnnotationSession
{
    private readonly List<SnapAnnotation> _annotations = [];
    private readonly Stack<SnapAnnotation> _redoStack = new();

    public SnapAnnotationSession(int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0) throw new ArgumentOutOfRangeException(nameof(imageWidth));
        if (imageHeight <= 0) throw new ArgumentOutOfRangeException(nameof(imageHeight));
        ImageWidth = imageWidth;
        ImageHeight = imageHeight;
        Selection = new SnapRect(0, 0, imageWidth, imageHeight);
    }

    public int ImageWidth { get; }
    public int ImageHeight { get; }
    public SnapRect Selection { get; private set; }
    public IReadOnlyList<SnapAnnotation> Annotations => _annotations;
    public bool CanUndo => _annotations.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public void SetSelection(SnapPoint start, SnapPoint end)
    {
        var rect = SnapRect.FromPoints(start, end).ClampTo(ImageWidth, ImageHeight);
        if (rect.Width >= 4 && rect.Height >= 4)
        {
            Selection = rect;
        }
    }

    public void ResetSelection()
    {
        Selection = new SnapRect(0, 0, ImageWidth, ImageHeight);
    }

    public void AddAnnotation(SnapAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.Kind == SnapToolKind.Select || annotation.Points.Count == 0) return;
        _annotations.Add(annotation);
        _redoStack.Clear();
    }

    public bool Undo()
    {
        if (_annotations.Count == 0) return false;
        var last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        _redoStack.Push(last);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        _annotations.Add(_redoStack.Pop());
        return true;
    }

    public void ClearAnnotations()
    {
        _annotations.Clear();
        _redoStack.Clear();
    }
}

/// <summary>
/// Pure-C# BGRA32 image buffer supporting cropping, annotation rasterization
/// (Rectangle, Arrow, Pen, Highlight, Mosaic), and standards-compliant PNG encoding.
/// </summary>
public sealed class SnapImageBuffer
{
    public const int MaxDimension = 16_384;
    public const int MaxPngBytes = 32 * 1024 * 1024;

    private static readonly uint[] CrcTable = BuildCrcTable();

    public SnapImageBuffer(int width, int height, byte[] bgraPixels)
    {
        if (width <= 0 || width > MaxDimension) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0 || height > MaxDimension) throw new ArgumentOutOfRangeException(nameof(height));
        ArgumentNullException.ThrowIfNull(bgraPixels);
        long expected = (long)width * height * 4;
        if (bgraPixels.Length != expected)
        {
            throw new ArgumentException($"Expected {expected} BGRA bytes, got {bgraPixels.Length}.", nameof(bgraPixels));
        }

        Width = width;
        Height = height;
        Pixels = bgraPixels;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public SnapImageBuffer Crop(SnapRect rect)
    {
        var clamped = rect.ClampTo(Width, Height);
        if (clamped.IsEmpty)
        {
            throw new ArgumentException("Crop rectangle is empty after clamping to image bounds.", nameof(rect));
        }

        var output = new byte[clamped.Width * clamped.Height * 4];
        int srcStride = Width * 4;
        int dstStride = clamped.Width * 4;
        for (int y = 0; y < clamped.Height; y++)
        {
            Buffer.BlockCopy(
                Pixels,
                (clamped.Y + y) * srcStride + clamped.X * 4,
                output,
                y * dstStride,
                dstStride);
        }

        return new SnapImageBuffer(clamped.Width, clamped.Height, output);
    }

    public SnapImageBuffer RenderCroppedWithAnnotations(SnapRect cropRect, IReadOnlyList<SnapAnnotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(annotations);
        var cropped = Crop(cropRect);
        var clamped = cropRect.ClampTo(Width, Height);
        foreach (var item in annotations)
        {
            cropped.DrawAnnotation(item, clamped.X, clamped.Y);
        }
        return cropped;
    }

    public void DrawAnnotation(SnapAnnotation annotation, int offsetX = 0, int offsetY = 0)
    {
        if (annotation.Points.Count == 0) return;
        int thickness = Math.Clamp(annotation.Thickness, 1, 48);

        switch (annotation.Kind)
        {
            case SnapToolKind.Rectangle when annotation.Points.Count >= 2:
            {
                var r = SnapRect.FromPoints(
                    new SnapPoint(annotation.Points[0].X - offsetX, annotation.Points[0].Y - offsetY),
                    new SnapPoint(annotation.Points[^1].X - offsetX, annotation.Points[^1].Y - offsetY));
                DrawRectOutline(r, annotation.Color, thickness);
                break;
            }
            case SnapToolKind.Highlight when annotation.Points.Count >= 2:
            {
                var r = SnapRect.FromPoints(
                    new SnapPoint(annotation.Points[0].X - offsetX, annotation.Points[0].Y - offsetY),
                    new SnapPoint(annotation.Points[^1].X - offsetX, annotation.Points[^1].Y - offsetY));
                FillRectAlpha(r, annotation.Color);
                break;
            }
            case SnapToolKind.Mosaic when annotation.Points.Count >= 2:
            {
                var r = SnapRect.FromPoints(
                    new SnapPoint(annotation.Points[0].X - offsetX, annotation.Points[0].Y - offsetY),
                    new SnapPoint(annotation.Points[^1].X - offsetX, annotation.Points[^1].Y - offsetY));
                ApplyMosaic(r, Math.Max(6, thickness * 3));
                break;
            }
            case SnapToolKind.Arrow when annotation.Points.Count >= 2:
            {
                var start = new SnapPoint(annotation.Points[0].X - offsetX, annotation.Points[0].Y - offsetY);
                var end = new SnapPoint(annotation.Points[^1].X - offsetX, annotation.Points[^1].Y - offsetY);
                DrawLine(start, end, annotation.Color, thickness);
                DrawArrowHead(start, end, annotation.Color, thickness);
                break;
            }
            case SnapToolKind.Pen:
            {
                if (annotation.Points.Count == 1)
                {
                    var p = new SnapPoint(annotation.Points[0].X - offsetX, annotation.Points[0].Y - offsetY);
                    DrawDisk(p.X, p.Y, Math.Max(1, thickness / 2), annotation.Color);
                }
                else
                {
                    for (int i = 1; i < annotation.Points.Count; i++)
                    {
                        var a = new SnapPoint(annotation.Points[i - 1].X - offsetX, annotation.Points[i - 1].Y - offsetY);
                        var b = new SnapPoint(annotation.Points[i].X - offsetX, annotation.Points[i].Y - offsetY);
                        DrawLine(a, b, annotation.Color, thickness);
                    }
                }
                break;
            }
        }
    }

    /// <summary>Encodes this BGRA32 buffer into a valid RGBA PNG byte array.</summary>
    public byte[] EncodePng()
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        // IHDR: width(4), height(4), bitDepth=8, colorType=6 (RGBA), compression=0, filter=0, interlace=0
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[0..4], Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..8], Height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(ms, "IHDR"u8, ihdr);

        // IDAT: zlib-compressed scanlines with filter byte 0 per row
        byte[] compressed;
        using (var zms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zms, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + Width * 4];
                row[0] = 0; // Filter None
                int srcStride = Width * 4;
                for (int y = 0; y < Height; y++)
                {
                    int srcOffset = y * srcStride;
                    for (int x = 0; x < Width; x++)
                    {
                        int s = srcOffset + x * 4;
                        int d = 1 + x * 4;
                        row[d] = Pixels[s + 2];     // R
                        row[d + 1] = Pixels[s + 1]; // G
                        row[d + 2] = Pixels[s];     // B
                        row[d + 3] = Pixels[s + 3]; // A
                    }
                    zlib.Write(row, 0, row.Length);
                }
            }
            compressed = zms.ToArray();
        }

        WriteChunk(ms, "IDAT"u8, compressed);
        WriteChunk(ms, "IEND"u8, ReadOnlySpan<byte>.Empty);

        var bytes = ms.ToArray();
        if (bytes.Length == 0 || bytes.Length > MaxPngBytes)
        {
            throw new InvalidOperationException($"Encoded PNG size ({bytes.Length} bytes) exceeds allowed limit.");
        }
        return bytes;
    }

    private void DrawRectOutline(SnapRect rect, SnapColor color, int thickness)
    {
        if (rect.IsEmpty) return;
        for (int t = 0; t < thickness; t++)
        {
            int x1 = rect.X + t;
            int y1 = rect.Y + t;
            int x2 = rect.Right - 1 - t;
            int y2 = rect.Bottom - 1 - t;
            if (x1 > x2 || y1 > y2) break;
            for (int x = x1; x <= x2; x++)
            {
                BlendPixel(x, y1, color);
                BlendPixel(x, y2, color);
            }
            for (int y = y1; y <= y2; y++)
            {
                BlendPixel(x1, y, color);
                BlendPixel(x2, y, color);
            }
        }
    }

    private void FillRectAlpha(SnapRect rect, SnapColor color)
    {
        var clamped = rect.ClampTo(Width, Height);
        if (clamped.IsEmpty) return;
        for (int y = clamped.Y; y < clamped.Bottom; y++)
        {
            for (int x = clamped.X; x < clamped.Right; x++)
            {
                BlendPixel(x, y, color);
            }
        }
    }

    private void ApplyMosaic(SnapRect rect, int blockSize)
    {
        var clamped = rect.ClampTo(Width, Height);
        if (clamped.IsEmpty) return;
        blockSize = Math.Max(2, blockSize);

        for (int by = clamped.Y; by < clamped.Bottom; by += blockSize)
        {
            int bh = Math.Min(blockSize, clamped.Bottom - by);
            for (int bx = clamped.X; bx < clamped.Right; bx += blockSize)
            {
                int bw = Math.Min(blockSize, clamped.Right - bx);
                long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                int count = bw * bh;
                for (int y = by; y < by + bh; y++)
                {
                    int rowOffset = y * Width * 4;
                    for (int x = bx; x < bx + bw; x++)
                    {
                        int idx = rowOffset + x * 4;
                        sumB += Pixels[idx];
                        sumG += Pixels[idx + 1];
                        sumR += Pixels[idx + 2];
                        sumA += Pixels[idx + 3];
                    }
                }

                byte avgB = (byte)(sumB / count);
                byte avgG = (byte)(sumG / count);
                byte avgR = (byte)(sumR / count);
                byte avgA = (byte)(sumA / count);

                for (int y = by; y < by + bh; y++)
                {
                    int rowOffset = y * Width * 4;
                    for (int x = bx; x < bx + bw; x++)
                    {
                        int idx = rowOffset + x * 4;
                        Pixels[idx] = avgB;
                        Pixels[idx + 1] = avgG;
                        Pixels[idx + 2] = avgR;
                        Pixels[idx + 3] = avgA;
                    }
                }
            }
        }
    }

    private void DrawLine(SnapPoint a, SnapPoint b, SnapColor color, int thickness)
    {
        int x0 = a.X, y0 = a.Y, x1 = b.X, y1 = b.Y;
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        int radius = Math.Max(0, thickness / 2);

        while (true)
        {
            if (radius == 0) BlendPixel(x0, y0, color);
            else DrawDisk(x0, y0, radius, color);

            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    private void DrawArrowHead(SnapPoint start, SnapPoint end, SnapColor color, int thickness)
    {
        double angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        double headLength = Math.Max(12, thickness * 4.5);
        const double spread = Math.PI / 6.0;

        var left = new SnapPoint(
            (int)Math.Round(end.X - headLength * Math.Cos(angle - spread)),
            (int)Math.Round(end.Y - headLength * Math.Sin(angle - spread)));
        var right = new SnapPoint(
            (int)Math.Round(end.X - headLength * Math.Cos(angle + spread)),
            (int)Math.Round(end.Y - headLength * Math.Sin(angle + spread)));

        DrawLine(end, left, color, thickness);
        DrawLine(end, right, color, thickness);
    }

    private void DrawDisk(int cx, int cy, int radius, SnapColor color)
    {
        int r2 = radius * radius;
        for (int dy = -radius; dy <= radius; dy++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy <= r2)
                {
                    BlendPixel(cx + dx, cy + dy, color);
                }
            }
        }
    }

    private void BlendPixel(int x, int y, SnapColor color)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int idx = (y * Width + x) * 4;
        if (color.A == 255)
        {
            Pixels[idx] = color.B;
            Pixels[idx + 1] = color.G;
            Pixels[idx + 2] = color.R;
            Pixels[idx + 3] = 255;
            return;
        }

        if (color.A == 0) return;
        int alpha = color.A;
        int inv = 255 - alpha;
        Pixels[idx] = (byte)((color.B * alpha + Pixels[idx] * inv) / 255);
        Pixels[idx + 1] = (byte)((color.G * alpha + Pixels[idx + 1] * inv) / 255);
        Pixels[idx + 2] = (byte)((color.R * alpha + Pixels[idx + 2] * inv) / 255);
        Pixels[idx + 3] = 255;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        if (!data.IsEmpty) stream.Write(data);

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type);
        crc = UpdateCrc(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}

/// <summary>Safe filename formatting and temp-directory cleanup helpers for Snap PNG outputs.</summary>
public static partial class SnapFileHelper
{
    private const string TempFolderName = "SnapTemp";

    [GeneratedRegex(@"^snap-\d{8}-\d{6}(?:-[0-9a-f]{4})?\.png$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeSnapFileRegex();

    public static string FormatFileName(DateTime timestamp, string? uniqueSuffix = null)
    {
        var baseName = $"snap-{timestamp:yyyyMMdd-HHmmss}";
        if (!string.IsNullOrWhiteSpace(uniqueSuffix))
        {
            var clean = new string(uniqueSuffix.ToLowerInvariant().Where(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')).Take(4).ToArray());
            if (clean.Length == 4) return $"{baseName}-{clean}.png";
        }
        return $"{baseName}.png";
    }

    public static bool IsSafeSnapFileName(string? fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && SafeSnapFileRegex().IsMatch(fileName);

    public static string SaveTempPng(string profileDirectory, byte[] pngBytes, DateTime? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(pngBytes);
        if (pngBytes.Length == 0 || pngBytes.Length > SnapImageBuffer.MaxPngBytes)
        {
            throw new ArgumentException("PNG payload is empty or exceeds maximum allowed size.", nameof(pngBytes));
        }

        var dir = Path.Combine(profileDirectory, TempFolderName);
        Directory.CreateDirectory(dir);
        var fileName = FormatFileName(now ?? DateTime.Now, Guid.NewGuid().ToString("N")[..4]);
        var fullPath = Path.Combine(dir, fileName);
        File.WriteAllBytes(fullPath, pngBytes);
        return fullPath;
    }

    public static int PruneStaleTempFiles(string profileDirectory, TimeSpan maxAge, int maxFilesToKeep = 30, DateTime? utcNow = null)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) return 0;
        var dir = Path.Combine(profileDirectory, TempFolderName);
        if (!Directory.Exists(dir)) return 0;

        var cutoff = (utcNow ?? DateTime.UtcNow) - maxAge;
        var files = Directory.EnumerateFiles(dir, "snap-*.png")
            .Select(path => new FileInfo(path))
            .Where(fi => IsSafeSnapFileName(fi.Name))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .ToList();

        int deleted = 0;
        for (int i = 0; i < files.Count; i++)
        {
            if (i >= maxFilesToKeep || files[i].LastWriteTimeUtc < cutoff)
            {
                try
                {
                    files[i].Delete();
                    deleted++;
                }
                catch { /* best-effort cleanup */ }
            }
        }
        return deleted;
    }
}
