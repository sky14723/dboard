using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI;

namespace DBoard;

/// <summary>
/// Shows the camera picture with Win2D: zoom, rotation, mirroring, picture correction (brightness,
/// contrast, sharpen, black-and-white document mode) and keystone correction by four corners, all on
/// the GPU. The same drawing makes captures, so a capture looks like the screen.
/// </summary>
internal sealed class CameraView : IDisposable
{
    private CanvasBitmap? frame;
    private bool editingCorners;
    private int dragCorner = -1;

    /// <summary>Keystone corners in the frame's pixel space: top-left, top-right, bottom-right, bottom-left.</summary>
    private Vector2[]? corners;

    public CanvasControl View { get; } = new() { ClearColor = Color.FromArgb(255, 20, 20, 20) };
    public bool HasFrame => frame is not null;
    /// <summary>Holds the current picture: new frames are dropped while frozen.</summary>
    public bool Frozen { get; set; }
    public int Zoom { get; set; } = 100;
    public int Rotation { get; set; }
    public bool MirrorHorizontal { get; set; }
    public bool MirrorVertical { get; set; }
    /// <summary>-1..1, applied on the picture (in addition to the camera's own brightness).</summary>
    public float Brightness { get; set; }
    /// <summary>-1..1.</summary>
    public float Contrast { get; set; }
    public bool Sharpen { get; set; }
    /// <summary>Black and white with strong contrast, for printed pages.</summary>
    public bool DocumentMode { get; set; }
    public bool KeystoneActive => corners is not null;

    public CameraView()
    {
        View.Draw += (_, args) => Draw(args.DrawingSession, View.Size, showHandles: true);
        View.PointerPressed += OnPointerPressed;
        View.PointerMoved += OnPointerMoved;
        View.PointerReleased += (_, args) =>
        {
            dragCorner = -1;
            View.ReleasePointerCapture(args.Pointer);
        };
    }

    /// <summary>Takes ownership of the bitmap and shows it, unless the picture is frozen.</summary>
    public void SetFrame(CanvasBitmap bitmap)
    {
        if (Frozen && frame is not null)
        {
            bitmap.Dispose();
            return;
        }

        var size = bitmap.SizeInPixels;
        if (frame is null || frame.SizeInPixels.Width != size.Width || frame.SizeInPixels.Height != size.Height)
            corners = null; // a new resolution: the old corners no longer fit
        frame?.Dispose();
        frame = bitmap;
        View.Invalidate();
    }

    public void Clear()
    {
        frame?.Dispose();
        frame = null;
        Frozen = false;
        editingCorners = false;
        View.Invalidate();
    }

    public void Invalidate() => View.Invalidate();

    /// <summary>Starts or finishes moving the four keystone corners on the picture.</summary>
    public bool EditingCorners
    {
        get => editingCorners;
        set
        {
            editingCorners = value && frame is not null;
            if (editingCorners && corners is null && frame is not null)
            {
                // Start a little inside the edges so every handle can be grabbed.
                float w = frame.SizeInPixels.Width, h = frame.SizeInPixels.Height;
                corners = [new(w * .05f, h * .05f), new(w * .95f, h * .05f), new(w * .95f, h * .95f), new(w * .05f, h * .95f)];
            }

            View.Invalidate();
        }
    }

    public void ResetCorners()
    {
        corners = null;
        editingCorners = false;
        View.Invalidate();
    }

