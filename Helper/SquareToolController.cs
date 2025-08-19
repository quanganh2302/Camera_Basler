using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Dynamic_Control_Camera_Basler.Helper
{
    internal enum SquareCorner { None, NW, NE, SE, SW }

    /// <summary>
    /// UI-side helper to draw & manipulate a square on a Canvas.
    /// - Corner handles resize (locked 1:1)
    /// - Drag any edge to move the square
    /// - Clamped to canvas bounds
    /// </summary>
    internal sealed class SquareToolController
    {
        private readonly Canvas _canvas;

        // Visuals
        private Rectangle _square;
        private Ellipse _nw, _ne, _se, _sw;               // corner handles
        private Rectangle _edgeTop, _edgeRight, _edgeBottom, _edgeLeft; // move grips

        // State
        public bool IsActive { get; private set; }
        private bool _draggingCorner;
        private bool _draggingMove;
        private SquareCorner _activeCorner = SquareCorner.None;

        private Point _anchor;         // fixed opposite corner (for corner-resize)
        private Point _dragStart;      // mouse start (for move)
        private double _startLeft, _startTop, _startSide;

        // Appearance (customizable)
        public Brush SquareStroke { get; set; } = Brushes.DeepSkyBlue;
        public double SquareStrokeThickness { get; set; } = 2.0;
        public Brush HandleFill { get; set; } = Brushes.Orange;
        public Brush HandleStroke { get; set; } = Brushes.White;
        public double HandleSize { get; set; } = 10.0;
        public double EdgeGripThickness { get; set; } = 10.0;
        public double MinSide { get; set; } = 24.0;

        public SquareToolController(Canvas canvas)
        {
            if (canvas == null) throw new ArgumentNullException("canvas");
            _canvas = canvas;
            _canvas.SizeChanged += Canvas_SizeChanged;
        }

        public void Toggle()
        {
            if (IsActive) Deactivate();
            else Activate();
        }

        public Rect GetSquare()
        {
            if (_square == null) return Rect.Empty;
            return new Rect(GetLeft(_square), GetTop(_square), _square.Width, _square.Height);
        }

        public void SetSquare(Rect rect)
        {
            EnsureCreated();
            rect = NormalizeRectToCanvas(rect);
            SetLeft(_square, rect.Left);
            SetTop(_square, rect.Top);
            _square.Width = _square.Height = Math.Max(rect.Width, rect.Height); // force 1:1
            LayoutHandlesAndGrips();
        }

        #region Activate/Deactivate

        private void Activate()
        {
            EnsureCreated();
            ShowAll(true);

            if (_square.Width <= 0 || _square.Height <= 0)
            {
                // Default centered square (25% of the shorter side)
                double w = _canvas.ActualWidth > 0 ? _canvas.ActualWidth : 400;
                double h = _canvas.ActualHeight > 0 ? _canvas.ActualHeight : 300;
                double side = Math.Max(MinSide, Math.Min(w, h) * 0.25);
                double left = (w - side) / 2.0;
                double top = (h - side) / 2.0;
                SetLeft(_square, left);
                SetTop(_square, top);
                _square.Width = _square.Height = side;
            }

            LayoutHandlesAndGrips();
            IsActive = true;
        }

        private void Deactivate()
        {
            ShowAll(false);
            ReleaseCapture();
            IsActive = false;
        }

        #endregion

        #region Creation & Layout

        private void EnsureCreated()
        {
            if (_square != null) return;

            // Main square (transparent fill, edges/handles do hit-testing)
            _square = new Rectangle
            {
                Stroke = SquareStroke,
                StrokeThickness = SquareStrokeThickness,
                Fill = Brushes.Transparent,
                Width = 0,
                Height = 0,
                IsHitTestVisible = false
            };
            _canvas.Children.Add(_square);

            // Corner handles
            _nw = MakeCornerHandle(Cursors.SizeNWSE, SquareCorner.NW);
            _ne = MakeCornerHandle(Cursors.SizeNESW, SquareCorner.NE);
            _se = MakeCornerHandle(Cursors.SizeNWSE, SquareCorner.SE);
            _sw = MakeCornerHandle(Cursors.SizeNESW, SquareCorner.SW);

            // Edge grips (drag to move the square)
            _edgeTop = MakeEdgeGrip(Cursors.Hand, OnEdgeDown);
            _edgeRight = MakeEdgeGrip(Cursors.Hand, OnEdgeDown);
            _edgeBottom = MakeEdgeGrip(Cursors.Hand, OnEdgeDown);
            _edgeLeft = MakeEdgeGrip(Cursors.Hand, OnEdgeDown);

            // Canvas-level move/up for dragging
            _canvas.MouseMove += Canvas_MouseMove;
            _canvas.MouseLeftButtonUp += Canvas_MouseLeftButtonUp;
        }

        private Ellipse MakeCornerHandle(Cursor cursor, SquareCorner corner)
        {
            var e = new Ellipse
            {
                Width = HandleSize,
                Height = HandleSize,
                Fill = Brushes.Transparent,
                Stroke = Brushes.Transparent,
                StrokeThickness = 0,
            };
            Panel.SetZIndex(e, 1000);
            e.Cursor = cursor;
            e.MouseLeftButtonDown += delegate (object sender, MouseButtonEventArgs args) { OnCornerDown(args, corner); };
            _canvas.Children.Add(e);
            return e;
        }

        private Rectangle MakeEdgeGrip(Cursor cursor, MouseButtonEventHandler downHandler)
        {
            var r = new Rectangle
            {
                Fill = Brushes.Transparent // hit-test only
            };
            Panel.SetZIndex(r, 900);
            r.Cursor = cursor;
            r.MouseLeftButtonDown += downHandler;
            _canvas.Children.Add(r);
            return r;
        }

        private void LayoutHandlesAndGrips()
        {
            if (_square == null) return;

            double left = GetLeft(_square);
            double top = GetTop(_square);
            double s = _square.Width;
            double hs = HandleSize;
            double ht = EdgeGripThickness;

            // Apply current styles (in case user changed properties)
            _square.Stroke = SquareStroke;
            _square.StrokeThickness = SquareStrokeThickness;

            // Corners (center the small circle on each corner)
            Place(_nw, left - hs / 2.0, top - hs / 2.0);
            Place(_ne, left + s - hs / 2.0, top - hs / 2.0);
            Place(_se, left + s - hs / 2.0, top + s - hs / 2.0);
            Place(_sw, left - hs / 2.0, top + s - hs / 2.0);

            // Edge grips (dragging any edge moves the whole square)
            Place(_edgeTop, left, top - ht / 2.0, s, ht);
            Place(_edgeRight, left + s - ht / 2.0, top, ht, s);
            Place(_edgeBottom, left, top + s - ht / 2.0, s, ht);
            Place(_edgeLeft, left - ht / 2.0, top, ht, s);

            // Keep handle visuals in sync
            foreach (var h in new[] { _nw, _ne, _se, _sw })
            {
                // keep handles easy to grab but invisible
                h.Width = h.Height = HandleSize;
                h.Fill = Brushes.Transparent;
                h.Stroke = Brushes.Transparent;
                h.StrokeThickness = 0;
            }
        }

        #endregion

        #region Mouse Handlers

        private void OnCornerDown(MouseButtonEventArgs e, SquareCorner corner)
        {
            if (!IsActive) return;
            e.Handled = true;

            _activeCorner = corner;
            _draggingCorner = true;

            _startSide = _square.Width;
            _startLeft = GetLeft(_square);
            _startTop = GetTop(_square);

            // Opposite corner is the anchor
            switch (corner)
            {
                case SquareCorner.NW: _anchor = new Point(_startLeft + _startSide, _startTop + _startSide); break; // SE
                case SquareCorner.NE: _anchor = new Point(_startLeft, _startTop + _startSide); break;              // SW
                case SquareCorner.SE: _anchor = new Point(_startLeft, _startTop); break;                            // NW
                case SquareCorner.SW: _anchor = new Point(_startLeft + _startSide, _startTop); break;              // NE
            }

            Capture();
        }

        private void OnEdgeDown(object sender, MouseButtonEventArgs e)
        {
            if (!IsActive) return;
            e.Handled = true;

            _draggingMove = true;
            _dragStart = e.GetPosition(_canvas);
            _startLeft = GetLeft(_square);
            _startTop = GetTop(_square);
            _startSide = _square.Width;

            Capture();
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_draggingCorner && !_draggingMove) return;

            Point p = e.GetPosition(_canvas);

            if (_draggingCorner)
            {
                double dx = p.X - _anchor.X;
                double dy = p.Y - _anchor.Y;
                double s = Math.Max(Math.Abs(dx), Math.Abs(dy));
                s = Math.Max(MinSide, s);

                double maxS = GetMaxSideFromAnchor(_activeCorner, _anchor);
                s = Math.Min(s, maxS);

                double left = _startLeft;
                double top = _startTop;

                switch (_activeCorner)
                {
                    case SquareCorner.NW: left = _anchor.X - s; top = _anchor.Y - s; break;
                    case SquareCorner.NE: left = _anchor.X; top = _anchor.Y - s; break;
                    case SquareCorner.SE: left = _anchor.X; top = _anchor.Y; break;
                    case SquareCorner.SW: left = _anchor.X - s; top = _anchor.Y; break;
                }

                SetLeft(_square, left);
                SetTop(_square, top);
                _square.Width = _square.Height = s;
                LayoutHandlesAndGrips();
            }
            else if (_draggingMove)
            {
                double dx = p.X - _dragStart.X;
                double dy = p.Y - _dragStart.Y;

                double left = _startLeft + dx;
                double top = _startTop + dy;

                double cw = Math.Max(0, _canvas.ActualWidth);
                double ch = Math.Max(0, _canvas.ActualHeight);
                left = Math.Max(0, Math.Min(left, cw - _startSide));
                top = Math.Max(0, Math.Min(top, ch - _startSide));

                SetLeft(_square, left);
                SetTop(_square, top);
                LayoutHandlesAndGrips();
            }
        }

        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_draggingCorner || _draggingMove)
            {
                _draggingCorner = false;
                _draggingMove = false;
                _activeCorner = SquareCorner.None;
                ReleaseCapture();
            }
        }

        private void Canvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            KeepSquareInsideCanvas();
        }

        #endregion

        #region Helpers

        private void KeepSquareInsideCanvas()
        {
            if (_square == null) return;

            double cw = Math.Max(0, _canvas.ActualWidth);
            double ch = Math.Max(0, _canvas.ActualHeight);
            double left = GetLeft(_square);
            double top = GetTop(_square);
            double s = _square.Width;

            s = Math.Min(s, Math.Max(MinSide, Math.Min(cw, ch)));
            left = Math.Max(0, Math.Min(left, cw - s));
            top = Math.Max(0, Math.Min(top, ch - s));

            _square.Width = _square.Height = s;
            SetLeft(_square, left);
            SetTop(_square, top);
            LayoutHandlesAndGrips();
        }

        private double GetMaxSideFromAnchor(SquareCorner movingCorner, Point anchor)
        {
            double cw = Math.Max(0, _canvas.ActualWidth);
            double ch = Math.Max(0, _canvas.ActualHeight);

            switch (movingCorner)
            {
                case SquareCorner.NW: return Math.Max(MinSide, Math.Min(anchor.X, anchor.Y));
                case SquareCorner.NE: return Math.Max(MinSide, Math.Min(cw - anchor.X, anchor.Y));
                case SquareCorner.SE: return Math.Max(MinSide, Math.Min(cw - anchor.X, ch - anchor.Y));
                case SquareCorner.SW: return Math.Max(MinSide, Math.Min(anchor.X, ch - anchor.Y));
                default: return MinSide;
            }
        }

        private Rect NormalizeRectToCanvas(Rect r)
        {
            double cw = Math.Max(0, _canvas.ActualWidth);
            double ch = Math.Max(0, _canvas.ActualHeight);
            double s = Math.Min(Math.Max(r.Width, r.Height), Math.Min(cw, ch));
            double left = Math.Max(0, Math.Min(r.Left, cw - s));
            double top = Math.Max(0, Math.Min(r.Top, ch - s));
            s = Math.Max(MinSide, s);
            return new Rect(left, top, s, s);
        }

        private static void Place(FrameworkElement e, double left, double top)
        {
            Canvas.SetLeft(e, left);
            Canvas.SetTop(e, top);
        }

        private static void Place(FrameworkElement e, double left, double top, double width, double height)
        {
            e.Width = width;
            e.Height = height;
            Canvas.SetLeft(e, left);
            Canvas.SetTop(e, top);
        }

        private static double GetLeft(FrameworkElement e)
        {
            object v = e.GetValue(Canvas.LeftProperty);
            return v is double ? (double)v : 0.0;
        }

        private static double GetTop(FrameworkElement e)
        {
            object v = e.GetValue(Canvas.TopProperty);
            return v is double ? (double)v : 0.0;
        }

        private static void SetLeft(FrameworkElement e, double v) { e.SetValue(Canvas.LeftProperty, v); }
        private static void SetTop(FrameworkElement e, double v) { e.SetValue(Canvas.TopProperty, v); }

        private void Capture() { _canvas.CaptureMouse(); }
        private void ReleaseCapture() { _canvas.ReleaseMouseCapture(); }

        private void ShowAll(bool show)
        {
            if (_square == null) return;
            var vis = show ? Visibility.Visible : Visibility.Collapsed;
            _square.Visibility = vis;
            _nw.Visibility = vis;
            _ne.Visibility = vis;
            _se.Visibility = vis;
            _sw.Visibility = vis;
            _edgeTop.Visibility = vis;
            _edgeRight.Visibility = vis;
            _edgeBottom.Visibility = vis;
            _edgeLeft.Visibility = vis;
        }

        #endregion
    }
}
