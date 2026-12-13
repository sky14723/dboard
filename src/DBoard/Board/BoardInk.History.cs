using Microsoft.Graphics.Canvas;
using Windows.Foundation;

namespace DBoard;

/// <summary>
/// Undo / redo. Every change first saves a snapshot of the board content. Strokes are never changed
/// in place once finished (moving or erasing makes new ones), so snapshots can share them; shapes are
/// copied. Pictures share their bitmaps, which stay alive until the board closes or another file opens.
/// </summary>
internal sealed partial class BoardInk
{
    private const int HistoryLimit = 100;

    /// <summary>Board content at one moment (also one lesson page's ink).</summary>
    internal sealed record Snapshot(Stroke[] Strokes, BoardShape[] Shapes, (CanvasBitmap Bitmap, Rect Bounds)[] Pictures);

    private readonly List<Snapshot> undo = [];
    private readonly List<Snapshot> redo = [];
    private readonly HashSet<CanvasBitmap> ownedBitmaps = [];
    private object? coalesceKey;
    private long coalesceTicks;

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public event Action? HistoryChanged;

    internal Snapshot Capture() => new(
        strokes.ToArray(),
        shapes.Select(shape => shape.Clone()).ToArray(),
        pictures.Select(picture => (picture.Bitmap, picture.Bounds)).ToArray());

    /// <summary>
    /// Saves the board before a change. Repeated calls with the same <paramref name="key"/> within a
    /// second (a slider being dragged) count as one change.
    /// </summary>
    private void Checkpoint(object? key = null)
    {
        long now = Environment.TickCount64;
        if (key is not null && Equals(key, coalesceKey) && now - coalesceTicks < 1000)
        {
            coalesceTicks = now;
            return;
        }

        coalesceKey = key;
        coalesceTicks = now;
        undo.Add(Capture());
        if (undo.Count > HistoryLimit) undo.RemoveAt(0);
        redo.Clear();
        HistoryChanged?.Invoke();
    }

    private void DiscardLastCheckpoint()
    {
        if (undo.Count == 0) return;
        undo.RemoveAt(undo.Count - 1);
        coalesceKey = null;
        HistoryChanged?.Invoke();
    }

    public void Undo() => Step(undo, redo);

    public void Redo() => Step(redo, undo);

    private void Step(List<Snapshot> from, List<Snapshot> to)
    {
        if (from.Count == 0) return;
        End();
        to.Add(Capture());
        var snapshot = from[^1];
        from.RemoveAt(from.Count - 1);
        Restore(snapshot);
        coalesceKey = null;
        HistoryChanged?.Invoke();
    }

    private void Restore(Snapshot snapshot)
    {
        ClearSelection();
        strokes.Clear();
        strokes.AddRange(snapshot.Strokes);
        shapes.Clear();
        shapes.AddRange(snapshot.Shapes.Select(shape => shape.Clone()));
        pictures.Clear();
        pictures.AddRange(snapshot.Pictures.Select(p => new Picture(p.Bitmap, p.Bounds)));
        Touch();
        SelectionChanged?.Invoke();
    }

    private void ClearHistory()
    {
        undo.Clear();
        redo.Clear();
        coalesceKey = null;
        HistoryChanged?.Invoke();
    }
}
