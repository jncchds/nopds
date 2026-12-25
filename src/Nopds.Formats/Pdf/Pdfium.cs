using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Nopds.Formats.Pdf;

/// <summary>
/// The few PDFium calls needed for metadata and covers. PDFium is not thread-safe, so one call runs at a time.
/// Without the native library (it ships for Linux) everything returns null.
/// </summary>
internal static unsafe partial class Pdfium
{
    private const string Lib = "pdfium";
    private const int MaxMetaBytes = 64 * 1024;
    private const int BitmapBgrx = 3;
    private const int RenderAnnotations = 0x01;
    private const int RenderDone = 2;

    private static readonly Lock Gate = new();
    private static bool _ready;
    private static bool _missing;

    /// <summary>Values of the document information dictionary; null when the document cannot be opened (broken, password).</summary>
    public static Dictionary<string, string>? ReadInfo(Stream stream, long maxBytes, TimeSpan maxTime, params ReadOnlySpan<string> tags)
    {
        var names = tags.ToArray();
        return WithDocument(stream, maxBytes, maxTime, (document, _) =>
        {
            var info = new Dictionary<string, string>();
            foreach (var tag in names)
            {
                var size = (long)FPDF_GetMetaText(document, tag, null, default).Value;
                if (size is <= 2 or > MaxMetaBytes)
                {
                    continue;
                }

                var buffer = new byte[size];
                fixed (byte* p = buffer)
                {
                    FPDF_GetMetaText(document, tag, p, new CULong((nuint)size));
                }

                info[tag] = System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size - 2);
            }

            return info;
        });
    }

    /// <summary>Page 1 as a JPEG that fits the given size; null when it cannot be rendered within the limits.</summary>
    public static byte[]? RenderFirstPage(Stream stream, int maxWidth, int maxHeight, long maxBytes, TimeSpan maxTime) =>
        WithDocument(stream, maxBytes, maxTime, (document, source) =>
        {
            var page = FPDF_LoadPage(document, 0);
            if (page == 0)
            {
                return null;
            }

            try
            {
                var (width, height) = (FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page));
                if (!(width > 0 && height > 0 && float.IsFinite(width) && float.IsFinite(height)))
                {
                    return null;
                }

                var scale = Math.Min(maxWidth / width, maxHeight / height);
                using var bitmap = new SKBitmap(new SKImageInfo(
                    Math.Clamp((int)MathF.Round(width * scale), 1, maxWidth), Math.Clamp((int)MathF.Round(height * scale), 1, maxHeight),
                    SKColorType.Bgra8888, SKAlphaType.Opaque));
                if (!Render(page, bitmap, source))
                {
                    return null;
                }

                using var image = SKImage.FromBitmap(bitmap);
                using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 85);
                return encoded?.ToArray();
            }
            finally
            {
                FPDF_ClosePage(page);
            }
        });

    private static bool Render(nint page, SKBitmap bitmap, PdfSource source)
    {
        var target = FPDFBitmap_CreateEx(bitmap.Width, bitmap.Height, BitmapBgrx, bitmap.GetPixels(), bitmap.RowBytes);
        if (target == 0)
        {
            return false;
        }

        try
        {
            FPDFBitmap_FillRect(target, 0, 0, bitmap.Width, bitmap.Height, new CULong(0xFFFFFFFF));
            var deadline = source.Deadline;
            var pause = new Pause { Version = 1, NeedToPauseNow = &NeedToPauseNow, User = &deadline };
            var status = FPDF_RenderPageBitmap_Start(target, page, 0, 0, bitmap.Width, bitmap.Height, 0, RenderAnnotations, &pause);
            FPDF_RenderPage_Close(page);
            return status == RenderDone;
        }
        finally
        {
            FPDFBitmap_Destroy(target);
        }
    }

    private static T? WithDocument<T>(Stream stream, long maxBytes, TimeSpan maxTime, Func<nint, PdfSource, T?> use)
        where T : class
    {
        lock (Gate)
        {
            if (!Ready())
            {
                return null;
            }

            // The time limit starts here, after waiting for other documents.
            var source = new PdfSource(stream, maxBytes, maxTime);
            var handle = GCHandle.Alloc(source);
            try
            {
                var access = new FileAccess { Length = new CULong((nuint)source.Length), GetBlock = &GetBlock, Param = (void*)GCHandle.ToIntPtr(handle) };
                var document = source.Length == 0 ? 0 : FPDF_LoadCustomDocument(&access, null);
                T? result = null;
                if (document != 0)
                {
                    try
                    {
                        result = use(document, source);
                    }
                    finally
                    {
                        FPDF_CloseDocument(document);
                    }
                }

                return source.Error is not null ? throw new IOException(source.Error.Message, source.Error) : source.Exhausted ? null : result;
            }
            finally
            {
                handle.Free();
            }
        }
    }

    private static bool Ready()
    {
        if (_ready || _missing)
        {
            return _ready;
        }

        try
        {
            FPDF_InitLibrary();
            _ready = true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _missing = true;
        }

        return _ready;
    }

    // Exceptions must not cross into native code.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBlock(void* param, CULong position, byte* buffer, CULong size)
    {
        try
        {
            var source = (PdfSource)GCHandle.FromIntPtr((nint)param).Target!;
            return source.Read(checked((long)position.Value), new Span<byte>(buffer, checked((int)size.Value))) ? 1 : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NeedToPauseNow(Pause* pause) => Environment.TickCount64 > *(long*)pause->User ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAccess
    {
        public CULong Length;
        public delegate* unmanaged[Cdecl]<void*, CULong, byte*, CULong, int> GetBlock;
        public void* Param;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pause
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<Pause*, int> NeedToPauseNow;
        public void* User;
    }

    [LibraryImport(Lib)]
    private static partial void FPDF_InitLibrary();

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint FPDF_LoadCustomDocument(FileAccess* access, string? password);

    [LibraryImport(Lib)]
    private static partial void FPDF_CloseDocument(nint document);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial CULong FPDF_GetMetaText(nint document, string tag, void* buffer, CULong length);

    [LibraryImport(Lib)]
    private static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport(Lib)]
    private static partial void FPDF_ClosePage(nint page);

    [LibraryImport(Lib)]
    private static partial float FPDF_GetPageWidthF(nint page);

    [LibraryImport(Lib)]
    private static partial float FPDF_GetPageHeightF(nint page);

    [LibraryImport(Lib)]
    private static partial nint FPDFBitmap_CreateEx(int width, int height, int format, nint firstScan, int stride);

    [LibraryImport(Lib)]
    private static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, CULong color);

    [LibraryImport(Lib)]
    private static partial void FPDFBitmap_Destroy(nint bitmap);

    [LibraryImport(Lib)]
    private static partial int FPDF_RenderPageBitmap_Start(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags, Pause* pause);

    [LibraryImport(Lib)]
    private static partial void FPDF_RenderPage_Close(nint page);
}
