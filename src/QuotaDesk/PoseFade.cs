using System.Drawing;
using System.Drawing.Imaging;

namespace AIUsageMonitor;

/// <summary>
/// A short dissolve when a character changes pose (coffee → sip, typing → look, waking up...), so the change reads as a
/// movement instead of a jump. The panel draws a frame every 125–200 ms, so the old pose shows once or twice, fading.
/// Quick two-frame loops (typing, drawing, writing, cheering) are left crisp: blending them would only blur the hands.
/// </summary>
internal sealed class PoseFade
{
    public const int Ms = 280;
    public static bool Enabled;
    private string? _pose, _prev;
    private long _at;

    private static readonly HashSet<(string, string)> Loops =
    [
        ("type-a", "type-b"), ("draw-a", "draw-b"), ("write", "write-b"), ("type", "type-b"), ("cheer", "cheer-b"), ("work-a", "work-b"),
    ];

    private static bool IsLoop(string a, string b) => Loops.Contains((a, b)) || Loops.Contains((b, a));

    /// <summary>Records the pose shown now; returns the previous pose still fading out and its opacity (0 = none).</summary>
    public float Step(string pose, out string? previous)
    {
        var now = AnimClock.Now;
        if (pose != _pose)
        {
            _prev = _pose is null || IsLoop(_pose, pose) ? null : _pose;
            _pose = pose;
            _at = now;
        }
        // off. The old pose drawn over the new one left a "ghost" trail on every move;
        // a clean swap reads better than a dissolve between two drawings with arms in different places.
        if (!Enabled) { previous = null; return 0; }
        previous = _prev;
        var t = (now - _at) / (float)Ms;
        if (_prev is null || t is < 0 or >= 1) { previous = null; return 0; }
        return 0.8f * (1 - t);
    }

    /// <summary>Draws <paramref name="image"/> over <paramref name="dest"/> at the given opacity.</summary>
    public static void Draw(Graphics g, Image image, Rectangle dest, float opacity)
    {
        if (opacity <= 0.01f) return;
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = Math.Clamp(opacity, 0, 1) });
        g.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
    }
}
