using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

/// <summary>
/// Interactive line tool for a WPF Canvas.
/// - First click places start, second click places end (with live preview while drawing).
/// - Start handle: square with black border (draggable; cursor Hand).
/// - End handle: circle with black border (draggable; cursor Hand).
/// - Drag anywhere on the line to move the whole segment (cursor SizeAll).
/// - Toggle to activate/deactivate; deactivation (via Toggle) clears all artifacts.
/// Designed for easy future extension to other shapes.
/// </summary>
public sealed class LineToolController
{
    private enum State { Idle, Drawing, Editing }

    private State _state = State.Idle;
    private readonly Canvas _canvas;

    /// <summary>Stroke brush for the visible line.</summary>
    public Brush LineStroke { get; set; } = Brushes.Lime;

    /// <summary>Fill brush for endpoint handles.</summary>
    public Brush HandleFill { get; set; } = Brushes.DeepSkyBlue;

    // Visible line (thin) + hit-proxy line (thick, transparent) for easy grabbing.
    private Line _line;     // visible line the user sees
    private Line _hitLine;  // thick transparent line to improve hit-testing

    // Geometry
    private Point _p1; // start
    private Point _p2; // end

    // Endpoint handles
    private Thumb _handleStart; // square (start)
    private Thumb _handleEnd;   // circle (end)

    // Drag-the-line state
    private bool _isDraggingLine;
    private Point _dragStartCanvasPos;
    private Point _dragStartP1;
    private Point _dragStartP2;

    // Activation
    private bool _isActive;
    public bool IsActive => _isActive;

    public LineToolController(Canvas overlayCanvas)
    {
        _canvas = overlayCanvas ?? throw new ArgumentNullException(nameof(overlayCanvas));
    }

    /// <summary>
    /// Toggle tool: activate if off; deactivate and clear if on.
    /// </summary>
    public void Toggle()
    {
        if (_isActive) Deactivate(clearAll: true);
        else Activate();
    }

    /// <summary>
    /// Activate the tool (attach canvas event handlers).
    /// </summary>
    public void Activate()
    {
        if (_isActive) return;
        _isActive = true;

        _canvas.Cursor = Cursors.Cross;
        _canvas.MouseLeftButtonDown += Canvas_MouseLeftButtonDown;
        _canvas.MouseMove += Canvas_MouseMove;
        _canvas.MouseLeftButtonUp += Canvas_MouseLeftButtonUp;
        _canvas.MouseRightButtonDown += Canvas_MouseRightButtonDown;
        _canvas.IsHitTestVisible = true;
    }

    /// <summary>
    /// Deactivate the tool (detach event handlers). Optionally clear current drawings.
    /// </summary>
    public void Deactivate(bool clearAll = false)
    {
        if (!_isActive) return;
        _isActive = false;

        _canvas.Cursor = Cursors.Arrow;
        _canvas.MouseLeftButtonDown -= Canvas_MouseLeftButtonDown;
        _canvas.MouseMove -= Canvas_MouseMove;
        _canvas.MouseLeftButtonUp -= Canvas_MouseLeftButtonUp;
        _canvas.MouseRightButtonDown -= Canvas_MouseRightButtonDown;

        // Detach hit-line handlers
        if (_hitLine != null)
        {
            _hitLine.MouseLeftButtonDown -= Line_MouseLeftButtonDown;
            _hitLine.MouseMove -= Line_MouseMove;
            _hitLine.MouseLeftButtonUp -= Line_MouseLeftButtonUp;
        }

        _state = State.Idle;
        if (clearAll) ClearAll();
    }

    /// <summary>
    /// Remove all artifacts (visible line, hit line, handles) and reset state.
    /// </summary>
    public void ClearAll()
    {
        if (_hitLine != null)
        {
            _hitLine.MouseLeftButtonDown -= Line_MouseLeftButtonDown;
            _hitLine.MouseMove -= Line_MouseMove;
            _hitLine.MouseLeftButtonUp -= Line_MouseLeftButtonUp;
            _canvas.Children.Remove(_hitLine);
            _hitLine = null;
        }

        if (_line != null)
        {
            _canvas.Children.Remove(_line);
            _line = null;
        }

        if (_handleStart != null)
        {
            _handleStart.DragDelta -= OnDragDelta_Start;
            _canvas.Children.Remove(_handleStart);
            _handleStart = null;
        }

        if (_handleEnd != null)
        {
            _handleEnd.DragDelta -= OnDragDelta_End;
            _canvas.Children.Remove(_handleEnd);
            _handleEnd = null;
        }

        _p1 = default;
        _p2 = default;
        _isDraggingLine = false;
        _canvas.Cursor = Cursors.Arrow;
    }

    // ===================== Mouse (create) =====================

