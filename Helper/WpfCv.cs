using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

public static class WpfCv
{
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>
    /// Robust Mat -> BitmapSource conversion.
    /// Accepts 1/3/4-channel 8-bit Mats and normalizes to BGRA for WPF.
    /// </summary>
    public static BitmapSource MatToBitmapSource(Mat mat)
    {
        if (mat == null || mat.IsEmpty) throw new ArgumentException("mat is empty");

        // Ensure 8-bit depth. (Camera frames are usually 8U already.)
        Mat u8 = mat;
        Mat tmp8 = null;
        if (mat.Depth != DepthType.Cv8U)
        {
            tmp8 = new Mat();
            mat.ConvertTo(tmp8, DepthType.Cv8U);
            u8 = tmp8;
        }

        // Normalize to BGRA
        Mat bgra = null;
        try
        {
            switch (u8.NumberOfChannels)
            {
                case 1: // Gray -> BGRA
                    bgra = new Mat();
                    CvInvoke.CvtColor(u8, bgra, ColorConversion.Gray2Bgra);
                    break;

                case 3: // BGR -> BGRA
                    bgra = new Mat();
                    CvInvoke.CvtColor(u8, bgra, ColorConversion.Bgr2Bgra);
                    break;

                case 4: // already BGRA
                    bgra = u8.Clone();
                    break;

                default:
                    throw new NotSupportedException($"Unsupported channel count: {u8.NumberOfChannels}");
            }

            // Convert to Bitmap via Emgu (single concrete type)
            using var imgBgra = bgra.ToImage<Bgra, byte>();
            using var bmp = imgBgra.ToBitmap();

            var hBmp = bmp.GetHbitmap();
            try
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(hBmp); }
        }
        finally
        {
            tmp8?.Dispose();
            bgra?.Dispose();
        }

    }
    public static Mat BitmapSourceToMat(BitmapSource src)
    {
        if (src == null) throw new ArgumentNullException(nameof(src));

        BitmapSource bs = src;
        PixelFormat fmt = bs.Format;

        if (fmt != PixelFormats.Bgra32 && fmt != PixelFormats.Bgr24 && fmt != PixelFormats.Gray8)
        {
            bs = new FormatConvertedBitmap(bs, PixelFormats.Bgra32, null, 0);
            fmt = PixelFormats.Bgra32;
        }

        int w = bs.PixelWidth, h = bs.PixelHeight;
        int channels, stride;

        if (fmt == PixelFormats.Bgra32) { channels = 4; stride = w * 4; }
        else if (fmt == PixelFormats.Bgr24) { channels = 3; stride = w * 3; }
        else /* Gray8 */                     { channels = 1; stride = w; }

        byte[] buffer = new byte[stride * h];
        bs.CopyPixels(buffer, stride, 0);

        var mat = new Mat(h, w, DepthType.Cv8U, channels);
        Marshal.Copy(buffer, 0, mat.DataPointer, buffer.Length);
        return mat;
    }
}
