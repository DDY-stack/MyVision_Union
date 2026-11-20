using OpenCvSharp;

namespace OnnxLibary;

/// <summary>手工选取两条针体侧边的四个图像点后量角，不套用当前检测方向约束。</summary>
public sealed class NeedleAngleMeasurement
{
    public bool Success { get; private init; }
    public string FailureReason { get; private init; } = "";
    public double OpeningDegrees { get; private init; }
    public double DirectionDegrees { get; private init; }
    public double FirstEdgeDegrees { get; private init; }
    public double SecondEdgeDegrees { get; private init; }
    public Point2d Intersection { get; private init; }

    public static NeedleAngleMeasurement Measure(Point2d a, Point2d b, Point2d c, Point2d d)
    {
        if (new[] { a, b, c, d }.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            return Failed("选点坐标无效，请重新量角。");
        var first = new Point2d(b.X - a.X, b.Y - a.Y);
        var second = new Point2d(d.X - c.X, d.Y - c.Y);
        double firstLength = Length(first), secondLength = Length(second);
        if (firstLength < 5 || secondLength < 5)
            return Failed("同一侧边的两点至少间隔5个原图像素，请取较长的直边段。");
        double denominator = Cross(first, second);
        if (Math.Abs(denominator / (firstLength * secondLength)) < Math.Sin(Math.PI / 180))
            return Failed("两条线近似平行，无法可靠确定针尖方向。");
        var offset = new Point2d(c.X - a.X, c.Y - a.Y);
        double t = Cross(offset, second) / denominator, s = Cross(offset, first) / denominator;
        // 选取两侧尚未汇合的线段；交点在线段内部时无法可靠区分尾部和针尖。
        if ((t > .02 && t < .98) || (s > .02 && s < .98))
            return Failed("交点位于选取线段内部，请沿针体两侧分别取点，避开相互交叉的线段。");
        var intersection = new Point2d(a.X + first.X * t, a.Y + first.Y * t);
        if (!double.IsFinite(intersection.X) || !double.IsFinite(intersection.Y) ||
            Math.Max(Math.Abs(t), Math.Abs(s)) > 50)
            return Failed("两侧交点过远，请延长选取的直边段后重试。");
        // 无论点选次序如何，两条边都统一朝向共同交点，避免误取补角或反向中心线。
        if (t < .5) first = new Point2d(-first.X, -first.Y);
        if (s < .5) second = new Point2d(-second.X, -second.Y);
        var u1 = new Point2d(first.X / firstLength, first.Y / firstLength);
        var u2 = new Point2d(second.X / secondLength, second.Y / secondLength);
        return new NeedleAngleMeasurement
        {
            Success = true,
            OpeningDegrees = Math.Acos(Math.Clamp(u1.X * u2.X + u1.Y * u2.Y, -1, 1)) * 180 / Math.PI,
            DirectionDegrees = Angle(new Point2d(u1.X + u2.X, u1.Y + u2.Y)),
            FirstEdgeDegrees = Angle(u1),
            SecondEdgeDegrees = Angle(u2),
            Intersection = intersection
        };
    }

    private static NeedleAngleMeasurement Failed(string reason) => new() { FailureReason = reason };
    private static double Length(Point2d p) => Math.Sqrt(p.X * p.X + p.Y * p.Y);
    private static double Cross(Point2d a, Point2d b) => a.X * b.Y - a.Y * b.X;
    private static double Angle(Point2d p) => Math.Atan2(p.Y, p.X) * 180 / Math.PI;
}
