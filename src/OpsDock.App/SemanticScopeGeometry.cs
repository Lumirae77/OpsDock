using Rectangle = System.Drawing.Rectangle;

namespace OpsDock.App;

internal static class SemanticScopeGeometry
{
    // The full rectangle must be covered by the union, not the bounding box.
    internal static bool Contains(Rectangle rect, IEnumerable<Rectangle> screens)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return false;
        var uncovered = new List<Rectangle> { rect };
        foreach (var screen in screens)
        {
            var next = new List<Rectangle>();
            foreach (var part in uncovered)
            {
                var clip = Rectangle.Intersect(part, screen);
                if (clip.Width <= 0 || clip.Height <= 0) { next.Add(part); continue; }
                Add(part.Left,part.Top,part.Right,clip.Top);
                Add(part.Left,clip.Bottom,part.Right,part.Bottom);
                Add(part.Left,clip.Top,clip.Left,clip.Bottom);
                Add(clip.Right,clip.Top,part.Right,clip.Bottom);
                void Add(int l,int t,int r,int b)
                {
                    if (r > l && b > t) next.Add(Rectangle.FromLTRB(l,t,r,b));
                }
            }
            uncovered = next;
            if(uncovered.Count == 0) return true;
        }
        return false;
    }
}
