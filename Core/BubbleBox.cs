namespace PersistentCity.Core
{
    public readonly struct BubbleBox
    {
        public BubbleBox(float left, float bottom, float right, float top) { Left = left; Bottom = bottom; Right = right; Top = top; }
        public float Left { get; }
        public float Bottom { get; }
        public float Right { get; }
        public float Top { get; }

        public bool Overlaps(BubbleBox other) => Left < other.Right && other.Left < Right && Bottom < other.Top && other.Bottom < Top;

        public BubbleBox Around(BubbleBox other) => new BubbleBox(System.Math.Min(Left, other.Left), System.Math.Min(Bottom, other.Bottom), System.Math.Max(Right, other.Right), System.Math.Max(Top, other.Top));

        public BubbleBox From(float x, float y, float scale) => new BubbleBox((Left - x) / scale, (Bottom - y) / scale, (Right - x) / scale, (Top - y) / scale);

        public BubbleBox At(float x, float y, float scale) => new BubbleBox(x + Left * scale, y + Bottom * scale, x + Right * scale, y + Top * scale);
    }
}
