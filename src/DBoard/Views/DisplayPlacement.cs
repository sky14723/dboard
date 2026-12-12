using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.Win32;
using Windows.Graphics;

namespace DBoard;

/// <summary>
/// Which monitor DBoard uses and where its windows open. Full-screen modes (digital board, lesson
/// viewer, classroom screens) open on the monitor chosen in the start window ("automatic": the one
/// with the mouse). Windows open where they were last closed, if that place is still on a screen.
/// </summary>
internal static class DisplayPlacement
{
    private const string Key = @"Software\DBoard\Display";

    internal sealed record Choice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private static string Id(RectInt32 r) => string.Create(CultureInfo.InvariantCulture, $"{r.X},{r.Y},{r.Width},{r.Height}");

    private static List<DisplayArea> All()
    {
        // Indexed, not enumerated: enumerating FindAll's list throws in some Windows App SDK versions.
        try
        {
            var all = DisplayArea.FindAll();
            var list = new List<DisplayArea>(all.Count);
            for (int i = 0; i < all.Count; i++) list.Add(all[i]);
            return list.Count > 0 ? list : [DisplayArea.Primary];
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException) { return [DisplayArea.Primary]; }
    }

    /// <summary>"Automatic" first, then every connected monitor, left to right.</summary>
    public static List<Choice> Choices()
    {
        var list = new List<Choice> { new("", Texts.Get("MonitorAuto")) };
        var primary = DisplayArea.Primary.OuterBounds;
        int number = 1;
        foreach (var display in All().OrderBy(d => d.OuterBounds.X).ThenBy(d => d.OuterBounds.Y))
        {
            var r = display.OuterBounds;
            string label = Texts.Format("MonitorNumber", number++, r.Width, r.Height);
            if (r.X == primary.X && r.Y == primary.Y) label += " · " + Texts.Get("MonitorPrimary");
            list.Add(new Choice(Id(r), label));
        }
        return list;
    }

    public static string Preferred
    {
        get => Read("Monitor") ?? "";
        set => Write("Monitor", value);
    }

    /// <summary>The chosen monitor if it is connected, else the one under the mouse, else the main one.</summary>
    public static DisplayArea Target(RectInt32? near = null)
    {
        string chosen = Preferred;
        if (chosen.Length > 0 && All().FirstOrDefault(d => Id(d.OuterBounds) == chosen) is { } display) return display;
        if (near is { } r) return DisplayArea.GetFromRect(r, DisplayAreaFallback.Nearest);
        return Native.GetCursorPos(out var cursor)
            ? DisplayArea.GetFromPoint(new PointInt32(cursor.X, cursor.Y), DisplayAreaFallback.Primary)
            : DisplayArea.Primary;
    }

    /// <summary>Where this mode's window was last closed, if that place is still on a connected screen.</summary>
    public static RectInt32? LastBounds(BoardMode mode)
    {
        if (Read("Window." + mode) is not { } text) return null;
        var parts = text.Split(',');
        if (parts.Length != 4 || !parts.All(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))) return null;
        int[] v = [.. parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture))];
        var bounds = new RectInt32(v[0], v[1], v[2], v[3]);
        if (bounds.Width < 200 || bounds.Height < 150) return null;
        int cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
        bool visible = All().Any(d => d.WorkArea is var w && cx >= w.X && cx < w.X + w.Width && cy >= w.Y && cy < w.Y + w.Height);
        return visible ? bounds : null;
    }

    public static void SaveBounds(BoardMode mode, RectInt32 bounds)
    {
        if (bounds.Width >= 200 && bounds.Height >= 150) Write("Window." + mode, Id(bounds));
    }

    public static bool IsOn(RectInt32 bounds, DisplayArea display)
    {
        var w = display.OuterBounds;
        int cx = bounds.X + bounds.Width / 2, cy = bounds.Y + bounds.Height / 2;
        return cx >= w.X && cx < w.X + w.Width && cy >= w.Y && cy < w.Y + w.Height;
    }

    /// <summary>Where a floating thing (the pen button, the transparent board's toolbar) was last put, from the top-left of its monitor's work area.</summary>
    public static PointInt32? Offset(string name)
    {
        if (Read(name) is not { } text) return null;
        var parts = text.Split(',');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
            ? new PointInt32(x, y) : null;
    }

    public static void SaveOffset(string name, PointInt32 offset) =>
        Write(name, string.Create(CultureInfo.InvariantCulture, $"{offset.X},{offset.Y}"));

    public static PointInt32? PenOffset() => Offset("Pen");

    public static void SavePenOffset(PointInt32 offset) => SaveOffset("Pen", offset);

    /// <summary>Whether the floating pen button is shown (on unless turned off in the start window).</summary>
    public static bool PenButton
    {
        get => Read("PenButton") != "0";
        set => Write("PenButton", value ? "1" : "0");
    }

    /// <summary>The pen button stays above every other window, even ones that put themselves on top (on unless turned off).</summary>
    public static bool PenOnTop
    {
        get => Read("PenOnTop") != "0";
        set => Write("PenOnTop", value ? "1" : "0");
    }

    /// <summary>A small window (timer, class tools, QR, number board, updates) opens in the middle of the chosen monitor.</summary>
    public static void CenterOnTarget(AppWindow window)
    {
        try
        {
            var size = window.Size;
            var place = Centered(Target(), size.Width, size.Height);
            window.MoveAndResize(place);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ArgumentException) { }
    }

    /// <summary>A window of this size in the middle of the display's work area.</summary>
    public static RectInt32 Centered(DisplayArea display, int width, int height)
    {
        var w = display.WorkArea;
        width = Math.Min(width, w.Width);
        height = Math.Min(height, w.Height);
        return new RectInt32(w.X + (w.Width - width) / 2, w.Y + (w.Height - height) / 2, width, height);
    }

    private static string? Read(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(name) as string;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static void Write(string name, string value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            key.SetValue(name, value);
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
}
