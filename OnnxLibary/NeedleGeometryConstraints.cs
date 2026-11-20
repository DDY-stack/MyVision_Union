using OpenCvSharp;

namespace OnnxLibary;

/// <summary>同一产品的针体方向及夹角是固定基准，不从圆形底座或单张图的灰度重心推测。</summary>
public sealed class NeedleGeometryConstraints
{
    public const double DefaultDirectionDegrees = -10;
    public const double DefaultAxisToleranceDegrees = 8;
    public const double DefaultTipAngleDegrees = 45;
    public const double DefaultTipAngleToleranceDegrees = 10;

    /// <summary>图像坐标：向右0°，向下90°，向上为负。</summary>
    public double DirectionDegrees { get; init; } = DefaultDirectionDegrees;
    public double AxisToleranceDegrees { get; init; } = DefaultAxisToleranceDegrees;
    public double TipAngleDegrees { get; init; } = DefaultTipAngleDegrees;
    public double TipAngleToleranceDegrees { get; init; } = DefaultTipAngleToleranceDegrees;

    public bool IsValid => double.IsFinite(DirectionDegrees) && DirectionDegrees >= -180 && DirectionDegrees <= 180
        && double.IsFinite(AxisToleranceDegrees) && AxisToleranceDegrees >= 0 && AxisToleranceDegrees <= 45
        && double.IsFinite(TipAngleDegrees) && TipAngleDegrees >= 10 && TipAngleDegrees <= 150
        && double.IsFinite(TipAngleToleranceDegrees) && TipAngleToleranceDegrees >= 0 && TipAngleToleranceDegrees <= 45
        && TipAngleDegrees - TipAngleToleranceDegrees > 0 && TipAngleDegrees + TipAngleToleranceDegrees < 180;

    public Point2d Axis => new(Math.Cos(DirectionDegrees * Math.PI / 180), Math.Sin(DirectionDegrees * Math.PI / 180));

    /// <summary>两条方向向量均须指向针尖；同时约束单边倾角、夹角和有向角平分线。</summary>
    public bool Accepts(Point2d first, Point2d second)
        => Accepts(first, second, 0);

    internal bool AcceptsSeed(Point2d first, Point2d second) => Accepts(first, second, 3);

    private bool Accepts(Point2d first, Point2d second, double seedSlack)
    {
        if (!IsValid || !ValidDirection(first) || !ValidDirection(second)) return false;
        double firstAngle = Angle(first), secondAngle = Angle(second);
        double firstOffset = Difference(firstAngle, DirectionDegrees), secondOffset = Difference(secondAngle, DirectionDegrees);
        if (firstOffset * secondOffset >= 0 || !AcceptsSide(firstOffset, seedSlack) || !AcceptsSide(secondOffset, seedSlack)) return false;
        double opening = Math.Abs(Difference(firstAngle, secondAngle));
        double axis = Angle(new Point2d(first.X / Length(first) + second.X / Length(second),
            first.Y / Length(first) + second.Y / Length(second)));
        return Math.Abs(opening - TipAngleDegrees) <= TipAngleToleranceDegrees + seedSlack + 1e-7
            && Math.Abs(Difference(axis, DirectionDegrees)) <= AxisToleranceDegrees + seedSlack + 1e-7;
    }

    internal bool AcceptsSegment(Point2d first, Point2d second)
    {
        var direction = new Point2d(second.X - first.X, second.Y - first.Y);
        if (!ValidDirection(direction)) return false;
        var axis = Axis;
        if (direction.X * axis.X + direction.Y * axis.Y < 0) direction = new Point2d(-direction.X, -direction.Y);
        return AcceptsSide(Difference(Angle(direction), DirectionDegrees), 3);
    }

    internal double DeviationPenalty(Point2d first, Point2d second)
    {
        double openingError = Math.Abs(Math.Abs(Difference(Angle(first), Angle(second))) - TipAngleDegrees);
        double axisError = Math.Abs(Difference(Angle(new Point2d(first.X + second.X, first.Y + second.Y)), DirectionDegrees));
        return 1 + Math.Pow(openingError / Math.Max(1, TipAngleToleranceDegrees), 2)
            + Math.Pow(axisError / Math.Max(1, AxisToleranceDegrees), 2);
    }

    // 单边也必须接近固定方向±半夹角，防止一边借用圆弧、另一边反向补偿角度。
    private bool AcceptsSide(double offset, double seedSlack) => Math.Abs(Math.Abs(offset) - TipAngleDegrees / 2)
        <= AxisToleranceDegrees + TipAngleToleranceDegrees / 2 + seedSlack + 1e-7;
    private static double Angle(Point2d p) => Math.Atan2(p.Y, p.X) * 180 / Math.PI;
    private static double Length(Point2d p) => Math.Sqrt(p.X * p.X + p.Y * p.Y);
    private static bool ValidDirection(Point2d p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && Length(p) > 1e-6;
    private static double Difference(double a, double b) => ((a - b + 540) % 360 + 360) % 360 - 180;
}
