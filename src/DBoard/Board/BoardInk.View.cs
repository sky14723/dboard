using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace DBoard;

/// <summary>
/// The endless board: a pan/zoom view over world coordinates, the input that drives it, and the
/// background pattern. Two fingers move and zoom, the mouse wheel scrolls (Ctrl+wheel zooms),
/// the middle mouse button or the move tool drags the board.
/// </summary>
internal sealed partial class BoardInk
{
    public const float MinZoom = .1f, MaxZoom = 8f;
    public const int PatternNone = 0, PatternGrid = 1, PatternLines = 2, PatternDots = 3;
    private const float PatternSpacing = 40;

    private Vector2 offset;
    public float Zoom { get; private set; } = 1;
    /// <summary>Background pattern drawn behind the board content: none, grid, lines or dots.</summary>
    public int Pattern { get; set; }
    public event Action? ViewChanged;

    private static Vector2 AsVector(Point point) => new((float)point.X, (float)point.Y);
    private Matrix3x2 ViewMatrix => Matrix3x2.CreateScale(Zoom) * Matrix3x2.CreateTranslation(offset);
    public Vector2 ToWorld(Vector2 screen) => (screen - offset) / Zoom;
    public Vector2 ToScreen(Vector2 world) => world * Zoom + offset;
    private Vector2 ViewCenter(float width, float height) => ToWorld(new Vector2(width / 2, height / 2));

    // Single-pointer drawing state.
    private uint? pointer;
    private Vector2 pendingPoint, pendingScreen;
    private bool pendingHold, holdRecognized;
    private ulong pressTime;

    // Board moves: two-finger gestures and drag panning.
    private readonly Dictionary<uint, Vector2> touches = [];
    private bool gesture;
    private Vector2 gestureCenter;
    private float gestureDistance;
    private uint? panPointer;
    private Vector2 panLast;

