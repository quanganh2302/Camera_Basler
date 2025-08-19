using Basler.Pylon;
using Dynamic_Control_Camera_Basler.Helper;
using Dynamic_Control_Camera_Basler.Model;
using Dynamic_Control_Camera_Basler.ViewModel;
using Emgu.CV;
using Emgu.CV.CvEnum;
using MahApps.Metro.IconPacks;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static Dynamic_Control_Camera_Basler.Helper.FisheyeCalibrator;
using static Dynamic_Control_Camera_Basler.ViewModel.MainViewModel;
using Media = System.Windows.Media;

namespace Dynamic_Control_Camera_Basler
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {

        private int _visionFrameSerial;
        private MainViewModel VM => (MainViewModel)DataContext;
        private const int AxisX = 1; // centralize mapping here or in VM
        private const int AxisY = 0;


        private SquareToolController _squareTool;

        private Camera camera = null;
        private PixelDataConverter converter = new PixelDataConverter();
        private Stopwatch stopWatch = new Stopwatch();
        private DispatcherTimer updateDeviceListTimer;


        private readonly System.Diagnostics.Stopwatch _fpsWatch = System.Diagnostics.Stopwatch.StartNew();
        private int _fpsCounter;
        private DateTime _lastFrameUtc;
        private readonly DispatcherTimer _watchdogTimer = new DispatcherTimer();

        public class EnumValue
        {
            public string ValueName { get; }
            public string DisplayName { get; }

            public EnumValue(IEnumParameter parameter, string valueName)
            {
                ValueName = valueName;
                DisplayName = parameter
                    .GetAdvancedValueProperties(valueName)
                    .GetPropertyOrDefault(AdvancedParameterAccessKey.DisplayName, valueName);
            }

            public override string ToString() => DisplayName;
        }
        private IEnumParameter pixelFormatParam;
        private IFloatParameter parameterExpo = null;
        private IFloatParameter parameterGain = null;
        private IFloatParameter parameterAcq = null;
        private IIntegerParameter parameterWidth = null;
        private IIntegerParameter parameterHeight = null;

        public MainWindow()
        {
            InitializeComponent();

            DataContext = new MainViewModel
            {
                MotionAction = new MotionActions() // plug in your external file logic
            };

            updateDeviceListTimer = new DispatcherTimer();
            updateDeviceListTimer.Interval = TimeSpan.FromSeconds(500); // Set your desired interval
            updateDeviceListTimer.Tick += UpdateDeviceListTimer_Tick;

            _lineTool = new LineToolController(OverlayCanvas)
            {
                LineStroke = Brushes.Red,                      // Line color
                HandleFill = new SolidColorBrush(Color.FromRgb(255, 165, 0)) // Orange handles
            };
            _squareTool = new SquareToolController(OverlayCanvasConvert)
            {
                //SquareStroke = new SolidColorBrush(Color.FromRgb(103, 58, 183)), // #673AB7
                SquareStroke = Brushes.Red, // #673AB7

                HandleFill = Brushes.Orange,
                HandleStroke = Brushes.White,
                HandleSize = 12,
                EdgeGripThickness = 10,
                MinSide = 24
            };
            Loaded += (_, __) =>
            {
                _squareTool.Toggle();
            };

            SetupParameter();
            UpdateDeviceTree();

            if (cbAutoScan.IsChecked == true)
            {
                updateDeviceListTimer.Start();
            }
            else
            {
                updateDeviceListTimer.Stop();
            }

            EnableButtons(false, false, false);


            // up the fisheye processor 
            btnZoomIn.IsEnabled = true;
            btnZoomOut.IsEnabled = true;
            btnZoomFit.IsEnabled = true;

            pad.Loaded += OnPadLoaded;


            // ...\bin\x64\Debug\net8.0-windows7.0\
            var netOut = AppContext.BaseDirectory;
            _workDir = Path.GetFullPath(Path.Combine(netOut, @"..\")); // ...\bin\x64\Debug\
            _pythonExe = Path.Combine(_workDir, @".venv\Scripts\python.exe");
            _pyScript = Path.Combine(_workDir, "main.py");

            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _debounce.Tick += async (_, __) =>
            {
                _debounce.Stop();
                await ConvertAndShowAsync();
            };

            _watchdogTimer.Interval = TimeSpan.FromMilliseconds(500);
            _watchdogTimer.Tick += WatchdogTimer_Tick;
            _watchdogTimer.Start();
        }

        private void WatchdogTimer_Tick(object sender, EventArgs e)
        {
            if ((DateTime.UtcNow - _lastFrameUtc).TotalMilliseconds > 1500)
            {
                VM.CameraLive = false;
                VM.CameraStatus = "Paused";
            }
        }
        protected override void OnClosed(EventArgs e)
        {
            _watchdogTimer.Stop();
            _watchdogTimer.Tick -= WatchdogTimer_Tick;
            base.OnClosed(e);
        }
        private void OnPadLoaded(object sender, RoutedEventArgs e)
        {
            //pad.UpButton.Click += (s, ev) => Log("Up Click");
            //pad.RightButton.Click += (s, ev) => Log("Right Click");
            //pad.DownButton.Click += (s, ev) => Log("Down Click");
            //pad.LeftButton.Click += (s, ev) => Log("Left Click");
            pad.CenterButton.Click += (s, ev) => Log("Center Click");

            // MouseDown / MouseUp (use Preview* if you need to capture before Button handles it)
            pad.UpButton.PreviewMouseDown += (s, ev) =>
            {
                (s as UIElement)?.CaptureMouse();
                VM?.StartJog(AxisY, -VM.JogSpeed);
            };
            pad.UpButton.PreviewMouseUp += (s, ev) =>
            {
                VM?.StopJog(AxisY);
                (s as UIElement)?.ReleaseMouseCapture();
            };
            pad.RightButton.PreviewMouseDown += (s, ev) =>
            {
                (s as UIElement)?.CaptureMouse();
                VM?.StartJog(AxisX, +VM.JogSpeed);
            };
            pad.RightButton.PreviewMouseUp += (s, ev) =>
            {
                VM?.StopJog(AxisX);
                (s as UIElement)?.ReleaseMouseCapture();
            };
            pad.DownButton.PreviewMouseDown += (s, ev) =>
            {
                (s as UIElement)?.CaptureMouse();
                VM?.StartJog(AxisY, +VM.JogSpeed);
            };
            pad.DownButton.PreviewMouseUp += (s, ev) =>
            {
                VM?.StopJog(AxisY);
                (s as UIElement)?.ReleaseMouseCapture();
            };
            pad.LeftButton.PreviewMouseDown += (s, ev) =>
            {
                (s as UIElement)?.CaptureMouse();
                VM?.StartJog(AxisX, -VM.JogSpeed);
            };
            pad.LeftButton.PreviewMouseUp += (s, ev) =>
            {
                VM?.StopJog(AxisX);
                (s as UIElement)?.ReleaseMouseCapture();
            };

        }

        private void UpdateDeviceListTimer_Tick(object? sender, EventArgs e)
        {
            SetupParameter();
            UpdateDeviceTree();
        }

        private void SetupParameter()
        {
            if (tvDeviceLists.SelectedItem is TreeViewItem item && item.Tag is ICameraInfo selectedCamera)
            {
                try
                {
                    // Create a new camera object.
                    camera = new Camera(selectedCamera);

                    camera.CameraOpened += Configuration.AcquireContinuous;

                    // Register for the events of the image provider needed for proper operation.
                    camera.ConnectionLost += OnConnectionLost;
                    camera.CameraOpened += OnCameraOpened;
                    camera.CameraClosed += OnCameraClosed;
                    camera.StreamGrabber.GrabStarted += OnGrabStarted;
                    camera.StreamGrabber.ImageGrabbed += OnImageGrabbed;
                    camera.StreamGrabber.GrabStopped += OnGrabStopped;

                    // Open the connection to the camera device.
                    camera.Open();

                    SetupPixelFormatComboBox();

                    parameterWidth = camera.Parameters[PLCamera.Width];
                    sldWidth.TickFrequency = camera.Parameters[PLCamera.Width].GetIncrement();
                    sldWidth.Value = camera.Parameters[PLCamera.Width].GetValue();
                    sldWidth.Minimum = camera.Parameters[PLCamera.Width].GetMinimum();
                    sldWidth.Maximum = camera.Parameters[PLCamera.Width].GetMaximum();
                    sldWidth.TickFrequency = camera.Parameters[PLCamera.Width].GetIncrement();
                    nuWidth.Maximum = (int)camera.Parameters[PLCamera.Width].GetMaximum();
                    nuWidth.Minimum = (int)camera.Parameters[PLCamera.Width].GetMinimum();


                    sldHeight.TickFrequency = camera.Parameters[PLCamera.Height].GetIncrement();
                    parameterHeight = camera.Parameters[PLCamera.Height];
                    sldHeight.Value = camera.Parameters[PLCamera.Height].GetValue();
                    sldHeight.Minimum = camera.Parameters[PLCamera.Height].GetMinimum();
                    sldHeight.Maximum = camera.Parameters[PLCamera.Height].GetMaximum();
                    sldHeight.TickFrequency = camera.Parameters[PLCamera.Height].GetIncrement();
                    nuHeight.Maximum = (int)camera.Parameters[PLCamera.Height].GetMaximum();
                    nuHeight.Minimum = (int)camera.Parameters[PLCamera.Height].GetMinimum();

                    if (camera.Parameters.Contains(PLCamera.GainAbs))
                    {
                        parameterGain = camera.Parameters[PLCamera.GainAbs];
                        slGain.Value = camera.Parameters[PLCamera.GainAbs].GetValue();
                        slGain.Minimum = camera.Parameters[PLCamera.GainAbs].GetMinimum();
                        slGain.Maximum = camera.Parameters[PLCamera.GainAbs].GetMaximum();
                        nuGain.Maximum = (decimal)camera.Parameters[PLCamera.GainAbs].GetMaximum();
                        nuGain.Minimum = (decimal)camera.Parameters[PLCamera.GainAbs].GetMinimum();
                    }
                    else
                    {
                        parameterGain = camera.Parameters[PLCamera.Gain];
                        slGain.Value = camera.Parameters[PLCamera.Gain].GetValue();
                        slGain.Minimum = camera.Parameters[PLCamera.Gain].GetMinimum();
                        slGain.Maximum = camera.Parameters[PLCamera.Gain].GetMaximum();
                        nuGain.Maximum = (decimal)camera.Parameters[PLCamera.Gain].GetMaximum();
                        nuGain.Minimum = (decimal)camera.Parameters[PLCamera.Gain].GetMinimum();
                    }
                    if (camera.Parameters.Contains(PLCamera.ExposureTimeAbs))
                    {
                        parameterExpo = camera.Parameters[PLCamera.ExposureTimeAbs];
                        sldExpoUs.Value = camera.Parameters[PLCamera.ExposureTimeAbs].GetValue();
                        sldExpoUs.Minimum = camera.Parameters[PLCamera.ExposureTimeAbs].GetMinimum();
                        sldExpoUs.Maximum = camera.Parameters[PLCamera.ExposureTimeAbs].GetMaximum();
                        nuExpoUs.Maximum = (decimal)camera.Parameters[PLCamera.ExposureTimeAbs].GetMaximum();
                        nuExpoUs.Minimum = (decimal)camera.Parameters[PLCamera.ExposureTimeAbs].GetMinimum();
                    }
                    else
                    {
                        parameterExpo = camera.Parameters[PLCamera.ExposureTime];
                        sldExpoUs.Value = camera.Parameters[PLCamera.ExposureTime].GetValue();
                        sldExpoUs.Minimum = camera.Parameters[PLCamera.ExposureTime].GetMinimum();
                        sldExpoUs.Maximum = camera.Parameters[PLCamera.ExposureTime].GetMaximum();
                        nuExpoUs.Maximum = (decimal)camera.Parameters[PLCamera.ExposureTime].GetMaximum();
                        nuExpoUs.Minimum = (decimal)camera.Parameters[PLCamera.ExposureTime].GetMinimum();
                    }


                    double gainPercent = parameterGain.GetValuePercentOfRange();
                    slGain.Minimum = PercentToSliderValue(0);
                    slGain.Maximum = PercentToSliderValue(100);
                    slGain.Value = PercentToSliderValue(gainPercent);
                    slGain.SmallChange = PercentToSliderValue(0.05);
                    slGain.TickFrequency = PercentToSliderValue(10);

                    double expoPercent = parameterExpo.GetValuePercentOfRange();
                    sldExpoUs.Minimum = PercentToSliderValue(0);
                    sldExpoUs.Maximum = PercentToSliderValue(100);
                    sldExpoUs.Value = PercentToSliderValue(expoPercent);
                    sldExpoUs.SmallChange = PercentToSliderValue(0.05);
                    sldExpoUs.TickFrequency = PercentToSliderValue(10);

                }
                catch (Exception exception)
                {
                    ShowException(exception);
                    Debug.WriteLine("Exception");

                }
            }
        }

        private void SetupPixelFormatComboBox()
        {
            if (camera != null && camera.Parameters.Contains(PLCamera.PixelFormat))
            {
                pixelFormatParam = camera.Parameters[PLCamera.PixelFormat];

                var items = new List<EnumValue>();

                foreach (string valueName in pixelFormatParam)
                {
                    items.Add(new EnumValue(pixelFormatParam, valueName));
                }

                cbPixelFormat.ItemsSource = items;
                cbPixelFormat.DisplayMemberPath = "DisplayName";
                cbPixelFormat.SelectedValuePath = "ValueName";

                string currentValue = pixelFormatParam.GetValue();
                cbPixelFormat.SelectedValue = currentValue;

                cbPixelFormat.SelectionChanged -= CbPixelFormat_SelectionChanged;
                cbPixelFormat.SelectionChanged += CbPixelFormat_SelectionChanged;
            }
        }
        private void CbPixelFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (pixelFormatParam == null || cbPixelFormat.SelectedItem is not EnumValue selected)
                return;

            if (pixelFormatParam.CanSetValue(selected.ValueName) &&
                selected.ValueName != pixelFormatParam.GetValue())
            {
                pixelFormatParam.TrySetValue(selected.ValueName);
            }
        }


        private void UpdateDeviceTree()
        {
            try
            {
                var allCameras = CameraFinder.Enumerate();

                if (allCameras.Count > 0)
                    btnConnectDevice.IsEnabled = true;

                // Clear existing camera children under each category
                foreach (TreeViewItem category in tvDeviceLists.Items)
                {
                    category.Items.Clear();
                }

                foreach (var cameraInfo in allCameras)
                {
                    string tlType = cameraInfo.ContainsKey(CameraInfoKey.TLType) && cameraInfo[CameraInfoKey.TLType] != null
                    ? cameraInfo[CameraInfoKey.TLType]!
                    : "Unknown";


                    // Map TLType to your TreeView headers
                    string categoryName = tlType switch
                    {
                        "GEV" => "GigE",
                        "U3V" => "USB",
                        "CXP" => "Basler CXP GenTL Producer",
                        "CL" => "Camera Link",
                        _ => "Camera Emulation" // fallback or other
                    };

                    // Find the matching category TreeViewItem
                    var categoryNode = tvDeviceLists.Items
                        .OfType<TreeViewItem>()
                        .FirstOrDefault(tvi => tvi.Header?.ToString() == categoryName);

                    if (categoryNode != null)
                    {
                        var cameraNode = new TreeViewItem
                        {
                            Header = cameraInfo[CameraInfoKey.FriendlyName],
                            Tag = cameraInfo,
                            ToolTip = string.Join("\n", cameraInfo.Select(kvp => $"{kvp.Key}: {kvp.Value}"))
                        };

                        categoryNode.Items.Add(cameraNode);
                        categoryNode.IsExpanded = true;
                    }
                }
            }
            catch (Exception ex)
            {
                ShowException(ex);
            }
        }


        // Shows exceptions in a message box.
        private void ShowException(Exception exception)
        {
            MessageBox.Show("Exception caught:\n" + exception.Message, "Error");
        }


        private void tvDeviceLists_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {

        }

        private void OnGrabStopped(object? sender, GrabStopEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnGrabStopped(sender, e)));
                return;
            }

            // Reset the stopwatch
            stopWatch.Reset();

            // Restart the device list update timer (DispatcherTimer assumed)
            updateDeviceListTimer?.Start();

            EnableButtons(true, false, false);

            // Show error message if grab didn't stop by user request
            if (e.Reason != GrabStopReason.UserRequest)
            {
                MessageBox.Show($"A grab error occurred:\n{e.ErrorMessage}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private readonly PixelDataConverter _conv = new PixelDataConverter();
        private readonly RectifyProcessor _rect = new RectifyProcessor();
        private int _busy = 0; // frame-drop guard

        //private void OnImageGrabbed(object? sender, ImageGrabbedEventArgs e)
        //{
        //    // Stay on grab thread; DO NOT marshal entire handler to UI
        //    if (Interlocked.Exchange(ref _busy, 1) == 1)
        //    {
        //        e.DisposeGrabResultIfClone();
        //        return; // drop this frame if previous still processing
        //    }

        //    try
        //    {
        //        var grab = e.GrabResult;
        //        if (!grab.GrabSucceeded) return;

        //        int w = grab.Width, h = grab.Height;

        //        // Convert directly into a Mat (no extra byte[])
        //        using var srcMat = new Mat(h, w, DepthType.Cv8U, 4); // BGRA
        //        _conv.OutputPixelFormat = PixelType.BGRA8packed;
        //        _conv.Convert(srcMat.DataPointer, w * h * 4, grab);

        //        // Read current UI params safely on UI thread (quick)
        //        double alpha = 0.0;
        //        double? k1 = null;
        //        Dispatcher.Invoke(() =>
        //        {
        //            // Commit current text into Value so we read fresh numbers
        //            CommitDecimalUpDown(nudAlpha);
        //            CommitDecimalUpDown(nudK1);

        //            alpha = (double)nudAlpha.Value;
        //            k1 = (double)nudK1.Value; // make nullable if you want "no override" when empty
        //        }, DispatcherPriority.Input);

        //        // Ensure maps (rebuild only if size/alpha/k1 changed)
        //        _rect.Ensure(srcMat.Size, alpha, k1);

        //        // Remap (fast when maps are cached)
        //        using var flat = new Mat();
        //        _rect.Remap(srcMat, flat);

        //        // Build frozen bitmaps on worker thread
        //        var rawBmp = WpfCv.MatToBitmapSource(srcMat); rawBmp.Freeze();
        //        var flatBmp = WpfCv.MatToBitmapSource(flat); flatBmp.Freeze();

        //        // Assign on UI thread (tiny work)
        //        Dispatcher.BeginInvoke(() =>
        //        {
        //            VisionImage.Source = rawBmp;
        //            ConvertImage.Source = flatBmp;
        //        }, DispatcherPriority.Render);
        //    }
        //    catch (Exception ex)
        //    {
        //        Dispatcher.BeginInvoke(() => ShowException(ex));
        //    }
        //    finally
        //    {
        //        e.DisposeGrabResultIfClone();
        //        Interlocked.Exchange(ref _busy, 0);
        //    }
        //}


        private void OnImageGrabbed(object? sender, ImageGrabbedEventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new EventHandler<ImageGrabbedEventArgs>(OnImageGrabbed), sender, e.Clone());
                return;
            }
            try
            {
                var grabResult = e.GrabResult;
                if (grabResult.IsValid)
                {
                    if (!stopWatch.IsRunning || stopWatch.ElapsedMilliseconds > 33)
                    {
                        stopWatch.Restart();

                        int stride = grabResult.Width * 4;
                        byte[] pixelData = new byte[stride * grabResult.Height];

                        converter.OutputPixelFormat = PixelType.BGRA8packed;
                        var handle = GCHandle.Alloc(pixelData, GCHandleType.Pinned);
                        try { converter.Convert(handle.AddrOfPinnedObject(), pixelData.Length, grabResult); }
                        finally { handle.Free(); }

                        var bitmapSource = BitmapSource.Create(
                            grabResult.Width, grabResult.Height, 96, 96,
                            PixelFormats.Bgra32, null, pixelData, stride);

                        VisionImage.Source = bitmapSource;

                        System.Threading.Interlocked.Increment(ref _visionFrameSerial);
                        _lastFrameUtc = DateTime.UtcNow;

                        _fpsCounter++;
                        if (_fpsWatch.ElapsedMilliseconds >= 1000)
                        {
                            VM.FPS = _fpsCounter * 1000.0 / _fpsWatch.ElapsedMilliseconds;
                            _fpsCounter = 0;
                            _fpsWatch.Restart();
                        }

                        VM.Resolution = $"{bitmapSource.PixelWidth} × {bitmapSource.PixelHeight}";
                        VM.CameraLive = true;
                        VM.CameraStatus = "LIVE";
                        VM.LastFrameAt = DateTime.Now.ToString("HH:mm:ss.fff");
                    }
                }
            }
            catch (Exception ex)
            {
                ShowException(ex); VM.CameraStatus = "Error";
                VM.CameraLive = false;
            }
            finally { e.DisposeGrabResultIfClone(); }
        }

        private void OnGrabStarted(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnGrabStarted(sender, e)));
                return;
            }

            // Reset the stopwatch used to reduce the amount of displayed images. The camera may acquire images faster than the images can be displayed.

            stopWatch.Reset();

            // Do not update the device list while grabbing to reduce jitter. Jitter may occur because the GUI thread is blocked for a short time when enumerating.
            updateDeviceListTimer.Stop();

            // The camera is grabbing. Disable the grab buttons. Enable the stop button.
            EnableButtons(false, true, true);

        }

        private void OnCameraClosed(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnCameraClosed(sender, e)));
                return;
            }

            EnableButtons(false, false, false);
            //DestroyCamera();
        }

        private void OnCameraOpened(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnCameraOpened(sender, e)));
                return;
            }

            EnableButtons(true, false, false);
        }

        // Helps to set the states of all buttons.
        private void EnableButtons(bool canGrab, bool canStop, bool canEdit)
        {
            btnSingleShot.IsEnabled = canGrab && IsSingleShotSupported();
            btnContinuosShot.IsEnabled = canGrab;
            svFeatures.Visibility = canGrab || canStop ? Visibility.Visible : Visibility.Collapsed;
            btnRecord.IsEnabled = canGrab;
            cbPixelFormat.IsEnabled = canGrab && IsSingleShotSupported();
            btnSave.IsEnabled = VisionImage.Source != null && canGrab && IsSingleShotSupported();
            //sldExpoUs.IsEnabled = canGrab;
            //slAcq.IsEnabled = canGrab;
            //slGain.IsEnabled = canGrab;
            sldWidth.IsEnabled = canGrab;
            sldHeight.IsEnabled = canGrab;
            btnShowLine.IsEnabled = canGrab;
            btnShowLine.Foreground = Brushes.Gray;

            btnStop.IsEnabled = canStop;

            btnPause.IsEnabled = canEdit;
            //btnZoomIn.IsEnabled = canEdit;
            //btnZoomOut.IsEnabled = canEdit;
            btnZoom100.IsEnabled = canEdit;
            //btnZoomFit.IsEnabled = canEdit;
            if (camera != null && camera.IsConnected)
                btnConnectDevice.Content = new PackIconPhosphorIcons
                {
                    Kind = PackIconPhosphorIconsKind.PlugsConnectedBold,
                    Width = 32,
                    Height = 32
                };
            else btnConnectDevice.Content = new PackIconPhosphorIcons
            {
                Kind = PackIconPhosphorIconsKind.PlugsBold,
                Width = 32,
                Height = 32
            };

            //btnFullScreen.IsEnabled = canEdit;
            //btnShowCross.IsEnabled = canEdit;
        }

        // Checks if single shot is supported by the camera.
        public bool IsSingleShotSupported()
        {
            // Camera can be null if not yet opened
            if (camera == null)
            {
                return false;
            }

            // Camera can be closed
            if (!camera.IsOpen)
            {
                return false;
            }

            bool canSet = camera.Parameters[PLCamera.AcquisitionMode].CanSetValue("SingleFrame");
            return canSet;
        }


        private void OnConnectionLost(object? sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnConnectionLost(sender, e)));
                return;
            }

            DestroyCamera();
            UpdateDeviceTree();
        }

        private void OnConnection()
        {
            if (camera != null) DestroyCamera();

            SetupParameter();
            if (camera == null) return;
            if (camera.IsConnected && camera != null)
                EnableButtons(true, false, false);
        }

        private void DestroyCamera()
        {
            // Disable all parameter controls.
            try
            {
                if (camera != null)
                {
                    // UI disable
                }
            }
            catch (Exception exception)
            {
                ShowException(exception);
            }

            // Destroy the camera object.
            try
            {
                if (camera != null)
                {
                    camera.Close();
                    camera.Dispose();
                    camera = null;
                }
            }
            catch (Exception exception)
            {
                ShowException(exception);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            //check
            DestroyCamera();
            if (VM != null)
                VM.Dispose();
        }

        private void btnConnectDevice_Click(object sender, RoutedEventArgs e)
        {
            if (camera != null && camera.IsConnected)
            {
                // If the camera is already connected, close it.
                DestroyCamera();
                EnableButtons(false, false, false);
            }
            else
                OnConnection();
        }

        private void TreeViewItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
        }

        private void btnSingleShot_Click(object sender, RoutedEventArgs e)
        {
            OneShot();
        }

        public void OneShot()
        {
            try
            {
                if (camera == null || !camera.IsOpen)
                {
                    MessageBox.Show("Camera is not open. Please connect first.");
                    return;
                }
                // Starts the grabbing of one image.
                Configuration.AcquireSingleFrame(camera, null);
                camera.StreamGrabber.Start(1, GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
            }
            catch (Exception exception)
            {
                ShowException(exception);
            }
        }

        private void btnContinuosShot_Click(object sender, RoutedEventArgs e)
        {
            ContinuousShot(); // Start the grabbing of images until grabbing is stopped.
        }

        private void ContinuousShot()
        {
            try
            {
                // Start the grabbing of images until grabbing is stopped.
                Configuration.AcquireContinuous(camera, null);
                camera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
            }
            catch (Exception exception)
            {
                ShowException(exception);
            }
        }

        private void btnStop_Click(object sender, RoutedEventArgs e)
        {
            Stop(); // Stop the grabbing of images.
        }

        private void Stop()
        {
            // Stop the grabbing.
            try
            {
                camera.StreamGrabber.Stop();
            }
            catch (Exception exception)
            {
                ShowException(exception);
            }
        }

        private void btnRefresh_Click(object sender, RoutedEventArgs e)
        {
            SetupParameter();
            UpdateDeviceTree();
        }

        private void cbAutoScan_Checked(object sender, RoutedEventArgs e)
        {
            if (updateDeviceListTimer != null)
                updateDeviceListTimer.Start();
        }

        private void cbAutoScan_Unchecked(object sender, RoutedEventArgs e)
        {
            if (updateDeviceListTimer != null)
                updateDeviceListTimer.Stop();
        }
        private void comboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (pixelFormatParam != null)
            {
                try
                {
                    // If the parameter is readable and the combo box selection is ok ...
                    if (pixelFormatParam.IsReadable && cbPixelFormat.SelectedIndex >= 0)
                    {
                        // ... get the displayed selected enumeration value.
                        EnumValue selectedValue = cbPixelFormat.SelectedItem as EnumValue;
                        if (pixelFormatParam.CanSetValue(selectedValue.ValueName) && selectedValue.ValueName != pixelFormatParam.GetValue())
                        {
                            pixelFormatParam.TrySetValue(selectedValue.ValueName);
                        }
                    }
                }
                catch
                {
                    // Ignore any errors here.
                }
            }
        }
        private int PercentToSliderValue(double percent)
        {
            return (int)(percent * 1000);
        }

        private double SliderToPercentValue(int sliderValue)
        {
            return sliderValue / 1000.0;
        }

        private void sliderFloat_Scroll(IFloatParameter parameter, Slider slider)
        {
            if (parameter != null)
            {
                try
                {
                    if (parameter.IsWritable)
                    {
                        parameter.SetValuePercentOfRange(SliderToPercentValue((int)slider.Value));
                    }

                }
                catch
                {
                    // Ignore errors
                }
            }
        }
        private void sliderInt_Scroll(IIntegerParameter parameter, Slider slider)
        {
            if (parameter != null)
            {
                try
                {
                    if (parameter.IsWritable)
                    {
                        long value = (long)Math.Round(slider.Value);
                        parameter.SetValue(value, IntegerValueCorrection.Nearest);
                    }
                }
                catch
                {
                    // Ignore errors
                }
            }
        }
        private void sldWidth_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            sliderInt_Scroll(parameterWidth, sldWidth);
        }

        private void sldHeight_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            sliderInt_Scroll(parameterHeight, sldHeight);
        }

        private const int MID_POINT_EXPOSURE = 20000; // Value at 50% slider position

        #region handle key down event
        private void nuGain_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is MaterialDesignThemes.Wpf.DecimalUpDown nud)
            {
                ForceUpdateDecimalUpDownValue(nud);

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateGainValue(nud);
                }), DispatcherPriority.Input);
            }
        }



        private void nuExpoUs_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is MaterialDesignThemes.Wpf.DecimalUpDown nud)
            {
                ForceUpdateDecimalUpDownValue(nud);

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    UpdateFromNumericValue(nud);
                }), DispatcherPriority.Input);
            }
        }

        private void ForceUpdateDecimalUpDownValue(MaterialDesignThemes.Wpf.DecimalUpDown nud)
        {
            nud.Focus();

            if (VisualTreeHelper.GetChildrenCount(nud) > 0)
            {
                var child = VisualTreeHelper.GetChild(nud, 0);
                if (child is Decorator decorator && decorator.Child is TextBox textBox)
                {
                    if (decimal.TryParse(textBox.Text, out decimal parsed))
                    {
                        nud.Value = parsed;
                    }
                }
            }
        }
        private void UpdateGainValue(MaterialDesignThemes.Wpf.DecimalUpDown nud)
        {
            if (camera == null || !camera.IsOpen || parameterGain == null)
            {
                MessageBox.Show("Camera is not open or Gain parameter not ready.");
                return;
            }

            try
            {
                int gainValue = (int)nud.Value;

                double MIN_GAIN = parameterGain.GetMinimum();
                double MAX_GAIN = parameterGain.GetMaximum();

                gainValue = Math.Max((int)MIN_GAIN, Math.Min((int)MAX_GAIN, gainValue));
                nud.Value = gainValue;

                // Convert gain value to percent
                double gainPercent = (gainValue - MIN_GAIN) / (MAX_GAIN - MIN_GAIN) * 100.0;
                double sliderValue = PercentToSliderValue(gainPercent); // Áp dụng nếu slider scale 0–1000

                // Khắc phục không gọi ValueChanged nếu giá trị không đổi
                if (Math.Abs(slGain.Value - sliderValue) < 0.01)
                    slGain.Value = sliderValue + 0.01;

                slGain.Value = sliderValue;

                bool wasGrabbing = camera.StreamGrabber.IsGrabbing;

                if (wasGrabbing)
                    camera.StreamGrabber.Stop();

                if (parameterGain.IsWritable)
                {
                    parameterGain.SetValuePercentOfRange(gainPercent);
                }

                if (wasGrabbing)
                {
                    Configuration.AcquireContinuous(camera, null);
                    camera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
                }
            }
            catch (Exception ex)
            {
                ShowException(ex);
            }
        }

        private void UpdateFromNumericValue(MaterialDesignThemes.Wpf.DecimalUpDown nud)
        {
            if (camera == null || !camera.IsOpen)
            {
                MessageBox.Show("Camera is not open. Please connect first.");
                return;
            }

            try
            {
                int exposureValue = (int)nud.Value;


                double MIN_EXPOSURE = parameterExpo.GetMinimum();
                double MAX_EXPOSURE = parameterExpo.GetMaximum();

                exposureValue = Math.Max((int)MIN_EXPOSURE, Math.Min((int)MAX_EXPOSURE, exposureValue));
                nud.Value = exposureValue;

                double sliderPercent = ExposureValueToSliderPercent(exposureValue);
                sldExpoUs.Value = PercentToSliderValue(sliderPercent);

                double parameterPercent = (double)(exposureValue - MIN_EXPOSURE) / (MAX_EXPOSURE - MIN_EXPOSURE) * 100.0;

                if (parameterExpo != null)
                {
                    bool wasGrabbing = camera.StreamGrabber.IsGrabbing;

                    if (wasGrabbing)
                    {
                        camera.StreamGrabber.Stop();
                    }

                    // Ensure ExposureAuto is off
                    if (camera.Parameters.Contains(PLCamera.ExposureAuto))
                    {
                        var exposureAuto = camera.Parameters[PLCamera.ExposureAuto];
                        if (exposureAuto.IsWritable && exposureAuto.GetValue() != PLCamera.ExposureAuto.Off)
                        {
                            exposureAuto.SetValue(PLCamera.ExposureAuto.Off);
                        }
                    }

                    if (parameterExpo.IsWritable)
                    {
                        parameterExpo.SetValuePercentOfRange(parameterPercent);
                    }

                    if (wasGrabbing)
                    {
                        Configuration.AcquireContinuous(camera, null);
                        camera.StreamGrabber.Start(GrabStrategy.OneByOne, GrabLoop.ProvidedByStreamGrabber);
                    }
                }
            }
            catch (Exception ex)
            {
                ShowException(ex);
            }
        }


        private double ExposureValueToSliderPercent(int exposureValue)
        {
            // Get dynamic min/max from parameter
            double MIN_EXPOSURE = parameterExpo.GetMinimum();
            double MAX_EXPOSURE = parameterExpo.GetMaximum();

            // Clamp the input
            exposureValue = Math.Max((int)MIN_EXPOSURE, Math.Min((int)MAX_EXPOSURE, exposureValue));

            if (exposureValue <= MID_POINT_EXPOSURE)
            {
                // First half: reverse the curve used in ExposureSliderToParameterPercent
                double range = MID_POINT_EXPOSURE - MIN_EXPOSURE;
                double normalizedValue = (double)(exposureValue - MIN_EXPOSURE) / range;
                double curvePos = Math.Pow(normalizedValue, 1.0 / 0.7); // Reverse the 0.7 power
                return curvePos * 50.0;
            }
            else
            {
                // Second half: reverse the logarithmic scale
                double range = MAX_EXPOSURE - MID_POINT_EXPOSURE;
                double normalizedValue = (double)(exposureValue - MID_POINT_EXPOSURE) / range;
                double logPos = Math.Log10(normalizedValue * 999.0 + 1) / 3.0; // Reverse log scale
                return 50.0 + logPos * 50.0;
            }
        }
        #endregion
        private void sldExpoUs_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // Convert slider position to custom exposure mapping
            double sliderPercent = SliderToPercentValue((int)e.NewValue);
            double customPercent = ExposureSliderToParameterPercent(sliderPercent);

            // Temporarily modify the slider behavior for custom mapping
            if (parameterExpo != null)
            {

                try
                {
                    if (parameterExpo.IsWritable)
                    {
                        parameterExpo.SetValuePercentOfRange(customPercent);
                    }
                }
                catch
                {
                    // Ignore errors
                }
            }

            nuExpoUs.Value = (decimal)Math.Round(parameterExpo.GetValue(), 1);
        }

        // Convert slider percentage (0-100%) to parameter percentage with custom exposure mapping
        private double ExposureSliderToParameterPercent(double sliderPercent)
        {
            // Clamp the input
            sliderPercent = Math.Max(0, Math.Min(100, sliderPercent));

            double MIN_EXPOSURE = parameterExpo.GetMinimum();
            double MAX_EXPOSURE = parameterExpo.GetMaximum();

            int exposureValue;

            if (sliderPercent <= 50.0)
            {
                // First half: MIN to 20000 (with curve for better control)
                double normalizedPos = sliderPercent / 50.0; // 0 to 1
                double curvePos = Math.Pow(normalizedPos, 0.7); // Slight curve
                exposureValue = (int)(MIN_EXPOSURE + (MID_POINT_EXPOSURE - MIN_EXPOSURE) * curvePos);
            }
            else
            {
                // Second half: 20000 to MAX (logarithmic for wide range)
                double normalizedPos = (sliderPercent - 50.0) / 50.0; // 0 to 1
                double logPos = (Math.Pow(10, normalizedPos * 3) - 1) / 999.0;
                exposureValue = (int)(MID_POINT_EXPOSURE + (MAX_EXPOSURE - MID_POINT_EXPOSURE) * logPos);
            }

            // Convert exposure value back to linear parameter percentage
            double parameterPercent = (double)(exposureValue - MIN_EXPOSURE) / (MAX_EXPOSURE - MIN_EXPOSURE) * 100.0;
            return parameterPercent;
        }
        private void slGain_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {

            sliderFloat_Scroll(parameterGain, slGain);

            nuGain.Value = (decimal)Math.Round(parameterGain.GetValue(), 3);

        }
        private int GetDecimalPlacesFromFormat(string format)
        {
            if (format.StartsWith("F") && int.TryParse(format.Substring(1), out int digits))
                return digits;
            return 2;
        }

        private void NumberOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !IsTextNumeric(e.Text);
        }

        private void NumberOnly_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string text = (string)e.DataObject.GetData(typeof(string));
                if (!IsTextNumeric(text))
                {
                    e.CancelCommand();
                }
            }
            else
            {
                e.CancelCommand();
            }
        }

        private bool IsTextNumeric(string text)
        {
            return text.All(c => char.IsDigit(c));
        }
        private void TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                e.Handled = true; // chặn space
            }
        }
        #region extract line logic 

        private LineToolController _lineTool;
        private void btnShowLine_Click(object sender, RoutedEventArgs e)
        {
            _lineTool.Toggle();

            btnShowLine.Foreground = _lineTool.IsActive
                ? new Media.SolidColorBrush(Media.Color.FromRgb(0x67, 0x3A, 0xB7)) // #673AB7
                : Media.Brushes.Gray;
        }

        #endregion

        private void btnSave_Click(object sender, RoutedEventArgs e)
        {
            if (VisionImage.Source is BitmapSource bitmapSource)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "PNG Files (*.png)|*.png",
                    DefaultExt = ".png",
                    FileName = "image.png"
                };

                if (dialog.ShowDialog() == true)
                {
                    SaveBitmapSourceAsPng(bitmapSource, dialog.FileName);
                }
            }
            else
            {
                MessageBox.Show("No image to save.");
            }
        }
        private void SaveBitmapSourceAsPng(BitmapSource bitmapSource, string filePath)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmapSource));

            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                encoder.Save(fileStream);
            }

            MessageBox.Show($"Image saved to: {filePath}");

        }

        private void btnZoomFit_Click(object sender, RoutedEventArgs e)
        {
            if (ConvertImage.Source is not BitmapSource src)
            {
                MessageBox.Show("No image loaded.");
                return;
            }

            // 1) Get side length of the first (visible) square in overlay coords
            Rect firstSquare = _squareTool?.GetSquare() ?? Rect.Empty;
            if (firstSquare.IsEmpty || firstSquare.Width <= 0 || firstSquare.Height <= 0)
            {
                MessageBox.Show("Draw the first square first.");
                return;
            }
            double side = Math.Min(firstSquare.Width, firstSquare.Height); // enforce perfect square

            // 2) Compute the displayed image rect inside the Image control (handles Stretch & DPI)
            Rect displayed = GetDisplayedImageRect(ConvertImage, src);

            // keep the same size, but clamp if larger than displayed image area
            double sideClamped = Math.Min(side, Math.Min(displayed.Width, displayed.Height));

            // 3) Build the second (invisible) square centered on the displayed image
            double left = displayed.Left + (displayed.Width - sideClamped) / 2.0;
            double top = displayed.Top + (displayed.Height - sideClamped) / 2.0;
            Rect centerSquareOnOverlay = new Rect(left, top, sideClamped, sideClamped);

            // 4) Map to pixel rect and save
            if (!TryGetSquarePixelRect(src, ConvertImage, OverlayCanvasConvert, centerSquareOnOverlay, out var cropRect))
            {
                MessageBox.Show("Centered square is outside the image.");
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG Files (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "image_region_center.png"
            };

            if (dialog.ShowDialog() == true)
            {
                SaveCroppedRegionAsPng(src, cropRect, dialog.FileName);
                MessageBox.Show($"Image saved to: {dialog.FileName}");
            }
        }

        private static Rect GetDisplayedImageRect(Image imageControl, BitmapSource src)
        {
            // bitmap DIP size (accounts for non-96 DPI)
            double dipPerPxX = 96.0 / (src.DpiX == 0 ? 96.0 : src.DpiX);
            double dipPerPxY = 96.0 / (src.DpiY == 0 ? 96.0 : src.DpiY);
            double bmpDipW = src.PixelWidth * dipPerPxX;
            double bmpDipH = src.PixelHeight * dipPerPxY;

            double cw = imageControl.ActualWidth;
            double ch = imageControl.ActualHeight;

            double scaleX, scaleY, offsetX, offsetY;
            switch (imageControl.Stretch)
            {
                case Stretch.None:
                    scaleX = scaleY = 1.0;
                    offsetX = 0.0; offsetY = 0.0;
                    break;

                case Stretch.Fill:
                    scaleX = cw / bmpDipW;
                    scaleY = ch / bmpDipH;
                    offsetX = 0.0; offsetY = 0.0;
                    break;

                case Stretch.Uniform:
                    {
                        double s = Math.Min(cw / bmpDipW, ch / bmpDipH);
                        scaleX = scaleY = s;
                        offsetX = (cw - bmpDipW * s) * 0.5;
                        offsetY = (ch - bmpDipH * s) * 0.5;
                        break;
                    }

                case Stretch.UniformToFill:
                    {
                        double s = Math.Max(cw / bmpDipW, ch / bmpDipH);
                        scaleX = scaleY = s;
                        offsetX = (cw - bmpDipW * s) * 0.5;
                        offsetY = (ch - bmpDipH * s) * 0.5;
                        break;
                    }

                default:
                    scaleX = scaleY = 1.0;
                    offsetX = offsetY = 0.0;
                    break;
            }

            double dispW = bmpDipW * scaleX;
            double dispH = bmpDipH * scaleY;
            return new Rect(offsetX, offsetY, dispW, dispH); // in Image-control coordinates (same as overlay)
        }

        private void btnZoomIn_Click(object sender, RoutedEventArgs e)
        {
            const double knownSquareSizeMm = 200.0; // real side of your square

            if (ConvertImage.Source is not BitmapSource src)
            {
                MessageBox.Show("No image loaded.");
                return;
            }

            // Get square in overlay coords
            Rect squareOverlay = _squareTool?.GetSquare() ?? Rect.Empty;
            if (squareOverlay.IsEmpty || squareOverlay.Width <= 0 || squareOverlay.Height <= 0)
            {
                MessageBox.Show("Square is empty.");
                return;
            }

            // Map overlay -> source pixels
            if (!TryGetSquarePixelRect(src, ConvertImage, OverlayCanvasConvert, squareOverlay, out var rectPx))
            {
                MessageBox.Show("Square is outside the image.");
                return;
            }

            // mm per pixel from the calibration square (use avg of W/H for stability)
            double squarePxSide = 0.5 * (rectPx.Width + rectPx.Height);
            if (squarePxSide <= 0)
            {
                MessageBox.Show("Square pixel size is zero.");
                return;
            }

            double mmPerPx = knownSquareSizeMm / squarePxSide;

            // Pixel distances from square to image edges
            int leftPx = rectPx.X;
            int topPx = rectPx.Y;
            int rightPx = src.PixelWidth - (rectPx.X + rectPx.Width);
            int bottomPx = src.PixelHeight - (rectPx.Y + rectPx.Height);

            // Convert to mm
            double leftMm = leftPx * mmPerPx;
            double topMm = topPx * mmPerPx;
            double rightMm = rightPx * mmPerPx;
            double bottomMm = bottomPx * mmPerPx;

            // (Optional) full image size in mm
            double imageWidthMm = src.PixelWidth * mmPerPx;
            double imageHeightMm = src.PixelHeight * mmPerPx;

            MessageBox.Show(
                $"Distances from square to image edges (mm):\n" +
                $"  Left:   {leftMm:F3}\n" +
                $"  Top:    {topMm:F3}\n" +
                $"  Right:  {rightMm:F3}\n" +
                $"  Bottom: {bottomMm:F3}\n\n" +
                $"Image size: {imageWidthMm:F3} × {imageHeightMm:F3} mm");
        }

        private void btnZoomOut_Click(object sender, RoutedEventArgs e)
        {
            const double knownSquareSizeMm = 200.0; // your real-world square side

            if (ConvertImage.Source is not BitmapSource bitmapSource)
            {
                MessageBox.Show("No image loaded.");
                return;
            }

            Rect squareOverlay = _squareTool?.GetSquare() ?? Rect.Empty;
            if (squareOverlay.IsEmpty || squareOverlay.Width <= 0 || squareOverlay.Height <= 0)
            {
                MessageBox.Show("Square is empty.");
                return;
            }

            if (!TryGetSquarePixelRect(bitmapSource, ConvertImage, OverlayCanvasConvert, squareOverlay, out var cropRect))
            {
                MessageBox.Show("Square is outside the image.");
                return;
            }

            // Use average in case of rounding to keep it stable
            double squarePx = 0.5 * (cropRect.Width + cropRect.Height);
            if (squarePx <= 0)
            {
                MessageBox.Show("Square pixel size is zero.");
                return;
            }

            double mmPerPx = knownSquareSizeMm / squarePx;
            double pxPerMm = 1.0 / mmPerPx;

            double imageWidthMm = mmPerPx * bitmapSource.PixelWidth;
            double imageHeightMm = mmPerPx * bitmapSource.PixelHeight;

            MessageBox.Show(
                $"Scale:\n  {mmPerPx:F6} mm/px  ({pxPerMm:F3} px/mm)\n\n" +
                $"Image size:\n  Width:  {imageWidthMm:F3} mm\n  Height: {imageHeightMm:F3} mm");
        }
        #region Python connect

        private Process _py;
        private string _workDir;
        private string _pythonExe;
        private string _pyScript;
        private string _loadedImagePath;
        private readonly DispatcherTimer _debounce;
        private CancellationTokenSource _cts;

        private void btnStartDebugging_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select fisheye image",
                Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff"
            };
            if (dlg.ShowDialog() == true)
            {
                _loadedImagePath = dlg.FileName;
                DebugImage.Source = LoadBitmap(_loadedImagePath);

                // Kick an initial conversion with current slider values
                _debounce.Stop();
                _debounce.Start();
            }
        }
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // Debounce rapid slider changes to avoid spawning too many python processes
            if (_loadedImagePath == null) return;
            _debounce.Stop();
            _debounce.Start();
        }
        private async Task ConvertAndShowAsync()
        {
            if (string.IsNullOrEmpty(_loadedImagePath)) return;

            // Validate python + script once
            if (!File.Exists(_pythonExe)) { Log($"[err] Python not found: {_pythonExe}"); return; }
            if (!File.Exists(_pyScript)) { Log($"[err] main.py not found: {_pyScript}"); return; }

            // Prepare output path (unique to avoid file locks). You can reuse a fixed path if you prefer.
            var outDir = Path.Combine(_workDir, "py_out");
            Directory.CreateDirectory(outDir);
            var outFile = Path.Combine(outDir, $"out_{DateTime.Now:HHmmss_fff}.png");

            // Read current slider values
            int fov = (int)sldFov.Value;
            int pfov = (int)sldPFov.Value;

            Debug.WriteLine($"Converting FOV={fov}, pFOV={pfov} for image: {_loadedImagePath}");

            // Cancel any previous run still pending
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            try
            {
                var ok = await RunPythonAsync(fov, pfov, _loadedImagePath, outFile, ct);
                if (!ok) return;

                // Load the output into WPF Image (no file lock)
                var bmp = LoadBitmap(outFile);
                if (bmp != null)
                {
                    PyConvertImage.Source = bmp;
                    Log($"FOV={fov}, pFOV={pfov} → {System.IO.Path.GetFileName(outFile)}");
                }
            }
            catch (OperationCanceledException)
            {
                // Swallow — a newer conversion started
            }
            catch (Exception ex)
            {
                Log("[err] " + ex.Message);
            }
        }

        private async Task<bool> RunPythonAsync(int fov, int pfov, string input, string output, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _pythonExe,
                Arguments = $"-u \"{_pyScript}\" --fov {fov} --pfov {pfov} --input \"{input}\" --output \"{output}\"",
                WorkingDirectory = _workDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

            var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            proc.OutputDataReceived += (_, ev) => { if (ev.Data != null) Log(ev.Data); };
            proc.ErrorDataReceived += (_, ev) => { if (ev.Data != null) Log("[err] " + ev.Data); };

            ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

#if NET6_0_OR_GREATER
            await proc.WaitForExitAsync(ct);
            return proc.ExitCode == 0;
#else
        await Task.Run(() => { proc.WaitForExit(); }, ct);
        return proc.ExitCode == 0;
#endif
        }

        private BitmapImage LoadBitmap(string path)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;            // release file after load
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                Log("[err] " + ex.Message);
                return null;
            }
        }

        private void Log(string line)
        {
            Dispatcher.BeginInvoke(() =>
            {
                rtbDebug.AppendText(line + Environment.NewLine);
                rtbDebug.ScrollToEnd();
            });
        }
        private async Task<string> RunAutoFlatAsync(string inputPath, double scale = 1.0, CancellationToken ct = default)
        {
            // Resolve paths (same style you used in RunPythonWithArgs)
            var netOut = AppContext.BaseDirectory;                        // ...\bin\x64\Debug\netX.0-windowsY.0\
            var workDir = Path.GetFullPath(Path.Combine(netOut, @"..\"));  // ...\bin\x64\Debug\
            var python = Path.Combine(workDir, @".venv\Scripts\python.exe");
            var mainPy = Path.Combine(workDir, "main.py");

            if (!File.Exists(python)) throw new FileNotFoundException($"Python not found: {python}");
            if (!File.Exists(mainPy)) throw new FileNotFoundException($"main.py not found: {mainPy}");
            if (!File.Exists(inputPath)) throw new FileNotFoundException($"Input not found: {inputPath}");

            // Unique output path
            var outDir = Path.Combine(workDir, "py_out");
            Directory.CreateDirectory(outDir);
            var outFile = Path.Combine(outDir, $"flat_{DateTime.Now:HHmmss_fff}.png");

            var psi = new ProcessStartInfo
            {
                FileName = python,
                Arguments =
                    $"-u \"{mainPy}\" --mode autoflat " +
                    $"--input \"{inputPath}\" --output \"{outFile}\" --scale {scale.ToString(CultureInfo.InvariantCulture)}",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

            proc.OutputDataReceived += (_, e) => { if (e.Data != null) Log(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Log("[err] " + e.Data); };

            // optional cancel via your _cts if you want
            ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

#if NET6_0_OR_GREATER
            await proc.WaitForExitAsync(ct);
#else
    await Task.Run(() => proc.WaitForExit(), ct);
#endif

            if (proc.ExitCode != 0)
                throw new InvalidOperationException("Autoflat process failed.");

            return outFile;
        }
        private async void btnStopDebugging_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_loadedImagePath))
            {
                MessageBox.Show("Please load an image first.");
                return;
            }

            try
            {
                // optional: cancel any pending runs
                _cts?.Cancel();
                _cts = new CancellationTokenSource();

                // run autoflat (adjust scale if you want a different output size)
                var outPath = await RunAutoFlatAsync(_loadedImagePath, scale: 1.0, _cts.Token);

                // show result in your preview
                var bmp = LoadBitmap(outPath);
                if (bmp != null)
                {
                    PyConvertImage.Source = bmp;
                    Log($"[autoflat] OK → {System.IO.Path.GetFileName(outPath)}");
                }
            }
            catch (OperationCanceledException) { /* ignored */ }
            catch (Exception ex)
            {
                Log("[err] " + ex.Message);
            }
        }

        private void sldFov_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            int fov = (int)e.NewValue;
            int pfov = (int)sldPFov.Value;  // read the other slider's current value
            RunPythonWithArgs(fov, pfov);
        }

        private void sldPFov_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            int pfov = (int)e.NewValue;
            int fov = (int)sldFov.Value;    // read the other slider's current value
            RunPythonWithArgs(fov, pfov);
        }
        private void RunPythonWithArgs(int fov, int pfov)
        {
            // Resolve paths (same logic you already use)
            var netOut = AppContext.BaseDirectory;                       // ...\bin\x64\Debug\net8.0-windows7.0\
            var workDir = Path.GetFullPath(Path.Combine(netOut, @"..\")); // ...\bin\x64\Debug\
            var pythonPath = Path.Combine(workDir, @".venv\Scripts\python.exe");
            var mainPy = Path.Combine(workDir, "main.py");

            if (!File.Exists(pythonPath)) { MessageBox.Show($"Python not found:\n{pythonPath}"); return; }
            if (!File.Exists(mainPy)) { MessageBox.Show($"main.py not found:\n{mainPy}"); return; }

            var psi = new ProcessStartInfo
            {
                FileName = pythonPath,
                Arguments = $"-u \"{mainPy}\" {fov} {pfov}",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            var proc = new Process { StartInfo = psi };

            proc.OutputDataReceived += (s, ev) =>
            {
                if (ev.Data == null) return;
                Dispatcher.BeginInvoke(() =>
                {
                    rtbDebug.Document.Blocks.Clear();   // show only the latest value
                    rtbDebug.AppendText(ev.Data + "\n");
                    rtbDebug.ScrollToEnd();
                });
            };

            proc.ErrorDataReceived += (s, ev) =>
            {
                if (ev.Data == null) return;
                Dispatcher.BeginInvoke(() =>
                {
                    rtbDebug.Document.Blocks.Clear();
                    rtbDebug.AppendText("[err] " + ev.Data + "\n");
                    rtbDebug.ScrollToEnd();
                });
            };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            // optional: no WaitForExit to keep UI responsive
        }


        #endregion


        private Mat _srcMat;

        private void btnConvert_Click(object sender, RoutedEventArgs e)
        {
            // Commit both controls so Value reflects what’s currently typed
            CommitDecimalUpDown(nudAlpha);
            CommitDecimalUpDown(nudK1);

            // Read the decimals
            decimal alphaDec = nudAlpha.Value;   // non-nullable decimal
            decimal k1Dec = nudK1.Value;      // same here (MaterialDesign’s Value is decimal)

            // Do your convert with these values
            if (VisionImage.Source is BitmapSource bs)
            {
                using var src = WpfCv.BitmapSourceToMat(bs);
                using var flat = FlatImage.MakeFlat(src,
                                   cropValidRoi: (double)alphaDec == 0.0,
                                   alpha: (double)alphaDec,
                                   k1Override: (double)k1Dec);
                ConvertImage.Source = WpfCv.MatToBitmapSource(flat);
            }
        }

        private static void CommitDecimalUpDown(DecimalUpDown nud)
        {
            if (nud == null) return;

            // Try to update the inner TextBox binding (if any)
            nud.ApplyTemplate();
            if (FindDescendant<TextBox>(nud) is TextBox tb)
            {
                // First try to update a binding (if Value/Text is data-bound)
                BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.UpdateSource();

                // If not bound, parse the text yourself and assign to Value
                var s = tb.Text?.Trim();
                if (!string.IsNullOrEmpty(s) &&
                    (decimal.TryParse(s, NumberStyles.Any, CultureInfo.CurrentCulture, out var v) ||
                     decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v)))
                {
                    nud.Value = v; // this commits the text -> Value
                }
            }
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T t) return t;
                var match = FindDescendant<T>(child);
                if (match != null) return match;
            }
            return null;
        }

        private void btnCut_Click(object sender, RoutedEventArgs e)
        {
            _squareTool.Toggle();
        }
        private decimal _alpha = 1.0M;
        private decimal? _k1Override = -0.11M;   // set null to use default from FlatImage

        private void Params_KeyDown(object sender, KeyEventArgs e)
        {

        }

        private void btnSaveConvertImg_Click(object sender, RoutedEventArgs e)
        {
            if (ConvertImage.Source is not BitmapSource bitmapSource)
            {
                MessageBox.Show("No image to save.");
                return;
            }

            var square = _squareTool?.GetSquare() ?? Rect.Empty;
            if (square.IsEmpty || square.Width <= 0 || square.Height <= 0)
            {
                MessageBox.Show("Square is empty.");
                return;
            }

            if (!TryGetSquarePixelRect(bitmapSource, ConvertImage, OverlayCanvasConvert, square, out var cropRect))
            {
                MessageBox.Show("Square is outside the image.");
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG Files (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "image_region.png"
            };

            if (dialog.ShowDialog() == true)
            {
                SaveCroppedRegionAsPng(bitmapSource, cropRect, dialog.FileName);
                MessageBox.Show($"Image saved to: {dialog.FileName}");
            }
        }
        /// <summary>
        /// Maps the overlay square (canvas coords) to source bitmap pixel rect,
        /// handling Image.Stretch=Uniform and letterboxing.
        /// </summary>
        private static bool TryGetSquarePixelRect(
            BitmapSource src,
            Image imageControl,
            Canvas overlayCanvas,
            Rect squareOnOverlay,
            out Int32Rect pixelRect)
        {
            pixelRect = new Int32Rect(0, 0, 0, 0);
            if (src == null || imageControl == null || overlayCanvas == null) return false;

            // 1) Transform overlay -> Image-control coordinates
            // (Assumes both are in the same visual tree; if you co-host them in the same Grid, you're good.)
            GeneralTransform t = overlayCanvas.TransformToVisual(imageControl);
            Rect rImg = t.TransformBounds(squareOnOverlay);

            // 2) Bitmap size in DIP (accounts for bitmap DPI != 96)
            double dipPerPxX = 96.0 / (src.DpiX == 0 ? 96.0 : src.DpiX);
            double dipPerPxY = 96.0 / (src.DpiY == 0 ? 96.0 : src.DpiY);
            double bmpDipW = src.PixelWidth * dipPerPxX;
            double bmpDipH = src.PixelHeight * dipPerPxY;

            // 3) How the bitmap is displayed inside the Image
            double ctrlW = imageControl.ActualWidth;
            double ctrlH = imageControl.ActualHeight;
            if (bmpDipW <= 0 || bmpDipH <= 0 || ctrlW <= 0 || ctrlH <= 0) return false;

            double scaleX, scaleY, offsetX, offsetY;
            switch (imageControl.Stretch)
            {
                case Stretch.None:
                    scaleX = 1.0; scaleY = 1.0;
                    // Image draws at its DIP size; default placement is top-left of the Image control
                    offsetX = 0.0;
                    offsetY = 0.0;
                    break;

                case Stretch.Fill:
                    scaleX = ctrlW / bmpDipW;
                    scaleY = ctrlH / bmpDipH;
                    offsetX = 0.0;
                    offsetY = 0.0;
                    break;

                case Stretch.Uniform:
                    {
                        double s = Math.Min(ctrlW / bmpDipW, ctrlH / bmpDipH);
                        scaleX = s; scaleY = s;
                        offsetX = (ctrlW - bmpDipW * s) * 0.5;
                        offsetY = (ctrlH - bmpDipH * s) * 0.5;
                    }
                    break;

                case Stretch.UniformToFill:
                    {
                        double s = Math.Max(ctrlW / bmpDipW, ctrlH / bmpDipH);
                        scaleX = s; scaleY = s;
                        // Offsets can be negative here (image extends beyond the control)
                        offsetX = (ctrlW - bmpDipW * s) * 0.5;
                        offsetY = (ctrlH - bmpDipH * s) * 0.5;
                    }
                    break;

                default:
                    return false;
            }

            // 4) Convert Image-control DIPs -> bitmap pixels
            //    Divide by scale (DIP->displayed DIP) and by dipPerPx (DIP->px)
            double pxLeftD = (rImg.Left - offsetX) / (scaleX * dipPerPxX);
            double pxTopD = (rImg.Top - offsetY) / (scaleY * dipPerPxY);
            double pxRightD = (rImg.Right - offsetX) / (scaleX * dipPerPxX);
            double pxBottomD = (rImg.Bottom - offsetY) / (scaleY * dipPerPxY);

            int pxLeft = (int)Math.Floor(pxLeftD);
            int pxTop = (int)Math.Floor(pxTopD);
            int pxRight = (int)Math.Ceiling(pxRightD);
            int pxBottom = (int)Math.Ceiling(pxBottomD);

            // 5) Clamp to bitmap bounds
            pxLeft = Math.Max(0, Math.Min(pxLeft, src.PixelWidth));
            pxTop = Math.Max(0, Math.Min(pxTop, src.PixelHeight));
            pxRight = Math.Max(0, Math.Min(pxRight, src.PixelWidth));
            pxBottom = Math.Max(0, Math.Min(pxBottom, src.PixelHeight));

            int w = pxRight - pxLeft;
            int h = pxBottom - pxTop;
            if (w <= 0 || h <= 0) return false;

            pixelRect = new Int32Rect(pxLeft, pxTop, w, h);
            return true;
        }


        private static void SaveCroppedRegionAsPng(BitmapSource bitmapSource, Int32Rect cropRect, string filePath)
        {
            var cropped = new CroppedBitmap(bitmapSource, cropRect);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(cropped));

            using var fs = new FileStream(filePath, FileMode.Create);
            encoder.Save(fs);
        }

        private async void btnRecord_Click(object sender, RoutedEventArgs e)
        {
            var vm = VM;
            if (vm == null) { MessageBox.Show("VM not ready"); return; }

            // Build positions programmatically
            var points = GridPlanner.BuildGrid(
       vm.XMinMm, vm.XMaxMm,
       vm.YMinMm, vm.YMaxMm,
       vm.TileSizeMm,         // step
       vm.SnakeScan,
       vm.StartAt,            // StartCorner
       vm.AnchorAtBounds);    // true = anchor on bounds

            var tiles = new List<BitmapSource>(points.Count);

            // Run the sequence as before
            var cts = new CancellationTokenSource();
            try
            {
                bool ok = await vm.RunSequenceAsync(
                    points,
                    perPointAction: async (index, ct) =>
                    {
                        var tile = await CaptureConvertCropAsync(vm.PerStepTimeoutMs, ct);
                        tiles.Add(tile);
                    },
                    perStepTimeoutMs: vm.PerStepTimeoutMs,
                    externalCt: cts.Token);

                if (!ok) { MessageBox.Show(vm.LastArrivedNote ?? "Sequence aborted."); return; }
            }
            finally { cts.Dispose(); }

            // Merge using workspace + tile size (not “unique X/Y”)
            var merged = MergeTilesUsingAnchors(
                tiles, points, vm.XMinMm, vm.XMaxMm, vm.YMinMm, vm.YMaxMm, vm.TileSizeMm);

            if (merged == null) { MessageBox.Show("Failed to merge."); return; }

            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG Files (*.png)|*.png", DefaultExt = ".png", FileName = "merged.png" };
            if (dlg.ShowDialog() == true)
            {
                SaveMergeImgAsPng(merged, dlg.FileName);
                MessageBox.Show("Saved: " + dlg.FileName);
            }
        }

        private async Task<BitmapSource> CaptureConvertCropAsync(int timeoutMs, CancellationToken ct)
        {
            // 1) OneShot + wait for fresh frame
            int before = System.Threading.Interlocked.CompareExchange(ref _visionFrameSerial, 0, 0);
            await Dispatcher.InvokeAsync(() => OneShot());
            await WaitForNewVisionFrameAsync(before, timeoutMs, ct);

            // 2) Snapshot current VisionImage + parameters (UI thread)
            decimal alphaDec = 0m, k1Dec = 0m;
            BitmapSource visionCopy = await Dispatcher.InvokeAsync(() =>
            {
                CommitDecimalUpDown(nudAlpha);
                CommitDecimalUpDown(nudK1);
                alphaDec = nudAlpha.Value;
                k1Dec = nudK1.Value;

                var bs = VisionImage.Source as BitmapSource;
                if (bs == null) throw new InvalidOperationException("VisionImage has no image.");

                // Make a thread-safe copy
                var wb = new WriteableBitmap(bs);
                wb.Freeze();
                return (BitmapSource)wb;
            });

            // 3) Heavy work OFF the UI thread: flatten
            BitmapSource flatBs = await Task.Run(() =>
            {
                using (var srcMat = WpfCv.BitmapSourceToMat(visionCopy))
                using (var flatMat = FlatImage.MakeFlat(srcMat,
                                      cropValidRoi: (double)alphaDec == 0.0,
                                      alpha: (double)alphaDec,
                                      k1Override: (double)k1Dec))
                {
                    var outBs = WpfCv.MatToBitmapSource(flatMat);
                    outBs.Freeze();
                    return outBs;
                }
            }, ct);

            // 4) Update ConvertImage on UI
            await Dispatcher.InvokeAsync(() => { ConvertImage.Source = flatBs; });

            // 5) Crop centered square (UI thread, uses your overlay helpers)
            return await Dispatcher.InvokeAsync(() =>
            {
                var src = ConvertImage.Source as BitmapSource;
                if (src == null) throw new InvalidOperationException("No flat image to crop.");

                Rect firstSquare = _squareTool?.GetSquare() ?? Rect.Empty;
                if (firstSquare.IsEmpty || firstSquare.Width <= 0 || firstSquare.Height <= 0)
                    throw new InvalidOperationException("Draw the first square (size reference) before running.");

                double side = Math.Min(firstSquare.Width, firstSquare.Height);
                Rect displayed = GetDisplayedImageRect(ConvertImage, src);
                double sideClamped = Math.Min(side, Math.Min(displayed.Width, displayed.Height));

                double left = displayed.Left + (displayed.Width - sideClamped) / 2.0;
                double top = displayed.Top + (displayed.Height - sideClamped) / 2.0;
                Rect centerSquareOnOverlay = new Rect(left, top, sideClamped, sideClamped);

                if (!TryGetSquarePixelRect(src, ConvertImage, OverlayCanvasConvert, centerSquareOnOverlay, out var cropRect))
                    throw new InvalidOperationException("Centered square is outside the image.");

                // Round & clamp (avoid CS0121 and CroppedBitmap bounds issues)
                int x = (int)Math.Round((double)cropRect.X, MidpointRounding.AwayFromZero);
                int y = (int)Math.Round((double)cropRect.Y, MidpointRounding.AwayFromZero);
                int w = (int)Math.Round((double)cropRect.Width, MidpointRounding.AwayFromZero);
                int h = (int)Math.Round((double)cropRect.Height, MidpointRounding.AwayFromZero);

                x = Math.Max(0, Math.Min(x, src.PixelWidth - 1));
                y = Math.Max(0, Math.Min(y, src.PixelHeight - 1));
                w = Math.Max(1, Math.Min(w, src.PixelWidth - x));
                h = Math.Max(1, Math.Min(h, src.PixelHeight - y));

                var cb = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
                cb.Freeze();
                return (BitmapSource)cb;
            });
        }

        // ==== Wait for a new grabbed frame to show up in VisionImage =====
        private async Task WaitForNewVisionFrameAsync(int previousSerial, int timeoutMs, CancellationToken ct)
        {
            var start = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int now = System.Threading.Interlocked.CompareExchange(ref _visionFrameSerial, 0, 0);
                if (now != previousSerial) return;

                if ((DateTime.UtcNow - start).TotalMilliseconds > timeoutMs)
                    throw new OperationCanceledException("Waiting for frame timed out.");

                await Task.Delay(20, ct);
            }

        }

        // ==== Merge by XY: grid from unique X and Y lists =================
        private static BitmapSource MergeTilesUsingAnchors(
            IReadOnlyList<BitmapSource> tiles,
            IReadOnlyList<(double x, double y)> positions,
            double xMin, double xMax, double yMin, double yMax,
            double stepMm)
        {
            if (tiles == null || positions == null || tiles.Count == 0 || tiles.Count != positions.Count)
                return null;

            int cols = (int)Math.Round((xMax - xMin) / stepMm) + 1; // inclusive ends
            int rows = (int)Math.Round((yMax - yMin) / stepMm) + 1;

            int tileW = tiles[0].PixelWidth;
            int tileH = tiles[0].PixelHeight;

            var wb = new WriteableBitmap(tileW * cols, tileH * rows, 96, 96, PixelFormats.Bgra32, null);

            for (int i = 0; i < tiles.Count; i++)
            {
                var (mx, my) = positions[i];

                // top row has max Y ⇒ row index 0; col index grows to the right
                int ix = (int)Math.Round((xMax - mx) / stepMm);
                int iy = (int)Math.Round((yMax - my) / stepMm);

                ix = Math.Clamp(ix, 0, cols - 1);
                iy = Math.Clamp(iy, 0, rows - 1);

                var src = EnsureBgra32(tiles[i]);
                int stride = src.PixelWidth * 4;
                var buf = new byte[stride * src.PixelHeight];
                src.CopyPixels(buf, stride, 0);

                var dstRect = new Int32Rect(ix * tileW, iy * tileH, tileW, tileH);
                wb.WritePixels(dstRect, buf, stride, 0);
            }

            return wb;
        }

        // ==== Helpers =====================================================
        private static BitmapSource EnsureBgra32(BitmapSource src)
        {
            if (src.Format == PixelFormats.Bgra32) return src;
            var fcb = new FormatConvertedBitmap();
            fcb.BeginInit();
            fcb.Source = src;
            fcb.DestinationFormat = PixelFormats.Bgra32;
            fcb.EndInit();
            return fcb;
        }

        private static List<(double x, double y)> ParsePointsForMerge(string text)
        {
            var list = new List<(double x, double y)>();
            if (string.IsNullOrWhiteSpace(text)) return list;

            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var parts = line.Trim().Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                double x, y;
                if (parts.Length >= 2 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y))
                {
                    list.Add((x, y));
                }
            }
            return list;
        }

        private static void SaveMergeImgAsPng(BitmapSource src, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(src));
            using (var fs = File.Open(path, FileMode.Create, FileAccess.Write))
                encoder.Save(fs);
        }

    }
}