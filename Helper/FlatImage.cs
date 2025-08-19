using System;
using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;

namespace Dynamic_Control_Camera_Basler
{
    /// <summary>
    /// One-call "make flat" converter for Hikrobot MVL-KF0818M-12MP.
    /// Assumes 1" sensor (12.45×9.83 mm), f=8 mm, resolution nominal 5484×3660.
    /// Uses standard pinhole undistortion (not fisheye).
    /// </summary>
    public static class FlatImage
    {
        private const double FocalLenMm = 8.0;
        private const double SensorWmm = 12.45;
        private const double SensorHmm = 9.83;
        private static readonly Size NominalSize = new Size(5484, 3660);

        public static Mat MakeFlat(Mat src, bool cropValidRoi = true, double alpha = 0.0, double? k1Override = null)
        {
            if (src == null || src.IsEmpty) throw new ArgumentException("src is empty");
            var frame = src.Size;

            // 1) Build K, D (D is Matrix<double>)
            BuildKDForNominal(out Mat K_nom, out Matrix<double> D);

            // Optional: force a stronger k1 to verify the pipeline or tune correction
            if (k1Override.HasValue)
                D[0, 0] = k1Override.Value;   // D = [k1,k2,p1,p2,k3]

            // 2) Work on a cloned/scaled K to avoid alias/dispose issues
            using var K_use = (frame == NominalSize) ? K_nom.Clone() : ScaleK(K_nom, NominalSize, frame);
            K_nom.Dispose();

            // 3) New camera matrix + valid ROI
            var validRoi = System.Drawing.Rectangle.Empty;
            using var newK = CvInvoke.GetOptimalNewCameraMatrix(
                K_use, D, frame,
                alpha: alpha,
                newImgSize: frame,
                ref validRoi,
                centerPrincipalPoint: true);

            // 4) Rectify maps (R = I, channels = 1)
            using var R = Mat.Eye(3, 3, DepthType.Cv64F, 1);
            using var map1 = new Mat();
            using var map2 = new Mat();
            CvInvoke.InitUndistortRectifyMap(K_use, D, R, newK, frame,
                                             DepthType.Cv32F, 1,
                                             map1, map2);

            // D no longer needed
            D.Dispose();

            // 5) Remap
            var und = new Mat();
            CvInvoke.Remap(src, und, map1, map2, Inter.Linear, BorderType.Constant);

            // 6) Optional crop
            if (cropValidRoi && validRoi.Width > 0 && validRoi.Height > 0)
            {
                var cropped = new Mat(und, validRoi).Clone();
                und.Dispose();
                return cropped;
            }
            return und;
        }

        /// <summary>Construct K (3×3) and D (1×5 pinhole) at 5484×3660 from f & sensor mm.</summary>
        private static void BuildKDForNominal(out Mat K, out Matrix<double> D)
        {
            int W = NominalSize.Width, H = NominalSize.Height;

            double fx = FocalLenMm / SensorWmm * W;
            double fy = FocalLenMm / SensorHmm * H;
            double cx = (W - 1) / 2.0;
            double cy = (H - 1) / 2.0;

            var Km = new Matrix<double>(3, 3);
            Km.SetZero();
            Km[0, 0] = fx; Km[0, 1] = 0; Km[0, 2] = cx;
            Km[1, 0] = 0; Km[1, 1] = fy; Km[1, 2] = cy;
            Km[2, 2] = 1;
            K = Km.Mat.Clone();  // pass as Mat to downstream OpenCV calls
            Km.Dispose();

            // D = [k1,k2,p1,p2,k3]; start with k1 ≈ -0.0412 (TV distortion)
            D = new Matrix<double>(1, 5);
            D[0, 0] = -0.0412; // k1
            D[0, 1] = 0.0;     // k2
            D[0, 2] = 0.0;     // p1
            D[0, 3] = 0.0;     // p2
            D[0, 4] = 0.0;     // k3
        }


        /// <summary>Scale intrinsics K from old size → new size (keeps D as-is).</summary>
        private static Mat ScaleK(Mat K, Size oldSize, Size newSize)
        {
            double sx = (double)newSize.Width / oldSize.Width;
            double sy = (double)newSize.Height / oldSize.Height;

            var Km = new Matrix<double>(3, 3);
            K.CopyTo(Km);
            Km[0, 0] *= sx; // fx
            Km[1, 1] *= sy; // fy
            Km[0, 2] *= sx; // cx
            Km[1, 2] *= sy; // cy
            var outK = Km.Mat.Clone();
            Km.Dispose();
            return outK;
        }
    }
}
