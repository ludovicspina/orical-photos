using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OricalPhotos.Infrastructure.Imaging;

/// <summary>
/// Décodage et JPEG via Windows Imaging Component. Les interfaces COM sont à plat :
/// l'héritage C# ne place pas les méthodes de base au bon endroit de la vtable.
/// </summary>
internal static class WicCodec
{
    private const uint ClsctxInprocServer = 1;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint EncoderNoCache = 2;
    private const uint InterpolationFant = 3;

    private static readonly Guid FactoryClsid = new("317d06e8-5f24-433d-bdf7-79ce68d8abc2");
    private static readonly Guid FactoryClsidV1 = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid FactoryIid = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid JpegContainer = new("19e4a5aa-5662-4fc5-a0c0-1758028e1057");
    private static readonly Guid FormatBgra = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    private static readonly Guid FormatBgr24 = new("6fddc324-4e03-4bfe-b185-3d77768dc90d");
    private static readonly Guid SourceIid = new("00000120-a8f2-4877-ba0a-fd2b6645fb94");
    private static readonly Guid StreamIid = new("0000000c-0000-0000-C000-000000000046");

    private static readonly ThreadLocal<IWicFactory> Factories = new(CreateFactory, trackAllValues: false);

    public readonly record struct Bitmap(int SourceWidth, int SourceHeight, int Width, int Height, byte[] Bgra);

    public static bool TryDecodeFile(string path, int maxEdge, int orientation, out Bitmap bitmap)
        => TryDecode(factory =>
        {
            var hr = factory.CreateDecoderFromFilename(path, IntPtr.Zero, GenericRead, 0, out var decoder);
            return hr < 0 ? null : decoder;
        }, maxEdge, orientation, out bitmap);

    public static bool TryDecodeBytes(byte[] jpeg, int maxEdge, out Bitmap bitmap)
    {
        bitmap = default;
        if (jpeg.Length < 4)
            return false;

        var handle = Marshal.AllocHGlobal(jpeg.Length);
        try
        {
            Marshal.Copy(jpeg, 0, handle, jpeg.Length);
            if (CreateStreamOnHGlobal(handle, fDeleteOnRelease: true, out var stream) < 0 || stream is null)
            {
                Marshal.FreeHGlobal(handle);
                return false;
            }

            handle = IntPtr.Zero;
            try
            {
                return TryDecode(factory =>
                {
                    var hr = factory.CreateDecoderFromStream(stream, IntPtr.Zero, 0, out var decoder);
                    return hr < 0 ? null : decoder;
                }, maxEdge, orientation: 1, out bitmap);
            }
            finally
            {
                Release(stream);
            }
        }
        finally
        {
            if (handle != IntPtr.Zero)
                Marshal.FreeHGlobal(handle);
        }
    }

    public static void SaveJpeg(Bitmap bitmap, string path)
    {
        var factory = Factory();
        IWicStream? stream = null;
        IWicEncoder? encoder = null;
        IWicFrameEncode? frame = null;
        IStream? comStream = null;
        try
        {
            Throw(factory.CreateStream(out stream), "flux");
            Throw(stream!.InitializeFromFilename(path, GenericWrite), "fichier jpeg");
            comStream = Query<IStream>(stream, StreamIid);
            var container = JpegContainer;
            Throw(factory.CreateEncoder(ref container, IntPtr.Zero, out encoder), "encodeur");
            Throw(encoder!.Initialize(comStream, EncoderNoCache), "encodeur");
            Throw(encoder.CreateNewFrame(out frame, IntPtr.Zero), "frame");
            Throw(frame!.Initialize(IntPtr.Zero), "frame");
            Throw(frame.SetSize((uint)bitmap.Width, (uint)bitmap.Height), "taille");
            // Le JPEG WIC n'encode pas le BGRA. Lui écrire 4 octets par pixel décale les couleurs
            // et trace des bandes verticales. On compacte en BGR 24 bits.
            var format = FormatBgr24;
            Throw(frame.SetPixelFormat(ref format), "format");
            var pixels = format == FormatBgra ? bitmap.Bgra : PackBgr(bitmap);
            var stride = (uint)(format == FormatBgra ? bitmap.Width * 4 : (bitmap.Width * 3 + 3) & ~3);
            unsafe
            {
                fixed (byte* buffer = pixels)
                    Throw(frame.WritePixels((uint)bitmap.Height, stride, (uint)pixels.Length, (IntPtr)buffer), "pixels");
            }

            Throw(frame.Commit(), "frame");
            Throw(encoder.Commit(), "encodeur");
        }
        finally
        {
            Release(frame);
            Release(encoder);
            Release(comStream);
            Release(stream);
        }
    }

