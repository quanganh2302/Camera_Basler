using System;
using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;

namespace Dynamic_Control_Camera_Basler.Helper
{
    /// <summary>
    /// High-performance rectifier for Hikrobot MVL-KF0818M-12MP (entocentric) lens.
    /// - Pinhole model (not Fisheye)
    /// - Precomputes & caches rectification maps
    /// - Rebuilds maps only when frame size or parameters change
    /// </summary>
    internal sealed class RectifyProcessor : IDisposable
    {
        // --- Lens & sensor (1") defaults ---
        private const double FocalLenMm = 8.0;     // focal length
        private const double SensorWmm = 12.45;   // 1" sensor width  (mm)
        private const double SensorHmm = 9.83;    // 1" sensor height (mm)
        private const double DefaultK1 = -0.0412; // ≈ -4.12% TV distortion (rough)
        private static readonly Size NominalSize = new Size(5484, 3660);

        // --- Cached state ---
        private Size _size = Size.Empty;
        private double _alpha;
        private double? _k1Override;
        private Rectangle _validRoi = Rectangle.Empty;

        private Mat _Kuse;         // working K for current size
        private Matrix<double> _D; // distortion [k1,k2,p1,p2,k3]
        private Mat _newK;         // optimal new camera matrix
        private Mat _R;            // rectification (identity)
        private Mat _map1, _map2;  // undistort maps

        private readonly object _lock = new();

        /// <summary>ROI of valid pixels from the last Ensure(...). Useful if you want to crop after Remap.</summary>
        public Rectangle ValidRoi => _validRoi;

        /// <summary>
        /// Ensure rectification maps exist for this frame size and parameters.
        /// Rebuilds only if (size, alpha, k1Override) changed since the last call.
        /// </summary>
        public void Ensure(Size frame, double alpha, double? k1Override)
        {
            lock (_lock)
            {
                if (frame == _size && Math.Abs(alpha - _alpha) < 1e-12 && _k1Override == k1Override)
                    return;

                DisposeMaps();

                // Build K,D at nominal then adapt to actual frame
                BuildKDForNominal(out Mat K_nom, out Matrix<double> D);
                if (k1Override.HasValue) D[0, 0] = k1Override.Value;

                _Kuse = (frame == NominalSize) ? K_nom.Clone() : ScaleK(K_nom, NominalSize, frame);
                K_nom.Dispose();
                _D = D;

                _alpha = alpha;
                _k1Override = k1Override;
                _size = frame;

                // Compute newK and valid ROI
                _validRoi = Rectangle.Empty;
                _newK = CvInvoke.GetOptimalNewCameraMatrix(_Kuse, _D, frame,
                                                           alpha, frame, ref _validRoi,
                                                           centerPrincipalPoint: true);

                // Identity rectification matrix
                _R = Mat.Eye(3, 3, DepthType.Cv64F, 1);

                // Precompute maps (single-channel float maps)
                _map1 = new Mat();
                _map2 = new Mat();
                CvInvoke.InitUndistortRectifyMap(_Kuse, _D, _R, _newK, frame,
                                                 DepthType.Cv32F, /*channels*/ 1,
                                                 _map1, _map2);
            }
        }

        /// <summary>
        /// Convenience: Ensure maps using the Mat's size, then remap into dst.
        /// </summary>
        public void Remap(Mat src, Mat dst, double alpha, double? k1Override)
        {
            if (src == null || src.IsEmpty) throw new ArgumentException("src is empty");
            Ensure(src.Size, alpha, k1Override);
            Remap(src, dst);
        }

        /// <summary>
        /// Remap using cached maps. Call Ensure(...) first or use the overload above.
        /// </summary>
        public void Remap(Mat src, Mat dst)
        {
            if (_map1 == null || _map2 == null)
                throw new InvalidOperationException("Maps not initialized. Call Ensure(...) first.");

            CvInvoke.Remap(src, dst, _map1, _map2, Inter.Linear, BorderType.Constant);
        }

        // --- Helpers ---

        /// <summary>Build K (3x3) and D (1x5) for nominal 5484x3660 using f & 1" sensor mm.</summary>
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
            K = Km.Mat.Clone();
            Km.Dispose();

            D = new Matrix<double>(1, 5); // [k1,k2,p1,p2,k3]
            D[0, 0] = DefaultK1;
            D[0, 1] = 0.0;
            D[0, 2] = 0.0;
            D[0, 3] = 0.0;
            D[0, 4] = 0.0;
        }

        /// <summary>Scale intrinsics when resolution changes (keeps distortion as-is).</summary>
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

        // --- Disposal ---
        private void DisposeMaps()
        {
            _map1?.Dispose(); _map1 = null;
            _map2?.Dispose(); _map2 = null;
            _newK?.Dispose(); _newK = null;
            _Kuse?.Dispose(); _Kuse = null;
            _R?.Dispose(); _R = null;
            _D?.Dispose(); _D = null;
            _validRoi = Rectangle.Empty;
        }

        public void Dispose()
        {
            lock (_lock) { DisposeMaps(); }
            GC.SuppressFinalize(this);
        }
    }
}
