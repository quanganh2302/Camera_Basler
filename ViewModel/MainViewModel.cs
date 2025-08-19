using Dynamic_Control_Camera_Basler.Model;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace Dynamic_Control_Camera_Basler.ViewModel
{
    public class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        private Motion.AcsMotorService _motor;

        // Axis mapping
        private const int AxisY = 0;
        private const int AxisX = 1;

        // ---------------- Jog (unchanged) ----------------
        private double _jogSpeed = 10.0; // units per second
        public double JogSpeed
        {
            get => _jogSpeed;
            set { if (_jogSpeed != value) { _jogSpeed = value; OnPropertyChanged(); } }
        }
        public double MinJogSpeed { get; } = 0.0;
        public double MaxJogSpeed { get; } = 200;
        public double JogTick { get; } = 1.0;

        // ---------------- ABS velocity ----------------
        public double MinAbsVel { get; } = 1;     // adjust to your safe range
        public double MaxAbsVel { get; } = 500;

        private double _velX = 20, _velY = 20;
        public double VelX
        {
            get => _velX;
            set { var v = Clamp(value, MinAbsVel, MaxAbsVel); if (_velX != v) { _velX = v; OnPropertyChanged(); } }
        }
        public double VelY
        {
            get => _velY;
            set { var v = Clamp(value, MinAbsVel, MaxAbsVel); if (_velY != v) { _velY = v; OnPropertyChanged(); } }
        }

        // ---------------- Profile Acc/Dec (applied on Enter) ----------------
        public double MinAccDec { get; } = 1;      // tune these to your machine
        public double MaxAccDec { get; } = 5000;

        private double _accX = 1000, _accY = 1000, _decX = 1000, _decY = 1000;
        public double AccX { get => _accX; set { var v = Clamp(value, MinAccDec, MaxAccDec); if (_accX != v) { _accX = v; OnPropertyChanged(); } } }
        public double AccY { get => _accY; set { var v = Clamp(value, MinAccDec, MaxAccDec); if (_accY != v) { _accY = v; OnPropertyChanged(); } } }
        public double DecX { get => _decX; set { var v = Clamp(value, MinAccDec, MaxAccDec); if (_decX != v) { _decX = v; OnPropertyChanged(); } } }
        public double DecY { get => _decY; set { var v = Clamp(value, MinAccDec, MaxAccDec); if (_decY != v) { _decY = v; OnPropertyChanged(); } } }

        private static double Clamp(double v, double min, double max)
            => v < min ? min : (v > max ? max : v);

        private CancellationTokenSource _runCts;

        private bool _lastArrivedOk;
        public bool LastArrivedOk { get => _lastArrivedOk; set { _lastArrivedOk = value; OnPropertyChanged(); } }

        private string _lastArrivedNote;
        public string LastArrivedNote { get => _lastArrivedNote; set { _lastArrivedNote = value; OnPropertyChanged(); } }

        // Workspace → sequence
        public enum StartCorner { TopLeft, TopRight, BottomLeft, BottomRight }
        public StartCorner StartAt { get; set; } = StartCorner.TopRight;
        public bool AnchorAtBounds { get; set; } = true;

        private string _sequencePointsText = "200,100\r\n200,-100\r\n0,0";
        public double XMinMm { get; set; } = -200;
        public double XMaxMm { get; set; } = 200;
        public double YMinMm { get; set; } = -100;
        public double YMaxMm { get; set; } = 100;
        public double TileSizeMm { get; set; } = 200;
        public bool SnakeScan { get; set; } = true;

        public void RebuildSequenceFromWorkspace()
        {
            var pts = GridPlanner.BuildGrid(
                XMinMm, XMaxMm,
                YMinMm, YMaxMm,
                TileSizeMm,
                SnakeScan,
                StartAt,
                AnchorAtBounds);

            SequencePointsText = string.Join("\r\n",
                pts.Select(p => $"{p.x.ToString("0.###", CultureInfo.InvariantCulture)},{p.y.ToString("0.###", CultureInfo.InvariantCulture)}"));
        }

        // ========= C# 7.3–safe GridPlanner =========
        public static class GridPlanner
        {
            public static List<(double x, double y)> BuildGrid(
                double xMin, double xMax,
                double yMin, double yMax,
                double stepMm,
                bool snake,
                StartCorner start,
                bool anchorAtBounds)
            {
                if (stepMm <= 0) throw new ArgumentOutOfRangeException(nameof(stepMm));
                if (xMax <= xMin || yMax <= yMin) throw new ArgumentException("Invalid bounds.");

                var xsAsc = anchorAtBounds ? Anchors(xMin, xMax, stepMm) : Centers(xMin, xMax, stepMm);
                var ysDesc = (anchorAtBounds ? Anchors(yMin, yMax, stepMm) : Centers(yMin, yMax, stepMm))
                             .OrderByDescending(v => v)
                             .ToArray(); // top row first

                bool startOnRight = (start == StartCorner.TopRight) || (start == StartCorner.BottomRight);
                bool startOnBottom = (start == StartCorner.BottomLeft) || (start == StartCorner.BottomRight);

                var xsRow0 = startOnRight ? xsAsc.Reverse().ToArray() : xsAsc;
                var ysTopToBottom = startOnBottom ? ysDesc.Reverse().ToArray() : ysDesc;

                var list = new List<(double x, double y)>(xsAsc.Length * ysDesc.Length);
                for (int r = 0; r < ysTopToBottom.Length; r++)
                {
                    bool leftToRight = !snake || (r % 2 == 0);

                    // ensure same type on both sides in C# 7.3
                    IEnumerable<double> xsThisRow = leftToRight
                        ? (IEnumerable<double>)xsRow0
                        : xsRow0.Reverse();

                    foreach (var x in xsThisRow)
                        list.Add((x, ysTopToBottom[r]));
                }
                return list;
            }

            private static double[] Anchors(double a, double b, double s)
            {
                int n = (int)Math.Round((b - a) / s) + 1; // inclusive
                var arr = new double[n];
                for (int i = 0; i < n; i++) arr[i] = a + i * s;
                arr[arr.Length - 1] = b; // replace ^1
                return arr;
            }

            private static double[] Centers(double a, double b, double s)
            {
                int n = (int)Math.Round((b - a) / s);
                var arr = new double[n];
                for (int i = 0; i < n; i++) arr[i] = a + (i + 0.5) * s;
                return arr;
            }
        }

        public string SequencePointsText { get => _sequencePointsText; set { _sequencePointsText = value; OnPropertyChanged(); } }

        private int _perStepTimeoutMs = 5000;
        public int PerStepTimeoutMs { get => _perStepTimeoutMs; set { _perStepTimeoutMs = value; OnPropertyChanged(); } }

        // Commands
        public ICommand JogXCWCommand { get; }
        public ICommand JogXCCWCommand { get; }
        public ICommand StopJogXCommand { get; }
        public ICommand JogYCWCommand { get; }
        public ICommand JogYCCWCommand { get; }
        public ICommand StopJogYCommand { get; }
        public ICommand GoToOnceCommand { get; }
        public ICommand RunSequenceCommand { get; }
        public ICommand CancelSequenceCommand { get; }

        // ABS velocity commit (for Enter key in TextBoxes)
        public ICommand CommitVelCommand { get; }
        // Acc/Dec commit (for Enter key in TextBoxes)
        public ICommand CommitAccDecCommand { get; }

        // Bindable properties
        private string _xRPos = "0.0000";
        public string XRPos { get => _xRPos; set { _xRPos = value; OnPropertyChanged(); } }

        private string _xFPos = "0.0000";
        public string XFPos { get => _xFPos; set { _xFPos = value; OnPropertyChanged(); } }

        private string _xPE = "0.0000";
        public string XPE { get => _xPE; set { _xPE = value; OnPropertyChanged(); } }

        private string _xFVel = "0.0000";
        public string XFVel { get => _xFVel; set { _xFVel = value; OnPropertyChanged(); } }

        private string _yRPos = "0.0000";
        public string YRPos { get => _yRPos; set { _yRPos = value; OnPropertyChanged(); } }

        private string _yFPos = "0.0000";
        public string YFPos { get => _yFPos; set { _yFPos = value; OnPropertyChanged(); } }

        private string _yPE = "0.0000";
        public string YPE { get => _yPE; set { _yPE = value; OnPropertyChanged(); } }

        private string _yFVel = "0.0000";
        public string YFVel { get => _yFVel; set { _yFVel = value; OnPropertyChanged(); } }

        private bool _isConnected;
        public bool IsConnected { get => _isConnected; set { _isConnected = value; OnPropertyChanged(); } }

        private int _inputs;
        public int Inputs { get => _inputs; set { _inputs = value; OnPropertyChanged(); } }

        private int _outputs;
        public int Outputs { get => _outputs; set { _outputs = value; OnPropertyChanged(); } }

        public double TargetX { get; set; }
        public double TargetY { get; set; }

        public ICommand ConnectCommand { get; }
        public ICommand StartMonitorCommand { get; }
        public ICommand EnableAxesCommand { get; }
        public ICommand DisableAllCommand { get; }
        public ICommand SetZeroXCommand { get; }
        public ICommand SetZeroYCommand { get; }
        public ICommand MoveAbsXCommand { get; }
        public ICommand MoveAbsYCommand { get; }
        public ICommand HaltAllCommand { get; }
        public ICommand CommuitedCommand { get; }
        public IMotionAction MotionAction { get; set; }
        public ICommand ToggleAxesCommand { get; }
        public ICommand ToggleConnectCommand { get; }

        private bool _xEnabled; public bool XEnabled { get => _xEnabled; set { _xEnabled = value; OnPropertyChanged(); } }
        private bool _yEnabled; public bool YEnabled { get => _yEnabled; set { _yEnabled = value; OnPropertyChanged(); } }

        private bool _areAxesEnabled;
        public bool AreAxesEnabled
        {
            get => _areAxesEnabled;
            set { if (_areAxesEnabled != value) { _areAxesEnabled = value; OnPropertyChanged(); } }
        }

        // Camera status bindings (unchanged)
        private bool _cameraLive;
        public bool CameraLive { get => _cameraLive; set { _cameraLive = value; OnPropertyChanged(); } }

        private string _cameraStatus = "Idle";
        public string CameraStatus { get => _cameraStatus; set { _cameraStatus = value; OnPropertyChanged(); } }

        private string _resolution = "—";
        public string Resolution { get => _resolution; set { _resolution = value; OnPropertyChanged(); } }

        private double _fps;
        public double FPS { get => _fps; set { _fps = value; OnPropertyChanged(); } }

        private string _lastFrameAt = "—";
        public string LastFrameAt { get => _lastFrameAt; set { _lastFrameAt = value; OnPropertyChanged(); } }

        public MainViewModel()
        {
            InitMotorService();
            if (_motor == null) return;

            // Jog
            JogXCWCommand = new RelayCommand(_ => _motor.Jog(AxisX, +JogSpeed));
            JogXCCWCommand = new RelayCommand(_ => _motor.Jog(AxisX, -JogSpeed));
            StopJogXCommand = new RelayCommand(_ => _motor.StopJog(AxisX));

            JogYCWCommand = new RelayCommand(_ => _motor.Jog(AxisY, +JogSpeed));
            JogYCCWCommand = new RelayCommand(_ => _motor.Jog(AxisY, -JogSpeed));
            StopJogYCommand = new RelayCommand(_ => _motor.StopJog(AxisY));

            ConnectCommand = new RelayCommand(_ => Connect());
            StartMonitorCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.StartMonitoring(); });
            EnableAxesCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.Enable(AxisY, AxisX); });
            DisableAllCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.DisableAll(); });
            SetZeroXCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.SetZero(AxisX); });
            SetZeroYCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.SetZero(AxisY); });

            // ABS moves use VelX/VelY
            MoveAbsXCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.MoveAbsolute(AxisX, TargetX, VelX); });
            MoveAbsYCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.MoveAbsolute(AxisY, TargetY, VelY); });

            HaltAllCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.Halt(AxisY, AxisX); });
            CommuitedCommand = new RelayCommand(_ => { if (_motor.IsConnected) _motor.Commuited(); });
            ToggleAxesCommand = new RelayCommand(_ => ToggleAxes());
            ToggleConnectCommand = new RelayCommand(_ => ToggleConnect());

            // Enter in Vel TextBoxes (bind via CommandParameter "X"/"Y")
            CommitVelCommand = new RelayCommand(p =>
            {
                var which = p as string;
                if (which == "X") LastArrivedNote = $"ABS VelX set: {VelX:0.###}";
                else if (which == "Y") LastArrivedNote = $"ABS VelY set: {VelY:0.###}";
            });

            // Enter in Acc/Dec TextBoxes (bind via: "Acc:X", "Acc:Y", "Dec:X", "Dec:Y")
            CommitAccDecCommand = new RelayCommand(p =>
            {
                if (_motor == null || !_motor.IsConnected) { LastArrivedNote = "Not connected."; return; }
                var which = p as string;
                if (which == "Acc:X") { _motor.SetProfileImm(AxisX, acc: AccX); LastArrivedNote = $"Acc X = {AccX:0.###}"; }
                else if (which == "Acc:Y") { _motor.SetProfileImm(AxisY, acc: AccY); LastArrivedNote = $"Acc Y = {AccY:0.###}"; }
                else if (which == "Dec:X") { _motor.SetProfileImm(AxisX, dec: DecX); LastArrivedNote = $"Dec X = {DecX:0.###}"; }
                else if (which == "Dec:Y") { _motor.SetProfileImm(AxisY, dec: DecY); LastArrivedNote = $"Dec Y = {DecY:0.###}"; }
            });

            _motor.XYArrived += (_, data) =>
            {
                LastArrivedOk = true;
                LastArrivedNote = $"Arrived XY ({data.x:0.###}, {data.y:0.###})";
            };

            GoToOnceCommand = new RelayCommand(async _ =>
            {
                await GoToAsync(
                    TargetX, TargetY,
                    onArrived: async ct =>
                    {
                        if (MotionAction != null)
                            await MotionAction.OnArrivedAsync(TargetX, TargetY, ct);
                    },
                    timeoutMs: PerStepTimeoutMs);
            });

            RunSequenceCommand = new RelayCommand(async _ =>
            {
                if (_runCts != null) return;
                _runCts = new CancellationTokenSource();

                var pts = ParseSequencePoints(SequencePointsText);
                if (pts.Count == 0) { LastArrivedNote = "No valid points."; _runCts.Dispose(); _runCts = null; return; }

                try
                {
                    await RunSequenceAsync(
                        pts,
                        perPointAction: async (index, ct) =>
                        {
                            if (MotionAction != null)
                                await MotionAction.OnStepAsync(index, pts.Count, pts[index].x, pts[index].y, ct);
                        },
                        perStepTimeoutMs: PerStepTimeoutMs,
                        externalCt: _runCts.Token);
                }
                finally
                {
                    _runCts.Dispose(); _runCts = null;
                }
            });

            CancelSequenceCommand = new RelayCommand(_ => _runCts?.Cancel());
        }

        private void InitMotorService()
        {
            _motor = new Motion.AcsMotorService(SynchronizationContext.Current, monitorIntervalMs: 50);
            _motor.StatusUpdated += OnStatusUpdated;
            _motor.ProgramEnded += (_, __) => { };
            _motor.PhysicalMotionEnded += (_, __) => { };
            _motor.XYArrived += (_, data) =>
            {
                LastArrivedOk = true;
                LastArrivedNote = $"Arrived XY ({data.x:0.###}, {data.y:0.###})";
            };
        }

        private void Connect()
        {
            try
            {
                _motor.Connect("10.0.0.100", 701);
                IsConnected = true;
                _motor.StartMonitoring();
            }
            catch (Exception ex)
            {
                IsConnected = false;
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void ToggleConnect()
        {
            if (IsConnected) Disconnect();
            else Connect();
        }

        private void Disconnect()
        {
            try
            {
                if (_motor?.IsConnected == true)
                {
                    _motor.Halt(AxisY, AxisX);
                    _motor.DisableAll();
                }

                _motor?.Dispose();
                InitMotorService();

                IsConnected = false;
                AreAxesEnabled = false;
                XEnabled = false;
                YEnabled = false;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message);
            }
        }

        private void OnStatusUpdated(object s, Motion.AcsMotorService.StatusSnapshotEventArgs e)
        {
            var axX = Array.Find(e.Snapshot.Axis, a => a.AxisNo == AxisX);
            var axY = Array.Find(e.Snapshot.Axis, a => a.AxisNo == AxisY);

            if (axX != null)
            {
                XEnabled = axX.IsEnabled;
                XRPos = axX.RPos.ToString("0.0000");
                XFPos = axX.FPos.ToString("0.0000");
                XFVel = axX.FVel.ToString("0.0000");
                XPE = axX.FollowingError.ToString("0.0000");
            }
            if (axY != null)
            {
                YEnabled = axY.IsEnabled;
                YRPos = axY.RPos.ToString("0.0000");
                YFPos = axY.FPos.ToString("0.0000");
                YFVel = axY.FVel.ToString("0.0000");
                YPE = axY.FollowingError.ToString("0.0000");
            }

            AreAxesEnabled = (axX?.IsEnabled == true) && (axY?.IsEnabled == true);
        }

        public void StartJog(int axis, double signedSpeed)
        {
            if (_motor?.IsConnected == true)
                _motor.Jog(axis, signedSpeed);
        }

        public void StopJog(int axis)
        {
            if (_motor?.IsConnected == true)
                _motor.StopJog(axis);
        }

        public void Dispose()
        {
            _motor?.Dispose();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // ---------- ABS moves now default to VelX/VelY ----------
        public async Task<bool> GoToAsync(
            double x, double y,
            Func<CancellationToken, Task> onArrived = null,
            int timeoutMs = 5000,
            double? vX = null, double? vY = null,
            CancellationToken externalCt = default)
        {
            if (_motor == null || !_motor.IsConnected) return false;

            var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            try
            {
                LastArrivedOk = false;
                LastArrivedNote = string.Format(CultureInfo.InvariantCulture, "Moving to ({0:0.###}, {1:0.###})…", x, y);

                bool ok = await _motor.MoveToXYAndWaitAsync(
                    AxisX, x, AxisY, y,
                    vX ?? VelX,
                    vY ?? VelY,
                    posTol: 0.005, velTol: 0.01,
                    settleMs: 150, timeoutMs: timeoutMs,
                    ct: cts.Token);

                LastArrivedOk = ok;
                LastArrivedNote = ok
                    ? string.Format(CultureInfo.InvariantCulture, "Arrived ({0:0.###}, {1:0.###})", x, y)
                    : string.Format(CultureInfo.InvariantCulture, "Timeout moving to ({0:0.###}, {1:0.###})", x, y);

                if (ok && onArrived != null)
                    await onArrived(cts.Token);

                return ok;
            }
            catch (OperationCanceledException)
            {
                LastArrivedOk = false;
                LastArrivedNote = "Move canceled.";
                return false;
            }
            catch (Exception ex)
            {
                LastArrivedOk = false;
                LastArrivedNote = "Error: " + ex.Message;
                return false;
            }
            finally
            {
                cts.Dispose();
            }
        }

        public async Task<bool> RunSequenceAsync(
            IReadOnlyList<(double x, double y)> positions,
            Func<int, CancellationToken, Task> perPointAction,
            int perStepTimeoutMs = 5000,
            CancellationToken externalCt = default)
        {
            if (positions == null || positions.Count == 0) return true;

            var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            try
            {
                for (int i = 0; i < positions.Count; i++)
                {
                    var p = positions[i];

                    bool reached = await GoToAsync(p.x, p.y, null, perStepTimeoutMs, externalCt: cts.Token);
                    if (!reached)
                    {
                        LastArrivedOk = false;
                        LastArrivedNote = string.Format(
                            CultureInfo.InvariantCulture,
                            "Step {0}/{1}: timeout to ({2:0.###}, {3:0.###}). Sequence aborted.",
                            i + 1, positions.Count, p.x, p.y);
                        return false;
                    }

                    CancellationTokenSource stepCts = null;
                    CancellationTokenSource linked = null;
                    try
                    {
                        stepCts = new CancellationTokenSource(perStepTimeoutMs);
                        linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, stepCts.Token);

                        if (perPointAction != null)
                            await perPointAction(i, linked.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        LastArrivedOk = false;
                        LastArrivedNote = string.Format(
                            CultureInfo.InvariantCulture,
                            "Step {0}/{1}: action exceeded {2} ms. Sequence aborted.",
                            i + 1, positions.Count, perStepTimeoutMs);
                        return false;
                    }
                    catch (Exception ex)
                    {
                        LastArrivedOk = false;
                        LastArrivedNote = string.Format(
                            CultureInfo.InvariantCulture,
                            "Step {0}/{1}: action error: {2}. Sequence aborted.",
                            i + 1, positions.Count, ex.Message);
                        return false;
                    }
                    finally
                    {
                        linked?.Dispose();
                        stepCts?.Dispose();
                    }
                }

                LastArrivedOk = true;
                LastArrivedNote = string.Format(CultureInfo.InvariantCulture, "Sequence complete: {0} point(s).", positions.Count);
                return true;
            }
            finally
            {
                cts.Dispose();
            }
        }

        private static List<(double x, double y)> ParseSequencePoints(string text)
        {
            var list = new List<(double x, double y)>();
            if (string.IsNullOrWhiteSpace(text)) return list;

            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                var parts = trimmed.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    list.Add((x, y));
                }
            }
            return list;
        }

        private void ToggleAxes()
        {
            if (_motor == null || !_motor.IsConnected) return;

            try
            {
                if (AreAxesEnabled) _motor.DisableAll();
                else _motor.Enable(AxisY, AxisX);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message);
            }
        }
    }

    // Minimal RelayCommand
    public class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Predicate<object> _canExecute;
        public RelayCommand(Action<object> execute, Predicate<object> canExecute = null)
        {
            _execute = execute; _canExecute = canExecute;
        }
        public bool CanExecute(object parameter) => _canExecute?.Invoke(parameter) ?? true;
        public void Execute(object parameter) => _execute(parameter);
        public event EventHandler CanExecuteChanged { add { } remove { } }
    }
}
