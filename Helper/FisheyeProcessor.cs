using System;
using System.Drawing;
using Emgu.CV;
using Emgu.CV.CvEnum;

namespace Dynamic_Control_Camera_Basler
{
    /// <summary>
    /// Fisheye image undistortion helper.
    /// Precomputes undistortion maps for high-speed processing.
    /// </summary>
    public class FisheyeProcessor : IDisposable
    {
        private readonly Mat _K;      // Original camera intrinsic matrix
        private readonly Mat _D;      // Distortion coefficients
        private readonly Mat _map1;   // Undistort map (x-coordinates)
        private readonly Mat _map2;   // Undistort map (y-coordinates)
        private readonly Size _frameSize;

        /// <summary>
        /// Create a new fisheye processor.
        /// </summary>
        /// <param name="cameraMatrix">Camera intrinsic matrix (3x3)</param>
        /// <param name="distCoeffs">Fisheye distortion coefficients (4x1)</param>
        /// <param name="frameSize">Size of input images</param>
        /// <param name="balance">
        /// Field-of-view vs distortion trade-off:
        /// 0.0 = minimal distortion, more cropping
        /// 1.0 = maximum field-of-view, edges may still be distorted
        /// </param>
        /// <param name="fovScale">
        /// Field-of-view scale factor (1.0 = default FOV)
        /// </param>
        public FisheyeProcessor(Mat cameraMatrix, Mat distCoeffs, Size frameSize, double balance = 0.0, double fovScale = 1.0)
        {
            _K = cameraMatrix.Clone();
            _D = distCoeffs.Clone();
            _frameSize = frameSize;

            _map1 = new Mat();
            _map2 = new Mat();

            // Compute new camera matrix with given balance/FOV scale
            using (Mat newK = new Mat())
            {
                Fisheye.EstimateNewCameraMatrixForUndistortRectify(
                    _K, _D, _frameSize,
                    Mat.Eye(3, 3, DepthType.Cv64F, 1), // R = Identity
                    newK,
                    balance,
                    _frameSize,
                    fovScale
                );

                // Precompute undistortion maps
                Fisheye.InitUndistortRectifyMap(
                    _K, _D,
                    Mat.Eye(3, 3, DepthType.Cv64F, 1), // R = Identity
                    newK,
                    _frameSize,
                    DepthType.Cv32F,
                    1, // channels in map1
                    _map1, _map2
                );
            }
        }

        /// <summary>
        /// Undistorts the given fisheye image and optionally crops to center area.
        /// </summary>
        /// <param name="input">Input image (same size as frameSize)</param>
        /// <param name="areaRatio">Area ratio to keep (1.0 = no crop, 0.5 = keep 50% area)</param>
        /// <returns>Undistorted and optionally cropped image</returns>
        public Mat UndistortAndCrop(Mat input, double areaRatio = 1.0)
        {
            if (input.Size != _frameSize)
                throw new ArgumentException($"Input image size must be {_frameSize}");

            // Step 1: Undistort
            Mat undistorted = new Mat();
            CvInvoke.Remap(input, undistorted, _map1, _map2, Inter.Linear, BorderType.Constant);

            // Step 2: Crop if needed
            if (areaRatio < 1.0)
            {
                double scale = Math.Sqrt(areaRatio); // same area ratio in width/height
                int cropW = (int)(undistorted.Width * scale);
                int cropH = (int)(undistorted.Height * scale);
                int x0 = (undistorted.Width - cropW) / 2;
                int y0 = (undistorted.Height - cropH) / 2;

                Rectangle roi = new Rectangle(x0, y0, cropW, cropH);
                return new Mat(undistorted, roi).Clone();
            }

            return undistorted;
        }

        /// <summary>
        /// Release allocated resources.
        /// </summary>
        public void Dispose()
        {
            _map1?.Dispose();
            _map2?.Dispose();
            _K?.Dispose();
            _D?.Dispose();
        }
    }
}