    private static byte[] PackBgr(Bitmap bitmap)
    {
        var stride = (bitmap.Width * 3 + 3) & ~3;
        var packed = new byte[stride * bitmap.Height];
        var sourceStride = bitmap.Width * 4;
        for (var y = 0; y < bitmap.Height; y++)
        {
            var source = y * sourceStride;
            var target = y * stride;
            for (var x = 0; x < bitmap.Width; x++)
            {
                packed[target] = bitmap.Bgra[source];
                packed[target + 1] = bitmap.Bgra[source + 1];
                packed[target + 2] = bitmap.Bgra[source + 2];
                source += 4;
                target += 3;
            }
        }

        return packed;
    }

    public static ulong DifferenceHash(Bitmap bitmap)
    {
        var sample = ScaleSoftware(bitmap.Bgra, bitmap.Width, bitmap.Height, 9, 8);
        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < 8; y++)
        {
            var row = y * 9;
            for (var x = 0; x < 8; x++)
            {
                if (sample[row + x] > sample[row + x + 1])
                    hash |= 1UL << bit;
                bit++;
            }
        }

        return hash;
    }

    private static bool TryDecode(Func<IWicFactory, IWicDecoder?> open, int maxEdge, int orientation, out Bitmap bitmap)
    {
        bitmap = default;
        IWicDecoder? decoder = null;
        IWicFrame? frame = null;
        IWicRotator? rotator = null;
        try
        {
            var factory = Factory();
            decoder = open(factory);
            if (decoder is null || decoder.GetFrame(0, out frame) < 0 || frame is null)
                return false;
            if (frame.GetSize(out var sourceWidth, out var sourceHeight) < 0 || sourceWidth == 0 || sourceHeight == 0)
                return false;

            var source = AsSource(frame);
            var transform = OrientationTransform(orientation);
            if (transform != 0 && factory.CreateBitmapFlipRotator(out rotator) >= 0 && rotator is not null)
            {
                var rotatedSource = AsSource(frame);
                if (rotator.Initialize(rotatedSource, transform) >= 0)
                {
                    Release(source);
                    source = AsSource(rotator);
                }

                Release(rotatedSource);
            }

            var fitted = Fit(sourceWidth, sourceHeight, transform, Math.Clamp(maxEdge, 32, 512));
            var pixels = CopyScaled(factory, source, fitted.Width, fitted.Height);
            Release(source);
            if (pixels is null)
                return false;

            bitmap = new Bitmap((int)sourceWidth, (int)sourceHeight, (int)fitted.Width, (int)fitted.Height, pixels);
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            Release(rotator);
            Release(frame);
            Release(decoder);
        }
    }

    private static byte[]? CopyScaled(IWicFactory factory, IWicSource source, uint width, uint height)
    {
        IWicScaler? scaler = null;
        IWicConverter? converter = null;
        IWicSource? scaled = null;
        try
        {
            if (factory.CreateBitmapScaler(out scaler) < 0 || scaler is null)
                return null;
            if (scaler.Initialize(source, width, height, InterpolationFant) < 0)
                return null;
            if (factory.CreateFormatConverter(out converter) < 0 || converter is null)
                return null;
            scaled = AsSource(scaler);
            var format = FormatBgra;
            if (converter.Initialize(scaled, ref format, 0, IntPtr.Zero, 0, 0) < 0)
                return null;

            var stride = width * 4;
            var buffer = new byte[stride * height];
            unsafe
            {
                fixed (byte* pixels = buffer)
                {
                    if (converter.CopyPixels(IntPtr.Zero, stride, (uint)buffer.Length, (IntPtr)pixels) < 0)
                        return null;
                }
            }

            return buffer;
        }
        finally
        {
            Release(scaled);
            Release(converter);
            Release(scaler);
        }
    }

    private static (uint Width, uint Height) Fit(uint width, uint height, uint transform, int maxEdge)
    {
        var rotated = transform is 0x1 or 0x3 or 0x9 or 0xB;
        var w = rotated ? height : width;
        var h = rotated ? width : height;
        var longest = Math.Max(w, h);
        if (longest <= (uint)maxEdge)
            return (Math.Max(1, w), Math.Max(1, h));
        var scale = maxEdge / (double)longest;
        return (Math.Max(1, (uint)Math.Round(w * scale)), Math.Max(1, (uint)Math.Round(h * scale)));
    }

    private static uint OrientationTransform(int orientation) => orientation switch
    {
        2 => 0x8,
        3 => 0x2,
        4 => 0x10,
        5 => 0x9,
        6 => 0x1,
        7 => 0xB,
        8 => 0x3,
        _ => 0
    };

    private static byte[] ScaleSoftware(byte[] bgra, int width, int height, int targetWidth, int targetHeight)
    {
        var gray = new byte[targetWidth * targetHeight];
        for (var y = 0; y < targetHeight; y++)
        {
            var sy = Math.Min(height - 1, (int)((y + 0.5) * height / targetHeight));
            for (var x = 0; x < targetWidth; x++)
            {
                var sx = Math.Min(width - 1, (int)((x + 0.5) * width / targetWidth));
                var pixel = (sy * width + sx) * 4;
                var b = bgra[pixel];
                var g = bgra[pixel + 1];
                var r = bgra[pixel + 2];
                gray[y * targetWidth + x] = (byte)((r * 54 + g * 183 + b * 19) >> 8);
            }
        }

        return gray;
    }

    private static IWicSource AsSource(object com) => Query<IWicSource>(com, SourceIid);

    private static T Query<T>(object com, Guid iid) where T : class
    {
        var unknown = Marshal.GetIUnknownForObject(com);
        try
        {
            var hr = Marshal.QueryInterface(unknown, iid, out var pointer);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);
            try
            {
                return (T)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static IWicFactory Factory() => Factories.Value ?? CreateFactory();

    private static IWicFactory CreateFactory()
    {
        var hr = CoInitializeEx(IntPtr.Zero, 0);
        if (hr < 0 && hr != -2147417850)
            Marshal.ThrowExceptionForHR(hr);

        var clsid = FactoryClsid;
        var iid = FactoryIid;
        var created = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxInprocServer, ref iid, out var factory);
        if (created < 0 || factory is null)
        {
            clsid = FactoryClsidV1;
            created = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxInprocServer, ref iid, out factory);
        }

        if (created < 0 || factory is null)
            Marshal.ThrowExceptionForHR(created);
        return factory!;
    }

    private static void Throw(int hr, string step)
    {
        if (hr < 0)
            throw new COMException("WIC : " + step, hr);
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
            Marshal.ReleaseComObject(com);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coinit);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid clsid,
        IntPtr outer,
        uint context,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IWicFactory? factory);

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(
        IntPtr global,
        [MarshalAs(UnmanagedType.Bool)] bool fDeleteOnRelease,
        [MarshalAs(UnmanagedType.Interface)] out IStream? stream);
}