    /// <summary>The picture after keystone and correction, in frame pixels (before zoom, rotation and mirroring).</summary>
    private ICanvasImage Corrected(CanvasBitmap source, bool keystone, List<IDisposable> effects)
    {
        T Keep<T>(T effect) where T : IDisposable
        {
            effects.Add(effect);
            return effect;
        }

        ICanvasImage image = source;
        float w = source.SizeInPixels.Width, h = source.SizeInPixels.Height;
        if (keystone && corners is { } quad && Perspective(quad, w, h) is { } matrix)
        {
            image = Keep(new CropEffect
            {
                Source = Keep(new Transform3DEffect { Source = image, TransformMatrix = matrix }),
                SourceRectangle = new Rect(0, 0, w, h),
            });
        }

        if (DocumentMode)
        {
            image = Keep(new ContrastEffect { Source = Keep(new GrayscaleEffect { Source = image }), Contrast = .8f });
            image = Keep(new ExposureEffect { Source = image, Exposure = .35f });
        }

        if (Math.Abs(Contrast) > .001f) image = Keep(new ContrastEffect { Source = image, Contrast = Math.Clamp(Contrast, -1, 1) });
        if (Math.Abs(Brightness) > .001f) image = Keep(new ExposureEffect { Source = image, Exposure = Math.Clamp(Brightness, -1, 1) * 1.5f });
        if (Sharpen) image = Keep(new SharpenEffect { Source = image, Amount = 3, Threshold = 0 });
        return image;
    }

    /// <summary>Maps frame pixels to the screen: centered, fitted, then rotated, mirrored and zoomed.</summary>
    private Matrix3x2 ScreenTransform(Size target, float w, float h)
    {
        bool sideways = Rotation is 90 or 270;
        float fit = (float)Math.Min(target.Width / (sideways ? h : w), target.Height / (sideways ? w : h));
        return Matrix3x2.CreateTranslation(-w / 2, -h / 2)
            * Matrix3x2.CreateScale(MirrorHorizontal ? -1 : 1, MirrorVertical ? -1 : 1)
            * Matrix3x2.CreateRotation(Rotation * MathF.PI / 180)
            * Matrix3x2.CreateScale(fit * Zoom / 100f)
            * Matrix3x2.CreateTranslation((float)target.Width / 2, (float)target.Height / 2);
    }