    private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isActive) return;
        var pos = e.GetPosition(_canvas);

        if (_state == State.Idle)
        {
            // First click → place both endpoints at the same spot (start preview)
            _p1 = pos;
            _p2 = pos;

            _line = CreateVisibleLine(_p1, _p2);
            _canvas.Children.Add(_line);

            _hitLine = CreateHitLine(_p1, _p2);
            _canvas.Children.Add(_hitLine);

            AttachLineDragHandlers();
            _state = State.Drawing;

            _canvas.CaptureMouse();
            e.Handled = true;
        }
        else if (_state == State.Drawing)
        {
            // Second click → finalize geometry and enter Editing
            _p2 = pos;
            UpdateLineGeometry(_p1, _p2);
            _state = State.Editing;

            _canvas.ReleaseMouseCapture();
            AddOrUpdateHandles();

            // Finalize appearance (remove preview dash)
            _line.StrokeDashArray = null;
            e.Handled = true;
        }
    }

    private void Canvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isActive || _state != State.Drawing || _line == null || !_canvas.IsMouseCaptured) return;

        var pos = e.GetPosition(_canvas);
        _p2 = pos;
        UpdateLineGeometry(_p1, _p2);
    }

    private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isActive) return;

        if (_state == State.Drawing && _canvas.IsMouseCaptured)
        {
            _p2 = e.GetPosition(_canvas);
            UpdateLineGeometry(_p1, _p2);
            _state = State.Editing;

            _canvas.ReleaseMouseCapture();
            AddOrUpdateHandles();

            // Finalize appearance
            _line.StrokeDashArray = null;
            e.Handled = true;
        }
    }

    private void Canvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Right-click cancels drawing if in Drawing state
        if (_state == State.Drawing)
        {
            if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
            ClearAll();
            _state = State.Idle;
            e.Handled = true;
        }
    }

    // ===================== Move whole line (via hit-proxy) =====================

    private void AttachLineDragHandlers()
    {
        if (_hitLine == null) return;

        _hitLine.MouseLeftButtonDown += Line_MouseLeftButtonDown;
        _hitLine.MouseMove += Line_MouseMove;
        _hitLine.MouseLeftButtonUp += Line_MouseLeftButtonUp;

        // z-order: visible line below hit line; handles will be above both
        Panel.SetZIndex(_line, 5);
        Panel.SetZIndex(_hitLine, 6);
    }

    private void Line_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_state != State.Editing) return; // allow move only after finalized
        // If click lands on a Thumb (handle), let that handle own the interaction
        if (e.OriginalSource is Thumb) return;

        _isDraggingLine = true;
        _dragStartCanvasPos = e.GetPosition(_canvas);
        _dragStartP1 = _p1;
        _dragStartP2 = _p2;

        _canvas.Cursor = Cursors.SizeAll;
        _hitLine.CaptureMouse();
        e.Handled = true;
    }

    private void Line_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingLine) return;

        var pos = e.GetPosition(_canvas);
        var dx = pos.X - _dragStartCanvasPos.X;
        var dy = pos.Y - _dragStartCanvasPos.Y;

        var newP1 = new Point(_dragStartP1.X + dx, _dragStartP1.Y + dy);
        var newP2 = new Point(_dragStartP2.X + dx, _dragStartP2.Y + dy);

        // Keep segment inside canvas bounds
        var bbox = GetBoundingBox(newP1, newP2);
        double adjustX = 0, adjustY = 0;
        if (bbox.Left < 0) adjustX = -bbox.Left;
        if (bbox.Top < 0) adjustY = -bbox.Top;
        if (bbox.Right > _canvas.ActualWidth) adjustX = Math.Min(adjustX, _canvas.ActualWidth - bbox.Right);
        if (bbox.Bottom > _canvas.ActualHeight) adjustY = Math.Min(adjustY, _canvas.ActualHeight - bbox.Bottom);

        _p1 = new Point(newP1.X + adjustX, newP1.Y + adjustY);
        _p2 = new Point(newP2.X + adjustX, newP2.Y + adjustY);

        UpdateLineGeometry(_p1, _p2);
    }

    private void Line_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingLine) return;
        _isDraggingLine = false;
        _hitLine.ReleaseMouseCapture();
        _canvas.Cursor = Cursors.Cross; // back to drawing cursor while active
        e.Handled = true;
    }

    // ===================== Creation & layout helpers =====================

    private Line CreateVisibleLine(Point a, Point b)
    {
        return new Line
        {
            X1 = a.X,
            Y1 = a.Y,
            X2 = b.X,
            Y2 = b.Y,
            Stroke = LineStroke,
            StrokeThickness = 2.0,
            StrokeDashArray = new DoubleCollection { 2, 2 }, // dashed while drawing
            SnapsToDevicePixels = true
        };
    }

    private Line CreateHitLine(Point a, Point b)
    {
        return new Line
        {
            X1 = a.X,
            Y1 = a.Y,
            X2 = b.X,
            Y2 = b.Y,
            Stroke = Brushes.Transparent,  // transparent but hit-testable
            StrokeThickness = 20.0,        // wide for easy grabbing
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Cursor = Cursors.SizeAll       // 4-arrow cursor on the line
        };
    }

    /// <summary>
    /// Update both the visible line and the hit-proxy line geometry, and cache points.
    /// </summary>
    private void UpdateLineGeometry(Point a, Point b)
    {
        if (_line != null)
        {
            _line.X1 = a.X; _line.Y1 = a.Y;
            _line.X2 = b.X; _line.Y2 = b.Y;
        }

        if (_hitLine != null)
        {
            _hitLine.X1 = a.X; _hitLine.Y1 = a.Y;
            _hitLine.X2 = b.X; _hitLine.Y2 = b.Y;
        }

        _p1 = a;
        _p2 = b;

        PositionHandles();
    }

    /// <summary>
    /// Create or update endpoint handles (start: square, end: circle).
    /// </summary>
    private void AddOrUpdateHandles()
    {
        EnsureStartHandle();
        EnsureEndHandle();

        PositionHandles();

        // Ensure handles above all
        Panel.SetZIndex(_handleStart, 10);
        Panel.SetZIndex(_handleEnd, 10);
    }

    private void EnsureStartHandle()
    {
        if (_handleStart != null) return;

        _handleStart = new Thumb
        {
            Width = 10,
            Height = 10,
            Cursor = Cursors.Hand // Hand cursor for endpoint drag
        };
        _handleStart.Template = BuildSquareThumbTemplate(HandleFill, Brushes.Black, 2);
        _handleStart.DragDelta += OnDragDelta_Start;

        _canvas.Children.Add(_handleStart);
    }

    private void EnsureEndHandle()
    {
        if (_handleEnd != null) return;

        _handleEnd = new Thumb
        {
            Width = 10,
            Height = 10,
            Cursor = Cursors.Hand // Hand cursor for endpoint drag
        };
        _handleEnd.Template = BuildCircleThumbTemplate(HandleFill, Brushes.Black, 2);
        _handleEnd.DragDelta += OnDragDelta_End;

        _canvas.Children.Add(_handleEnd);
    }

    private static ControlTemplate BuildSquareThumbTemplate(Brush fill, Brush border, double thickness)
    {
        var template = new ControlTemplate(typeof(Thumb));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, fill);
        borderFactory.SetValue(Border.BorderBrushProperty, border);
        borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(thickness));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(0));
        template.VisualTree = borderFactory;
        return template;
    }

    private static ControlTemplate BuildCircleThumbTemplate(Brush fill, Brush border, double thickness)
    {
        var template = new ControlTemplate(typeof(Thumb));
        var ellipseFactory = new FrameworkElementFactory(typeof(Ellipse));
        ellipseFactory.SetValue(Shape.FillProperty, fill);
        ellipseFactory.SetValue(Shape.StrokeProperty, border);
        ellipseFactory.SetValue(Shape.StrokeThicknessProperty, thickness);
        template.VisualTree = ellipseFactory;
        return template;
    }

    /// <summary>
    /// Position both endpoint handles centered on their respective points.
    /// </summary>
    private void PositionHandles()
    {
        if (_handleStart != null)
        {
            Canvas.SetLeft(_handleStart, _p1.X - _handleStart.Width / 2);
            Canvas.SetTop(_handleStart, _p1.Y - _handleStart.Height / 2);
        }

        if (_handleEnd != null)
        {
            Canvas.SetLeft(_handleEnd, _p2.X - _handleEnd.Width / 2);
            Canvas.SetTop(_handleEnd, _p2.Y - _handleEnd.Height / 2);
        }
    }

    // ===================== Endpoint drag logic =====================

    private void OnDragDelta_Start(object sender, DragDeltaEventArgs e)
    {
        var newP1 = new Point(
            Clamp(_p1.X + e.HorizontalChange, 0, _canvas.ActualWidth),
            Clamp(_p1.Y + e.VerticalChange, 0, _canvas.ActualHeight));

        UpdateLineGeometry(newP1, _p2);
        _state = State.Editing;
    }

    private void OnDragDelta_End(object sender, DragDeltaEventArgs e)
    {
        var newP2 = new Point(
            Clamp(_p2.X + e.HorizontalChange, 0, _canvas.ActualWidth),
            Clamp(_p2.Y + e.VerticalChange, 0, _canvas.ActualHeight));

        UpdateLineGeometry(_p1, newP2);
        _state = State.Editing;
    }

    // ===================== Helpers =====================

    private static double Clamp(double v, double min, double max) =>
        Math.Max(min, Math.Min(max, v));

    private static Rect GetBoundingBox(Point a, Point b)
    {
        var left = Math.Min(a.X, b.X);
        var right = Math.Max(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        var bottom = Math.Max(a.Y, b.Y);
        return new Rect(left, top, right - left, bottom - top);
    }
}