[ComImport]
[Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicFactory
{
    [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string filename, IntPtr vendor, uint access, uint options, [MarshalAs(UnmanagedType.Interface)] out IWicDecoder decoder);
    [PreserveSig] int CreateDecoderFromStream([MarshalAs(UnmanagedType.Interface)] IStream stream, IntPtr vendor, uint options, [MarshalAs(UnmanagedType.Interface)] out IWicDecoder decoder);
    void Slot2();
    void Slot3();
    void Slot4();
    [PreserveSig] int CreateEncoder(ref Guid container, IntPtr vendor, [MarshalAs(UnmanagedType.Interface)] out IWicEncoder encoder);
    void Slot6();
    [PreserveSig] int CreateFormatConverter([MarshalAs(UnmanagedType.Interface)] out IWicConverter converter);
    [PreserveSig] int CreateBitmapScaler([MarshalAs(UnmanagedType.Interface)] out IWicScaler scaler);
    void Slot9();
    [PreserveSig] int CreateBitmapFlipRotator([MarshalAs(UnmanagedType.Interface)] out IWicRotator rotator);
    [PreserveSig] int CreateStream([MarshalAs(UnmanagedType.Interface)] out IWicStream stream);
}

[ComImport]
[Guid("9EDDE9E7-8DEE-47ea-99DF-E6FAF2ED44BF")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicDecoder
{
    void Slot0();
    void Slot1();
    void Slot2();
    void Slot3();
    void Slot4();
    void Slot5();
    void Slot6();
    void Slot7();
    void Slot8();
    void Slot9();
    [PreserveSig] int GetFrame(uint index, [MarshalAs(UnmanagedType.Interface)] out IWicFrame frame);
}

[ComImport]
[Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicSource
{
    [PreserveSig] int GetSize(out uint width, out uint height);
    void Slot1();
    void Slot2();
    void Slot3();
    [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint bufferSize, IntPtr buffer);
}

[ComImport]
[Guid("3B16811B-6A43-4ec9-A813-3D930C13B940")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicFrame
{
    [PreserveSig] int GetSize(out uint width, out uint height);
    void Slot1();
    void Slot2();
    void Slot3();
    [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint bufferSize, IntPtr buffer);
}

[ComImport]
[Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicScaler
{
    void GetSize();
    void Slot1();
    void Slot2();
    void Slot3();
    void CopyPixels();
    [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IWicSource source, uint width, uint height, uint mode);
}

[ComImport]
[Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicConverter
{
    void GetSize();
    void Slot1();
    void Slot2();
    void Slot3();
    [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint bufferSize, IntPtr buffer);
    [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IWicSource source, ref Guid format, uint dither, IntPtr palette, double alpha, uint paletteType);
}

[ComImport]
[Guid("5009834F-2D6A-41ce-9E1B-17C5AFF7A782")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicRotator
{
    void GetSize();
    void Slot1();
    void Slot2();
    void Slot3();
    void CopyPixels();
    [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IWicSource source, uint options);
}

[ComImport]
[Guid("00000103-a8f2-4877-ba0a-fd2b6645fb94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicEncoder
{
    [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IStream stream, uint cache);
    void Slot1();
    void Slot2();
    void Slot3();
    void Slot4();
    void Slot5();
    void Slot6();
    [PreserveSig] int CreateNewFrame([MarshalAs(UnmanagedType.Interface)] out IWicFrameEncode frame, IntPtr options);
    [PreserveSig] int Commit();
}

[ComImport]
[Guid("00000105-a8f2-4877-ba0a-fd2b6645fb94")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicFrameEncode
{
    [PreserveSig] int Initialize(IntPtr options);
    [PreserveSig] int SetSize(uint width, uint height);
    void Slot2();
    [PreserveSig] int SetPixelFormat(ref Guid format);
    void Slot4();
    void Slot5();
    void Slot6();
    [PreserveSig] int WritePixels(uint lines, uint stride, uint bufferSize, IntPtr pixels);
    void Slot8();
    [PreserveSig] int Commit();
}

[ComImport]
[Guid("135FF860-22B7-4ddf-B0F6-218F4F299A43")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWicStream
{
    void Read();
    void Write();
    void Seek();
    void SetSize();
    void CopyTo();
    void Commit();
    void Revert();
    void LockRegion();
    void UnlockRegion();
    void Stat();
    void Clone();
    void InitializeFromIStream();
    [PreserveSig] int InitializeFromFilename([MarshalAs(UnmanagedType.LPWStr)] string name, uint access);
}