    private void Draw(CanvasDrawingSession drawing, Size size, bool showHandles)
    {
        if (frame is null) return;
        float w = frame.SizeInPixels.Width, h = frame.SizeInPixels.Height;
        var transform = ScreenTransform(size, w, h);
        var outer = drawing.Transform;
        drawing.Transform = transform * outer;
        // While the corners are being placed, show the uncorrected picture they are placed on.
        var effects = new List<IDisposable>();
        try { drawing.DrawImage(Corrected(frame, keystone: !editingCorners, effects), new Rect(0, 0, w, h), new Rect(0, 0, w, h)); }
        finally { foreach (var effect in effects) effect.Dispose(); }
        drawing.Transform = outer;
        if (!showHandles || !editingCorners || corners is not { } quad) return;

        var points = quad.Select(p => Vector2.Transform(p, transform)).ToArray();
        for (int i = 0; i < 4; i++) drawing.DrawLine(points[i], points[(i + 1) % 4], Colors.DodgerBlue, 2);
        foreach (var point in points)
        {
            drawing.FillCircle(point, 12, Color.FromArgb(200, 255, 255, 255));
            drawing.DrawCircle(point, 12, Colors.DodgerBlue, 3);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!editingCorners || frame is null || corners is not { } quad) return;
        var position = args.GetCurrentPoint(View).Position;
        var point = new Vector2((float)position.X, (float)position.Y);
        var transform = ScreenTransform(View.Size, frame.SizeInPixels.Width, frame.SizeInPixels.Height);
        dragCorner = -1;
        float best = 36;
        for (int i = 0; i < 4; i++)
        {
            float distance = Vector2.Distance(point, Vector2.Transform(quad[i], transform));
            if (distance < best) { best = distance; dragCorner = i; }
        }

        if (dragCorner >= 0)
        {
            View.CapturePointer(args.Pointer);
            args.Handled = true;
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (dragCorner < 0 || frame is null || corners is null) return;
        float w = frame.SizeInPixels.Width, h = frame.SizeInPixels.Height;
        if (!Matrix3x2.Invert(ScreenTransform(View.Size, w, h), out var inverse)) return;
        var position = args.GetCurrentPoint(View).Position;
        var point = Vector2.Transform(new Vector2((float)position.X, (float)position.Y), inverse);
        corners[dragCorner] = Vector2.Clamp(point, Vector2.Zero, new Vector2(w, h));
        View.Invalidate();
        args.Handled = true;
    }

    /// <summary>
    /// Renders what a capture should contain at the camera's resolution: keystone and correction,
    /// rotation and mirroring, and the zoomed-in middle part.
    /// </summary>
    public CanvasRenderTarget? RenderCapture(Action<CanvasDrawingSession>? overlay = null)
    {
        if (frame is null) return null;
        float w = frame.SizeInPixels.Width, h = frame.SizeInPixels.Height;
        bool sideways = Rotation is 90 or 270;
        float outW = (sideways ? h : w) * 100f / Zoom, outH = (sideways ? w : h) * 100f / Zoom;
        var target = new CanvasRenderTarget(frame.Device, Math.Max(1, outW), Math.Max(1, outH), 96);
        using var drawing = target.CreateDrawingSession();
        drawing.Clear(Colors.Black);
        drawing.Transform = Matrix3x2.CreateTranslation(-w / 2, -h / 2)
            * Matrix3x2.CreateScale(MirrorHorizontal ? -1 : 1, MirrorVertical ? -1 : 1)
            * Matrix3x2.CreateRotation(Rotation * MathF.PI / 180)
            * Matrix3x2.CreateTranslation(outW / 2, outH / 2);
        var effects = new List<IDisposable>();
        try { drawing.DrawImage(Corrected(frame, keystone: true, effects), new Rect(0, 0, w, h), new Rect(0, 0, w, h)); }
        finally { foreach (var effect in effects) effect.Dispose(); }
        if (overlay is not null && View.ActualWidth > 0 && View.ActualHeight > 0)
        {
            // Drawing made on the screen: the screen's picture is the capture, scaled by the fit and zoom.
            var size = View.Size;
            float fit = (float)Math.Min(size.Width / (sideways ? h : w), size.Height / (sideways ? w : h)) * Zoom / 100f;
            drawing.Transform = Matrix3x2.CreateTranslation(-(float)size.Width / 2, -(float)size.Height / 2)
                * Matrix3x2.CreateScale(1 / fit)
                * Matrix3x2.CreateTranslation(outW / 2, outH / 2);
            overlay(drawing);
        }
        return target;
    }

    /// <summary>
    /// The 3D transform that maps the four corners onto the whole w×h frame (a homography), in the
    /// row-vector form Transform3DEffect uses. Null when the corners don't form a usable shape.
    /// </summary>
    internal static Matrix4x4? Perspective(Vector2[] quad, float w, float h)
    {
        // Unit square → quad (Heckbert), then invert and stretch the unit square to w×h.
        Vector2 p0 = quad[0], p1 = quad[1], p2 = quad[2], p3 = quad[3];
        float dx1 = p1.X - p2.X, dx2 = p3.X - p2.X, dx3 = p0.X - p1.X + p2.X - p3.X;
        float dy1 = p1.Y - p2.Y, dy2 = p3.Y - p2.Y, dy3 = p0.Y - p1.Y + p2.Y - p3.Y;
        float det = dx1 * dy2 - dx2 * dy1;
        if (Math.Abs(det) < 1e-6f) return null;
        float g = (dx3 * dy2 - dx2 * dy3) / det, k = (dx1 * dy3 - dx3 * dy1) / det;
        float a = p1.X - p0.X + g * p1.X, b = p3.X - p0.X + k * p3.X, c = p0.X;
        float d = p1.Y - p0.Y + g * p1.Y, e = p3.Y - p0.Y + k * p3.Y, f = p0.Y;
        var squareToQuad = new Matrix4x4(
            a, d, 0, g,
            b, e, 0, k,
            0, 0, 1, 0,
            c, f, 0, 1);
        if (!Matrix4x4.Invert(squareToQuad, out var quadToSquare)) return null;
        return quadToSquare * Matrix4x4.CreateScale(w, h, 1);
    }

    public void Dispose()
    {
        frame?.Dispose();
        frame = null;
        View.RemoveFromVisualTree();
    }
}
