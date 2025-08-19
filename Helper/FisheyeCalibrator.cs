using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Emgu.CV.Util;
using System.Drawing;
using System.IO;
using static Emgu.CV.Fisheye;

namespace Dynamic_Control_Camera_Basler.Helper
{
    public class FisheyeCalibrator
    {

        public struct FisheyeCalibrationData
        {
            public Mat K;
            public Mat D;
            public Size ImageSize;
        }

        public static FisheyeCalibrationData LoadCalibration(string ymlPath)
        {
            if (!File.Exists(ymlPath))
                throw new FileNotFoundException("Calibration file not found", ymlPath);

            using (FileStorage fs = new FileStorage(ymlPath, FileStorage.Mode.Read))
            {
                Mat K = new Mat();
                fs.GetNode("K").ReadMat(K);

                Mat D = new Mat();
                fs.GetNode("D").ReadMat(D);

                Mat imageSizeMat = new Mat();
                fs.GetNode("ImageSize").ReadMat(imageSizeMat);

                double[] sizeData = (double[])imageSizeMat.GetData();
                int width = (int)sizeData[0];
                int height = (int)sizeData[1];

                return new FisheyeCalibrationData
                {
                    K = K,
                    D = D,
                    ImageSize = new Size(width, height)
                };
            }
        }

        /// <summary>
        /// Perform fisheye camera calibration using chessboard images.
        /// </summary>
        /// <param name="imagePaths">List of file paths to chessboard images.</param>
        /// <param name="boardSize">Number of internal corners (Width, Height) in the chessboard.</param>
        /// <param name="squareSize">Real-world size of one square in the chessboard (e.g., in mm).</param>
        /// <param name="outputYml">Path to save calibration parameters (.yml file).</param>
        public static void CalibrateFisheye(
            List<string> imagePaths,
            Size boardSize,
            float squareSize,
            string outputYml)
        {
            var objectPoints = new List<Mat>(); // List of 3D points in real world space
            var imagePoints = new List<Mat>();  // List of 2D points in image plane
            Size imageSize = Size.Empty;        // Will be set from first loaded image

            // Prepare a single chessboard's 3D corner coordinates
            MCvPoint3D32f[] objp = new MCvPoint3D32f[boardSize.Width * boardSize.Height];
            for (int i = 0; i < boardSize.Height; i++)
            {
                for (int j = 0; j < boardSize.Width; j++)
                {
                    objp[i * boardSize.Width + j] =
                        new MCvPoint3D32f(j * squareSize, i * squareSize, 0);
                }
            }

            // Process each calibration image
            foreach (string path in imagePaths)
            {
                using (Mat img = CvInvoke.Imread(path, ImreadModes.Grayscale))
                {
                    // Set imageSize from first image
                    if (imageSize == Size.Empty)
                        imageSize = img.Size;

                    using (VectorOfPointF corners = new VectorOfPointF())
                    {
                        // Try to detect chessboard corners
                        bool found = CvInvoke.FindChessboardCorners(
                            img, boardSize, corners,
                            CalibCbType.AdaptiveThresh | CalibCbType.NormalizeImage);

                        if (found)
                        {
                            // Refine corner detection to sub-pixel accuracy
                            CvInvoke.CornerSubPix(
                                img, corners,
                                new Size(11, 11), new Size(-1, -1),
                                new MCvTermCriteria(30, 0.1));

                            // Convert 2D points to Mat format
                            Mat imgPtsMat = new Mat(corners.Size, 1, DepthType.Cv32F, 2);
                            using (Mat tmp = new Mat(corners.Size, 1, DepthType.Cv32F, 2))
                            {
                                tmp.SetTo(corners.ToArray());
                                tmp.CopyTo(imgPtsMat);
                            }
                            imagePoints.Add(imgPtsMat);

                            // Store corresponding 3D object points
                            Mat objPtsMat = new Mat(objp.Length, 1, DepthType.Cv32F, 3);
                            objPtsMat.SetTo(objp);
                            objectPoints.Add(objPtsMat);

                            Console.WriteLine($"[OK] Detected corners in {Path.GetFileName(path)}");
                        }
                        else
                        {
                            Console.WriteLine($"[WARN] No corners found in {Path.GetFileName(path)}");
                        }
                    }
                }
            }

            // Ensure enough images for calibration
            if (imagePoints.Count < 5)
            {
                Console.WriteLine("❌ Not enough valid images for calibration (need at least 5).");
                return;
            }

            // Camera intrinsic matrix (K) and distortion coefficients (D)
            Mat K = new Mat(3, 3, DepthType.Cv64F, 1);
            Mat D = new Mat(4, 1, DepthType.Cv64F, 1);

            // Rotation and translation vectors for each view
            VectorOfMat rvecs = new VectorOfMat();
            VectorOfMat tvecs = new VectorOfMat();

            // Calibration flags for fisheye
            CalibrationFlag flags =
                CalibrationFlag.RecomputeExtrinsic |
                CalibrationFlag.CheckCond |
                CalibrationFlag.FixSkew;

            // Perform fisheye calibration
            double rms = Fisheye.Calibrate(
                new VectorOfMat(objectPoints.ToArray()), // 3D object points
                new VectorOfMat(imagePoints.ToArray()),  // 2D image points
                imageSize,                               // Image size
                K, D,                                    // Output: camera matrix & distortion
                rvecs, tvecs,                            // Output: rvecs & tvecs
                flags,                                   // Calibration flags
                new MCvTermCriteria(30, 0.1));           // Termination criteria

            Console.WriteLine($"✅ Calibration done. RMS error = {rms}");

            // Save K, D, and ImageSize to YML file
            using (var writer = new StreamWriter(outputYml))
            {
                writer.WriteLine("%YAML:1.0");
                writer.WriteLine("K: !!opencv-matrix");
                writer.WriteLine("   rows: 3");
                writer.WriteLine("   cols: 3");
                writer.WriteLine("   dt: d");
                writer.WriteLine("   data: [" + string.Join(", ", K.GetData(true)) + "]");

                writer.WriteLine("D: !!opencv-matrix");
                writer.WriteLine("   rows: 4");
                writer.WriteLine("   cols: 1");
                writer.WriteLine("   dt: d");
                writer.WriteLine("   data: [" + string.Join(", ", D.GetData(true)) + "]");

                writer.WriteLine($"ImageSize: [{imageSize.Width}, {imageSize.Height}]");
            }


            Console.WriteLine($"💾 Saved calibration data to {outputYml}");
        }

        /// <summary>
        /// Load calibration data (K, D, ImageSize) from a YML file.
        /// </summary>
        public static void LoadCalibration(string ymlPath, out Mat K, out Mat D, out Size imageSize)
        {
            if (!File.Exists(ymlPath))
                throw new FileNotFoundException("Calibration file not found", ymlPath);

            using (FileStorage fs = new FileStorage(ymlPath, FileStorage.Mode.Read))
            {
                // Read intrinsic matrix
                K = new Mat();
                fs.GetNode("K").ReadMat(K);

                // Read distortion coefficients
                D = new Mat();
                fs.GetNode("D").ReadMat(D);

                // Read image size as Mat
                Mat imageSizeMat = new Mat();
                fs.GetNode("ImageSize").ReadMat(imageSizeMat);

                // Convert to integer values
                double[] sizeData = (double[])imageSizeMat.GetData(); // cast to double[]
                int width = (int)sizeData[0];
                int height = (int)sizeData[1];
                imageSize = new Size(width, height);
            }
        }

    }
}
