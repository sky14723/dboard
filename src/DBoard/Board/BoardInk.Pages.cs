using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Windows.Foundation;

namespace DBoard;

/// <summary>
/// Lesson pages: a page picture (a PDF page or an image) lies under the ink at world (0,0). Ink starts
/// only on the page and is clipped to it; each page keeps its own content, swapped in when the page changes.
/// </summary>
internal sealed partial class BoardInk
{
    private CanvasBitmap? pageImage;

    /// <summary>The page in world coordinates, or null on the ordinary endless board.</summary>
    public Rect? PageBounds { get; private set; }

    /// <summary>Shows another page with its own ink. The page picture belongs to the caller.</summary>
    public void ShowPage(CanvasBitmap? image, Size size, Snapshot? content)
    {
        End();
        pointer = null;
        holdTimer.Stop();
        pendingHold = holdRecognized = false;
        bool dirty = Dirty;
        pageImage = image;
        PageBounds = new Rect(0, 0, size.Width, size.Height);
        Restore(content ?? new Snapshot([], [], []));
        ClearHistory();
        Dirty = dirty;
        FitPage();
    }

    /// <summary>The page picture arrived later (it renders in the background) or was replaced.</summary>
    public void SetPageImage(CanvasBitmap? image)
    {
        pageImage = image;
        View.Invalidate();
    }

    /// <summary>Takes ownership of pictures on pages that are not shown (loaded from a lesson file).</summary>
    public void Adopt(Snapshot content)
    {
        foreach (var picture in content.Pictures) ownedBitmaps.Add(picture.Bitmap);
    }

    /// <summary>Leaves the pages: no page, no content, and every picture of the old lesson released.</summary>
    public void ClearPages()
    {
        End();
        pointer = null;
        pageImage = null;
        PageBounds = null;
        Restore(new Snapshot([], [], []));
        ClearHistory();
        foreach (var bitmap in ownedBitmaps) bitmap.Dispose();
        ownedBitmaps.Clear();
        Dirty = false;
        ResetView();
    }

    /// <summary>Fits the whole page into the window.</summary>
    public void FitPage()
    {
        if (PageBounds is not { } page || View.ActualWidth < 1 || View.ActualHeight < 1) { OnViewChanged(); return; }
        const float margin = 24;
        float zoom = (float)Math.Min((View.ActualWidth - margin * 2) / page.Width, (View.ActualHeight - margin * 2) / page.Height);
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var center = new Vector2((float)(page.X + page.Width / 2), (float)(page.Y + page.Height / 2));
        offset = new Vector2((float)View.ActualWidth / 2, (float)View.ActualHeight / 2) - center * Zoom;
        OnViewChanged();
    }

    /// <summary>Pens and markers start only on the page.</summary>
    private bool OutsidePage(Vector2 point) =>
        PageBounds is { } page && (Tool is PenTool or MarkerTool) && !page.Contains(new Point(point.X, point.Y));

    private void DrawPage(CanvasDrawingSession drawing)
    {
        if (PageBounds is not { } page) return;
        drawing.FillRectangle(new Rect(page.X + 3, page.Y + 4, page.Width, page.Height), Windows.UI.Color.FromArgb(40, 0, 0, 0));
        drawing.FillRectangle(page, Colors.White);
        if (pageImage is not null) drawing.DrawImage(pageImage, page);
    }
}