    public void ResetView()
    {
        offset = Vector2.Zero;
        Zoom = 1;
        OnViewChanged();
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping the world point under <paramref name="screen"/> in place.</summary>
    public void ZoomAt(Vector2 screen, float factor)
    {
        float zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        var world = ToWorld(screen);
        Zoom = zoom;
        offset = screen - world * zoom;
        OnViewChanged();
    }

    public void ZoomBy(float factor) => ZoomAt(new Vector2((float)View.ActualWidth / 2, (float)View.ActualHeight / 2), factor);

    public void PanBy(Vector2 delta)
    {
        offset += delta;
        OnViewChanged();
    }

    /// <summary>Fits all board content into the window (or resets the view when the board is empty).</summary>
    public void FitContent()
    {
        if (ContentBounds() is not { } bounds || View.ActualWidth < 1 || View.ActualHeight < 1)
        {
            ResetView();
            return;
        }

        const float margin = 48;
        float zoom = (float)Math.Min((View.ActualWidth - margin * 2) / Math.Max(1, bounds.Width), (View.ActualHeight - margin * 2) / Math.Max(1, bounds.Height));
        Zoom = Math.Clamp(Math.Min(zoom, 1), MinZoom, MaxZoom);
        var center = new Vector2((float)(bounds.X + bounds.Width / 2), (float)(bounds.Y + bounds.Height / 2));
        offset = new Vector2((float)View.ActualWidth / 2, (float)View.ActualHeight / 2) - center * Zoom;
        OnViewChanged();
    }

    private void OnViewChanged()
    {
        View.Invalidate();
        ViewChanged?.Invoke();
    }

    private Rect? ContentBounds()
    {
        Rect? result = null;
        void Add(Rect r) => result = result is { } a ? Union(a, r) : r;
        foreach (var stroke in strokes) Add(StrokeBounds(stroke));
        foreach (var shape in shapes) Add(shape.Bounds);
        foreach (var picture in pictures) Add(picture.Bounds);
        return result;
    }

    private static Rect Union(Rect a, Rect b)
    {
        double left = Math.Min(a.Left, b.Left), top = Math.Min(a.Top, b.Top);
        return new Rect(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
    }

    private void AttachViewInput()
    {
        View.PointerPressed += (_, args) =>
        {
            var point = args.GetCurrentPoint(View);
            var screen = AsVector(point.Position);
            // Fingers or a pen whose "released" never came (it happens on some panels) are forgotten here,
            // or a new single touch would count as a two-finger move and draw nothing.
            foreach (uint old in touches.Keys.Where(id => id != args.Pointer.PointerId && !NativePointer.InContact(id)).ToList()) ReleaseTouch(old);
            if (pointer is uint held && held != args.Pointer.PointerId && !NativePointer.InContact(held)) FinishPointer(null);
            if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            {
                touches[args.Pointer.PointerId] = screen;
                // Panels that report no contact size: several touches close together are taken for a palm.
                if (clusterPalm || (PalmCluster && PalmErase && IsCluster()))
                {
                    if (!clusterPalm) BeginClusterPalm();
                    View.CapturePointer(args.Pointer);
                    args.Handled = true;
                    return;
                }
                if (touches.Count == 2)
                {
                    BeginGesture();
                    View.CapturePointer(args.Pointer);
                    args.Handled = true;
                    return;
                }

                if (gesture) { args.Handled = true; return; }
            }

            if (pointer.HasValue || panPointer.HasValue) return;
            if (point.Properties.IsMiddleButtonPressed || Tool == PanTool)
            {
                panPointer = args.Pointer.PointerId;
                panLast = screen;
                View.CapturePointer(args.Pointer);
                args.Handled = true;
                return;
            }

            pointer = args.Pointer.PointerId;
            View.CapturePointer(args.Pointer);
            pendingScreen = screen;
            pendingPoint = ToWorld(screen);
            pressTime = point.Timestamp;
            holdRecognized = false;
            // A palm (a wide touch, on panels that report its size) erases as wide as it is.
            float palmSize = 0;
            bool palm = args.Pointer.PointerDeviceType == PointerDeviceType.Touch && IsPalm(point.Properties.ContactRect, out palmSize);
            if (palm) StartPalm(palmSize);
            // Touch and mouse: a still hold opens the tool palette; a pen starts drawing at once.
            pendingHold = TouchHold && !palm && args.Pointer.PointerDeviceType != PointerDeviceType.Pen;
            if (pendingHold) holdTimer.Start();
            else Begin(pendingPoint);
            args.Handled = true;
        };

        View.PointerMoved += (_, args) =>
        {
            uint id = args.Pointer.PointerId;
            if (touches.ContainsKey(id))
            {
                touches[id] = AsVector(args.GetCurrentPoint(View).Position);
                if (clusterPalm)
                {
                    MoveClusterPalm();
                    args.Handled = true;
                    return;
                }
                if (gesture)
                {
                    UpdateGesture();
                    args.Handled = true;
                    return;
                }
            }

            if (panPointer == id)
            {
                var screen = AsVector(args.GetCurrentPoint(View).Position);
                PanBy(screen - panLast);
                panLast = screen;
                args.Handled = true;
                return;
            }

            if (pointer != id) return;
            var now = args.GetCurrentPoint(View);
            if (!now.IsInContact)
            {
                // Lifted (a pen now only hovering) without a "released": end the stroke, draw nothing more.
                FinishPointer(args.Pointer);
                args.Handled = true;
                return;
            }
            if (palmActive && IsPalm(now.Properties.ContactRect, out float wider) && wider > EraserSize) EraserSize = Math.Min(wider, MaxPalm);
            foreach (var point in args.GetIntermediatePoints(View).Reverse())
            {
                // Only points of this touch-down: a pen's hover path from before it touched is not ink.
                if (point.Timestamp < pressTime || !point.IsInContact) continue;
                var screen = AsVector(point.Position);
                if (pendingHold && Vector2.Distance(screen, pendingScreen) > 10)
                {
                    pendingHold = false;
                    holdTimer.Stop();
                    Begin(pendingPoint);
                }

                if (!pendingHold && !holdRecognized) Move(ToWorld(screen));
            }

            args.Handled = true;
        };

        View.PointerReleased += (_, args) =>
        {
            uint id = args.Pointer.PointerId;
            bool wasGesture = gesture;
            ReleaseTouch(id);
            if (clusterPalm)
            {
                View.ReleasePointerCapture(args.Pointer);
                if (touches.Count == 0) EndClusterPalm();
                args.Handled = true;
                return;
            }
            if (panPointer == id)
            {
                panPointer = null;
                View.ReleasePointerCapture(args.Pointer);
                args.Handled = true;
                return;
            }

            if (wasGesture || pointer != id) return;
            FinishPointer(args.Pointer);
            args.Handled = true;
        };

        View.PointerCanceled += (_, args) => CancelPointer(args.Pointer.PointerId);
        View.PointerCaptureLost += (_, args) => CancelPointer(args.Pointer.PointerId);

        View.PointerWheelChanged += (_, args) =>
        {
            var point = args.GetCurrentPoint(View);
            int delta = point.Properties.MouseWheelDelta;
            if (delta == 0) return;
            bool control = (args.KeyModifiers & VirtualKeyModifiers.Control) != 0;
            bool shift = (args.KeyModifiers & VirtualKeyModifiers.Shift) != 0;
            if (control) ZoomAt(AsVector(point.Position), MathF.Pow(1.1f, delta / 120f));
            else if (shift || point.Properties.IsHorizontalMouseWheel) PanBy(new Vector2(point.Properties.IsHorizontalMouseWheel ? -delta : delta, 0));
            else PanBy(new Vector2(0, delta));
            args.Handled = true;
        };
    }

    private void FinishPointer(Pointer? released)
    {
        holdTimer.Stop();
        bool showTools = holdRecognized;
        if (pendingHold) Begin(pendingPoint);
        pendingHold = holdRecognized = false;
        End();
        StopPalm();
        if (released is null) View.ReleasePointerCaptures();
        else View.ReleasePointerCapture(released);
        pointer = null;
        if (showTools) ToolsRequested?.Invoke();
    }

    private void BeginGesture()
    {
        // The first finger may already have started a stroke: a two-finger touch is a board move instead.
        holdTimer.Stop();
        pendingHold = holdRecognized = false;
        CancelStroke();
        End();
        pointer = null;
        gesture = true;
        (gestureCenter, gestureDistance) = TouchCenter();
    }

    private void UpdateGesture()
    {
        if (touches.Count < 2) return;
        var (center, distance) = TouchCenter();
        if (gestureDistance > 1 && distance > 1) ZoomAt(gestureCenter, distance / gestureDistance);
        PanBy(center - gestureCenter);
        gestureCenter = center;
        gestureDistance = distance;
    }

    private (Vector2 Center, float Distance) TouchCenter()
    {
        var points = touches.Values.Take(2).ToArray();
        return ((points[0] + points[1]) / 2, Vector2.Distance(points[0], points[1]));
    }

    private void ReleaseTouch(uint id)
    {
        if (!touches.Remove(id)) return;
        if (touches.Count < 2 && gesture)
        {
            // Lifting fingers ends the gesture; the remaining finger must not start drawing.
            if (touches.Count == 0) gesture = false;
            else (gestureCenter, gestureDistance) = (touches.Values.First(), 0);
        }
    }

    private void CancelPointer(uint id)
    {
        ReleaseTouch(id);
        if (clusterPalm && touches.Count == 0) EndClusterPalm();
        if (panPointer == id) panPointer = null;
        if (pointer != id) return;
        holdTimer.Stop();
        pendingHold = holdRecognized = false;
        End();
        StopPalm();
        pointer = null;
    }

    // ---- palm erase ---------------------------------------------------------------------------

    /// <summary>Wider than this (in DIPs) a touch is a palm, not a finger.</summary>
    public const float PalmSize = 40, MaxPalm = 320;
    /// <summary>On: a still touch (or mouse) hold opens the tools, so a touch draws once it moves. Off: a touch draws at once.</summary>
    public bool TouchHold { get; set; } = true;
    /// <summary>On: a palm erases. Off: every touch draws.</summary>
    public bool PalmErase { get; set; } = true;
    private bool palmActive;
    private int palmTool;
    private float palmEraser;

    /// <summary>Is this contact (as the touch panel reports it) a palm? Panels that report no size never are.</summary>
    public bool IsPalm(Rect contact, out float size)
    {
        size = (float)Math.Max(contact.Width, contact.Height);
        return PalmErase && size >= PalmSize && size < 2000;
    }

    /// <summary>Erases with a square the size of the palm until <see cref="StopPalm"/>; the chosen tool comes back after.</summary>
    public void StartPalm(float size)
    {
        if (!palmActive) { palmTool = Tool; palmEraser = EraserSize; palmActive = true; }
        Tool = EraserTool;
        EraserSize = Math.Clamp(size, PalmSize, MaxPalm);
    }

    public void StopPalm()
    {
        if (!palmActive) return;
        palmActive = false;
        Tool = palmTool;
        EraserSize = palmEraser;
    }

    public bool PalmActive => palmActive;

    /// <summary>On: for panels that report no contact size, 2 touches very close or 3+ close together are a palm.</summary>
    public bool PalmCluster { get; set; }
    private bool clusterPalm;

    private bool IsCluster()
    {
        if (touches.Count < 2) return false;
        var points = touches.Values.ToArray();
        float spread = 0;
        for (int i = 0; i < points.Length; i++)
            for (int j = i + 1; j < points.Length; j++) spread = Math.Max(spread, Vector2.Distance(points[i], points[j]));
        return touches.Count == 2 ? spread < 60 : spread < 180;
    }

    private (Vector2 Center, float Size) Cluster()
    {
        var points = touches.Values.ToArray();
        var center = Vector2.Zero;
        foreach (var p in points) center += p;
        center /= Math.Max(1, points.Length);
        float spread = 0;
        foreach (var p in points) spread = Math.Max(spread, Vector2.Distance(center, p) * 2);
        return (center, spread + PalmSize);
    }

    private void BeginClusterPalm()
    {
        // Whatever the first finger began (a stroke, a board move) gives way to the palm.
        holdTimer.Stop();
        pendingHold = holdRecognized = false;
        CancelStroke();
        End();
        pointer = null;
        gesture = false;
        clusterPalm = true;
        var (center, size) = Cluster();
        StartPalm(size);
        Begin(ToWorld(center));
    }

    private void MoveClusterPalm()
    {
        if (touches.Count == 0) return;
        var (center, size) = Cluster();
        if (size > EraserSize) EraserSize = Math.Min(size, MaxPalm);
        Move(ToWorld(center));
    }

    private void EndClusterPalm()
    {
        clusterPalm = false;
        End();
        StopPalm();
    }

    /// <summary>Grid, lines or dots in world space, so they move and zoom with the board.</summary>
    private void DrawPattern(CanvasDrawingSession drawing)
    {
        if (Pattern == PatternNone || PatternSpacing * Zoom < 8 || View.ActualWidth < 1) return;
        bool light = Background.R * .299 + Background.G * .587 + Background.B * .114 > 140;
        var color = light ? Color.FromArgb(40, 0, 0, 0) : Color.FromArgb(46, 255, 255, 255);
        var topLeft = ToWorld(Vector2.Zero);
        var bottomRight = ToWorld(new Vector2((float)View.ActualWidth, (float)View.ActualHeight));
        float startX = MathF.Floor(topLeft.X / PatternSpacing) * PatternSpacing;
        float startY = MathF.Floor(topLeft.Y / PatternSpacing) * PatternSpacing;
        float width = 1 / Zoom;

        if (Pattern == PatternDots)
        {
            float radius = 1.6f / Zoom;
            for (float x = startX; x <= bottomRight.X; x += PatternSpacing)
                for (float y = startY; y <= bottomRight.Y; y += PatternSpacing)
                    drawing.FillCircle(x, y, radius, color);
            return;
        }

        for (float y = startY; y <= bottomRight.Y; y += PatternSpacing)
            drawing.DrawLine(topLeft.X, y, bottomRight.X, y, color, width);
        if (Pattern == PatternGrid)
        {
            for (float x = startX; x <= bottomRight.X; x += PatternSpacing)
                drawing.DrawLine(x, topLeft.Y, x, bottomRight.Y, color, width);
        }
    }
}

/// <summary>Asks Windows whether a pointer (finger, pen or pressed mouse) is still down.</summary>
internal static partial class NativePointer
{
    public static bool InContact(uint id) => GetPointerInfo(id, out var info) && (info.Flags & 0x4) != 0; // POINTER_FLAG_INCONTACT

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public uint Type, Id, FrameId, Flags;
        public nint Source, Target;
        public long Pixel, Himetric, RawPixel, RawHimetric;
        public uint Time, HistoryCount;
        public int InputData;
        public uint Keys;
        public ulong PerformanceCount;
        public uint ButtonChange;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetPointerInfo(uint id, out PointerInfo info);
}
