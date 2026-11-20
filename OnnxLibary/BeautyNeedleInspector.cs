using OpenCvSharp;

namespace OnnxLibary;

/// <summary>在原图像素坐标中保存针尖外推结果。失败结果不能当作零缺损放行。</summary>
public sealed class NeedleMeasurement
{
    public bool Success { get; init; }
    public string FailureReason { get; init; } = "";
    public double MissingLengthPixels { get; init; }
    public Point2d UpperStart { get; init; }
    public Point2d LowerStart { get; init; }
    public Point2d ExpectedTip { get; init; }
    public Point2d ActualTip { get; init; }

    public NeedleMeasurement Offset(double x, double y) => new()
    {
        Success = Success,
        FailureReason = FailureReason,
        MissingLengthPixels = MissingLengthPixels,
        UpperStart = new(UpperStart.X + x, UpperStart.Y + y),
        LowerStart = new(LowerStart.X + x, LowerStart.Y + y),
        ExpectedTip = new(ExpectedTip.X + x, ExpectedTip.Y + y),
        ActualTip = new(ActualTip.X + x, ActualTip.Y + y)
    };

    public static NeedleMeasurement Failed(string reason) => new() { FailureReason = reason };
}

/// <summary>
/// YOLO 只提供定位。在灰度图中寻找具有相反边缘极性的两条收敛针体边缘，
/// 用固定方向和夹角筛选、鲁棒拟合外推理论针尖，再沿固定方向定位实际断口。所有长度均为原图像素。
/// 此方法假定完整针体的两侧近似直线，不使用检测框宽高作为断针长度。
/// </summary>
public static class BeautyNeedleInspector
{
    /// <summary>供保存的结果图使用，坐标与显示窗口一致。</summary>
    public static void DrawMeasurement(Mat image, NeedleMeasurement? measurement)
    {
        if (measurement?.Success != true || image.Empty()) return;
        Point P(Point2d point) => new((int)Math.Round(point.X), (int)Math.Round(point.Y));
        Cv2.Line(image, P(measurement.UpperStart), P(measurement.ExpectedTip), new Scalar(255, 255, 0), 1);
        Cv2.Line(image, P(measurement.LowerStart), P(measurement.ExpectedTip), new Scalar(255, 255, 0), 1);
        Cv2.Line(image, P(measurement.ActualTip), P(measurement.ExpectedTip), new Scalar(0, 255, 255), 2);
        Cv2.DrawMarker(image, P(measurement.ExpectedTip), new Scalar(0, 255, 255), MarkerTypes.Cross, 9, 1);
        Cv2.DrawMarker(image, P(measurement.ActualTip), new Scalar(0, 255, 255), MarkerTypes.Cross, 7, 1);
    }

    private sealed record Candidate(Point2d Tip, Point2d Axis, Point2d Normal,
        Point2d A, Point2d B, Point2d C, Point2d D, double Score, bool Guided = false);

    public static NeedleMeasurement Measure(Mat image, Rect2d detection, NeedleGeometryConstraints? geometry = null,
        Action<string>? diagnostics = null)
    {
        geometry ??= new NeedleGeometryConstraints();
        diagnostics?.Invoke("pass: strong edges");
        var first = MeasurePass(image, detection, geometry, 10, 30, diagnostics);
        if (first.Success) return first;
        diagnostics?.Invoke("pass: low-contrast edges");
        var second = MeasurePass(image, detection, geometry, 4, 12, diagnostics);
        return second.Success || first.FailureReason.StartsWith("未找到符合") ? second : first;
    }

    private static NeedleMeasurement MeasurePass(Mat image, Rect2d detection, NeedleGeometryConstraints geometry,
        double cannyLow, double cannyHigh, Action<string>? diagnostics)
    {
        if (!geometry.IsValid) return NeedleMeasurement.Failed("针体固定方向或夹角约束配置无效");
        if (image.Empty() || image.Depth() != MatType.CV_8U ||
            (image.Channels() != 1 && image.Channels() != 3))
            return NeedleMeasurement.Failed("测量图像必须为8位灰度或彩色图");
        if (!double.IsFinite(detection.X) || !double.IsFinite(detection.Y) ||
            !double.IsFinite(detection.Width) || !double.IsFinite(detection.Height) ||
            detection.Width < 12 || detection.Height < 12)
            return NeedleMeasurement.Failed("针体检测区域过小或坐标无效");

        double size = Math.Max(detection.Width, detection.Height);
        if (detection.X < 2 || detection.Y < 2 ||
            detection.Right > image.Width - 2 || detection.Bottom > image.Height - 2)
            return NeedleMeasurement.Failed("针体检测区域被图像边界截断");
        int x = Math.Max(0, (int)Math.Floor(detection.X - size * .25));
        int y = Math.Max(0, (int)Math.Floor(detection.Y - size * .25));
        int right = Math.Min(image.Width, (int)Math.Ceiling(detection.Right + size * .25));
        int bottom = Math.Min(image.Height, (int)Math.Ceiling(detection.Bottom + size * .25));
        using var roi = image[new Rect(x, y, right - x, bottom - y)];
        using var gray = new Mat();
        if (roi.Channels() == 3) Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);
        else roi.CopyTo(gray);
        using var smooth = new Mat();
        Cv2.GaussianBlur(gray, smooth, new Size(3, 3), .8);
        var box = new Rect2d(detection.X - x, detection.Y - y, detection.Width, detection.Height);
        using var edges = new Mat();
        Cv2.Canny(smooth, edges, cannyLow, cannyHigh);
        RestrictEdgesToDetection(edges, box, size);
        var rawSegments = Cv2.HoughLinesP(edges, 1, Math.PI / 180,
                Math.Max(10, (int)(size * .10)), size * .20, Math.Max(3, size * .08));
        if (cannyLow < 10)
        {
            using var strongEdges = new Mat();
            Cv2.Canny(smooth, strongEdges, 10, 30);
            RestrictEdgesToDetection(strongEdges, box, size);
            var strongSegments = Cv2.HoughLinesP(strongEdges, 1, Math.PI / 180,
                Math.Max(10, (int)(size * .10)), size * .20, Math.Max(3, size * .08));
            rawSegments = rawSegments.Concat(strongSegments).Distinct().ToArray();
        }
        var segments = rawSegments
            .Where(s => geometry.AcceptsSegment(ToPoint(s.P1), ToPoint(s.P2)))
            .OrderByDescending(s => Distance(ToPoint(s.P1), ToPoint(s.P2))).Take(60).ToArray();
        diagnostics?.Invoke($"segments: raw={rawSegments.Length}, direction-filtered={segments.Length}");
        foreach (var line in segments)
            diagnostics?.Invoke($"line: {line.P1}->{line.P2}");
        var candidates = new List<Candidate>();
        if (cannyLow >= 10) candidates.AddRange(GuidedCandidates(smooth, box, size, geometry));
        for (int i = 0; i < segments.Length; i++)
            for (int j = i + 1; j < segments.Length; j++)
            {
                var candidate = MakeCandidate(smooth, box, segments[i], segments[j], size, geometry, diagnostics);
                if (candidate != null) candidates.Add(candidate);
            }

        diagnostics?.Invoke($"candidates: {candidates.Count}");
        string? firstFailure = null;
        foreach (var candidate in candidates.OrderByDescending(c => c.Guided).ThenByDescending(c => c.Score).Take(32))
        {
            var measured = MeasureCandidate(smooth, edges, candidate, size, geometry);
            diagnostics?.Invoke($"attempt: score={candidate.Score:F2}, {candidate.A}->{candidate.B}; {candidate.C}->{candidate.D}; tip={candidate.Tip}; {(measured.Success ? "OK" : measured.FailureReason)}");
            if (measured.Success) return measured.Offset(x, y);
            firstFailure ??= measured.FailureReason;
        }
        return NeedleMeasurement.Failed(candidates.Count == 0
            ? "未找到符合固定方向和夹角的两侧针体边缘" : firstFailure ?? "针尖外推不可靠");
    }

    private static void RestrictEdgesToDetection(Mat edges, Rect2d box, double size)
    {
        // 扩展灰度图只用于断口/背景采样；候选边不能跑到框外的底座圆弧和背景上。
        int margin = Math.Max(1, (int)Math.Ceiling(size * .02));
        int x1 = Math.Max(0, (int)Math.Floor(box.X) - margin), y1 = Math.Max(0, (int)Math.Floor(box.Y) - margin);
        int x2 = Math.Min(edges.Width, (int)Math.Ceiling(box.Right) + margin);
        int y2 = Math.Min(edges.Height, (int)Math.Ceiling(box.Bottom) + margin);
        using var clipped = new Mat(edges.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var source = edges[new Rect(x1, y1, x2 - x1, y2 - y1)];
        using var target = clipped[new Rect(x1, y1, x2 - x1, y2 - y1)];
        source.CopyTo(target);
        clipped.CopyTo(edges);
    }

    private static Candidate? MakeCandidate(Mat gray, Rect2d box, LineSegmentPoint l1,
        LineSegmentPoint l2, double size, NeedleGeometryConstraints geometry, Action<string>? diagnostics)
        => MakeCandidate(gray, box, ToPoint(l1.P1), ToPoint(l1.P2), ToPoint(l2.P1), ToPoint(l2.P2), size, geometry, diagnostics);

    private static Candidate? MakeCandidate(Mat gray, Rect2d box, Point2d a, Point2d b, Point2d c, Point2d d,
        double size, NeedleGeometryConstraints geometry, Action<string>? diagnostics, bool guided = false)
    {
        // 检测框外的尾部反光经常产生直线，线段中心必须落在模型定位的针体内。
        foreach (var midpoint in new[] { Scale(Add(a, b), .5), Scale(Add(c, d), .5) })
            if (midpoint.X < box.X - size * .05 || midpoint.X > box.Right + size * .05 ||
                midpoint.Y < box.Y - size * .05 || midpoint.Y > box.Bottom + size * .05) return Reject(diagnostics, "midpoint outside box");
        if (!Intersection(a, b, c, d, out var tip)) return Reject(diagnostics, "parallel");
        if (tip.X < box.X - size * .25 || tip.X > box.Right + size * .25 ||
            tip.Y < box.Y - size * .25 || tip.Y > box.Bottom + size * .25) return Reject(diagnostics, "tip outside box");
        if (Distance(a, tip) < Distance(b, tip)) (a, b) = (b, a);
        if (Distance(c, tip) < Distance(d, tip)) (c, d) = (d, c);
        Point2d u1 = Unit(Subtract(tip, a)), u2 = Unit(Subtract(tip, c));
        if (!geometry.AcceptsSeed(u1, u2)) return Reject(diagnostics, "pair angles");
        // 两段必须都在针尖后方，不能把交叉纹理作为两侧。
        double endpointSlack = Math.Max(2, size * .04); // 初始像素线段允许在交点处有少量量化误差。
        if (Dot(Subtract(tip, b), u1) < -endpointSlack || Dot(Subtract(tip, d), u2) < -endpointSlack) return Reject(diagnostics, "intersection inside segment");
        var axis = Unit(Add(u1, u2));
        var normal = new Point2d(-axis.Y, axis.X);
        var center = new Point2d(box.X + box.Width / 2, box.Y + box.Height / 2);
        var centerOffset = Subtract(tip, center);
        if (Dot(centerOffset, axis) < size * .30 ||
            Math.Abs(Dot(centerOffset, normal)) > size * .30) return Reject(diagnostics, "tip center offset");
        double far = Math.Max(Dot(Subtract(a, tip), axis), Dot(Subtract(c, tip), axis));
        double near = Math.Min(Dot(Subtract(b, tip), axis), Dot(Subtract(d, tip), axis));
        near = Math.Min(near, -3);
        // 反光会让两侧清晰线段前后错开；直线求交不要求两侧在轴向有重叠。
        // 限制错开距离，并在各自真正有边缘支持的区间检查极性，不能跨空白区取样。
        double gap = Math.Max(0, far - near);
        if (gap > size * .25) return Reject(diagnostics, "side support gap");
        double far1 = Dot(Subtract(a, tip), axis), near1 = Math.Min(-3, Dot(Subtract(b, tip), axis));
        double far2 = Dot(Subtract(c, tip), axis), near2 = Math.Min(-3, Dot(Subtract(d, tip), axis));
        double span1 = near1 - far1, span2 = near2 - far2;
        if (Math.Min(span1, span2) < size * .15) return Reject(diagnostics, "side support too short");
        // 每条边的内侧应比外侧暗；避免选中尾部反光、圆弧或背景纹理。
        double contrast1 = EdgeContrast(gray, a, b, tip, axis, normal, far1 + span1 * .1, near1 - span1 * .1);
        double contrast2 = EdgeContrast(gray, c, d, tip, axis, normal, far2 + span2 * .1, near2 - span2 * .1);
        if (contrast1 < 3 || contrast2 < 3) return Reject(diagnostics, "side contrast");
        double support = Math.Min(span1, span2) + Math.Max(0, near - far) * .5;
        double score = support * Math.Sqrt(contrast1 * contrast2) /
            ((1 + Math.Abs(Dot(centerOffset, normal)) / size * 3 + gap / size * 4) * geometry.DeviationPenalty(u1, u2));
        return new Candidate(tip, axis, normal, a, b, c, d, score, guided);
    }

    private static IEnumerable<Candidate> GuidedCandidates(Mat gray, Rect2d box, double size, NeedleGeometryConstraints geometry)
    {
        var center = new Point2d(box.X + box.Width / 2, box.Y + box.Height / 2);
        var axis = geometry.Axis;
        var normal = new Point2d(-axis.Y, axis.X);
        // 同一产品方向固定，用固定方向的灰度卡尺沿整段针体找边，避免短霍夫线段的随机组合。
        foreach (double advance in new[] { .40, .50, .60 })
        foreach (double lateral in new[] { -.08, 0, .08 })
        {
            var tip = Add(Add(center, Scale(axis, size * advance)), Scale(normal, size * lateral));
            if (!CaliperSide(gray, box, center, tip, axis, normal, size, -1, geometry, out var a, out var b) ||
                !CaliperSide(gray, box, center, tip, axis, normal, size, 1, geometry, out var c, out var d)) continue;
            var candidate = MakeCandidate(gray, box, a, b, c, d, size, geometry, null, guided: true);
            if (candidate != null && geometry.Accepts(Unit(Subtract(candidate.Tip, candidate.A)), Unit(Subtract(candidate.Tip, candidate.C))))
                yield return candidate;
        }
    }

    private static bool CaliperSide(Mat gray, Rect2d box, Point2d center, Point2d tip, Point2d axis, Point2d normal,
        double size, int side, NeedleGeometryConstraints geometry, out Point2d a, out Point2d b)
    {
        a = b = default;
        var points = new List<Point2f>();
        double tipT = Dot(Subtract(tip, center), axis), tipS = Dot(Subtract(tip, center), normal);
        double slope = Math.Tan(geometry.TipAngleDegrees * Math.PI / 360);
        for (double t = -size * .20; t <= size * .28; t += 1)
        {
            double predicted = tipS + side * (tipT - t) * slope;
            double bestS = double.NaN;
            var peaks = new List<(double S, double Score)>();
            for (double shift = -size * .10; shift <= size * .10; shift += .5)
            {
                double s = predicted + shift;
                if (side * s < 2) continue;
                var point = Add(Add(center, Scale(axis, t)), Scale(normal, s));
                if (point.X < box.X - 2 || point.X > box.Right + 2 || point.Y < box.Y - 2 || point.Y > box.Bottom + 2) continue;
                double inside = Sample(gray, Add(point, Scale(normal, -side * 1.5)));
                double outside = Sample(gray, Add(point, Scale(normal, side * 1.5)));
                if (!double.IsFinite(inside) || !double.IsFinite(outside) || outside - inside < 2) continue;
                double score = (outside - inside) / (1 + Math.Pow(shift / (size * .07), 2));
                peaks.Add((s, score));
            }
            for (int i = 1; i < peaks.Count - 1; i++)
                if (peaks[i].Score >= 3 && peaks[i].Score >= peaks[i - 1].Score && peaks[i].Score >= peaks[i + 1].Score
                    && (!double.IsFinite(bestS) || side * peaks[i].S > side * bestS))
                    bestS = peaks[i].S;
            if (double.IsFinite(bestS))
            {
                var point = Add(Add(center, Scale(axis, t)), Scale(normal, bestS));
                points.Add(new Point2f((float)point.X, (float)point.Y));
            }
        }
        if (points.Count < Math.Max(10, size * .20)) return false;
        var line = Cv2.FitLine(points, DistanceTypes.Huber, 0, .01, .01);
        var origin = new Point2d(line.X1, line.Y1);
        var direction = new Point2d(line.Vx, line.Vy);
        if (Dot(direction, axis) < 0) direction = Scale(direction, -1);
        var inliers = points.Where(p => Math.Abs(Cross(Subtract(new Point2d(p.X, p.Y), origin), direction)) <= 1.5).ToArray();
        if (inliers.Length < points.Count * .65 || inliers.Length < 10) return false;
        line = Cv2.FitLine(inliers, DistanceTypes.Huber, 0, .01, .01);
        origin = new Point2d(line.X1, line.Y1); direction = new Point2d(line.Vx, line.Vy);
        if (Dot(direction, axis) < 0) direction = Scale(direction, -1);
        var projected = inliers.Select(p => Dot(Subtract(new Point2d(p.X, p.Y), origin), direction)).OrderBy(v => v).ToArray();
        if (projected[^1] - projected[0] < size * .25) return false;
        a = Add(origin, Scale(direction, projected[0]));
        b = Add(origin, Scale(direction, projected[^1]));
        // 长距离卡尺点也必须近似直线；底座圆弧的连续弯曲不能由短局部切线蒙混过关。
        var first = inliers.Where(p => Dot(Subtract(new Point2d(p.X, p.Y), origin), direction) <= projected[0] + (projected[^1] - projected[0]) * .35).ToArray();
        var last = inliers.Where(p => Dot(Subtract(new Point2d(p.X, p.Y), origin), direction) >= projected[0] + (projected[^1] - projected[0]) * .65).ToArray();
        if (first.Length < 4 || last.Length < 4) return false;
        var f = Cv2.FitLine(first, DistanceTypes.Huber, 0, .01, .01);
        var l = Cv2.FitLine(last, DistanceTypes.Huber, 0, .01, .01);
        return Math.Abs(f.Vx * l.Vx + f.Vy * l.Vy) >= Math.Cos(10 * Math.PI / 180);
    }

    private static Candidate? Reject(Action<string>? diagnostics, string reason)
    {
        diagnostics?.Invoke("pair rejected: " + reason);
        return null;
    }

    private static double EdgeContrast(Mat image, Point2d a, Point2d b, Point2d tip,
        Point2d axis, Point2d normal, double far, double near)
    {
        var values = new List<double>();
        double side = Math.Sign(Dot(Subtract(a, tip), normal));
        if (side == 0) return 0;
        for (int i = 0; i < 9; i++)
        {
            double t = far + (near - far) * (i + .5) / 9;
            if (!PointOnLineAt(a, b, tip, axis, t, out var p)) continue;
            double inside = Sample(image, Add(p, Scale(normal, -side * 3)));
            double outside = Sample(image, Add(p, Scale(normal, side * 3)));
            if (double.IsFinite(inside) && double.IsFinite(outside)) values.Add(outside - inside);
        }
        return values.Count >= 6 ? Median(values) : 0;
    }

    private static NeedleMeasurement MeasureCandidate(Mat gray, Mat edges, Candidate candidate, double size,
        NeedleGeometryConstraints geometry)
    {
        Point2d a = candidate.A, b = candidate.B, c = candidate.C, d = candidate.D;
        if (!candidate.Guided)
        {
            if (!RefineLine(edges, candidate.A, candidate.B, candidate.Tip, size, out a, out b, out string reason))
                return NeedleMeasurement.Failed("第1侧：" + reason);
            if (!RefineLine(edges, candidate.C, candidate.D, candidate.Tip, size, out c, out d, out reason))
                return NeedleMeasurement.Failed("第2侧：" + reason);
        }
        if (!Intersection(a, b, c, d, out var tip) || Distance(tip, candidate.Tip) > size * .12)
            return NeedleMeasurement.Failed("两侧边缘拟合不稳定");
        // 必须复核拟合后的真实直线方向，而不是沿用原始线段到交点的方向。
        var u1 = Unit(Subtract(b, a));
        var u2 = Unit(Subtract(d, c));
        if (Dot(u1, candidate.Axis) < 0) u1 = Scale(u1, -1);
        if (Dot(u2, candidate.Axis) < 0) u2 = Scale(u2, -1);
        if (!geometry.Accepts(u1, u2))
        {
            double opening = Math.Acos(Math.Clamp(Dot(u1, u2), -1, 1)) * 180 / Math.PI;
            var bisector = Add(u1, u2);
            return NeedleMeasurement.Failed($"拟合方向{Math.Atan2(bisector.Y, bisector.X) * 180 / Math.PI:F1}°/夹角{opening:F1}°不符合固定基准");
        }
        var upperStart = Add(a, Scale(u1, Dot(Subtract(candidate.A, a), u1)));
        var upperEnd = Add(a, Scale(u1, Dot(Subtract(candidate.B, a), u1)));
        var lowerStart = Add(c, Scale(u2, Dot(Subtract(candidate.C, c), u2)));
        var lowerEnd = Add(c, Scale(u2, Dot(Subtract(candidate.D, c), u2)));
        var axis = geometry.Axis;
        var normal = new Point2d(-axis.Y, axis.X);
        double far = Math.Min(Dot(Subtract(upperStart, tip), axis), Dot(Subtract(lowerStart, tip), axis));
        double near = Math.Min(Dot(Subtract(upperEnd, tip), axis), Dot(Subtract(lowerEnd, tip), axis));
        near = Math.Min(near, -3);
        var insideValues = new List<double>();
        var outsideValues = new List<double>();
        for (int i = 0; i < 11; i++)
        {
            insideValues.Add(Profile(gray, Add(tip, Scale(axis, far + (near - far) * i / 10)), normal));
            outsideValues.Add(Profile(gray, Add(tip, Scale(axis, 3 + size * .10 * i / 10)), normal));
        }
        if (insideValues.Any(v => !double.IsFinite(v)) || outsideValues.Any(v => !double.IsFinite(v)))
            return NeedleMeasurement.Failed("理论针尖超出可测量范围");
        double inside = Median(insideValues), outside = Median(outsideValues);
        if (outside - inside < 6) return NeedleMeasurement.Failed("针尖与背景对比度不足");
        double threshold = (inside + outside) / 2;
        // 从完整针体向外搜索；连续三个采样越过阈值才接受断口，抑制单个噪声点。
        double start = Math.Min(near - 2, far + (near - far) * .65);
        if (Profile(gray, Add(tip, Scale(axis, start)), normal) >= threshold)
            return NeedleMeasurement.Failed("完整针体中轴不清晰");
        int run = 0;
        double crossing = double.NaN, previous = inside;
        double lastStableCrossing = double.NaN;
        for (double t = start; t <= size * .10; t += .5)
        {
            double value = Profile(gray, Add(tip, Scale(axis, t)), normal);
            if (!double.IsFinite(value)) break;
            if (value >= threshold)
            {
                if (run == 0)
                {
                    double fraction = Math.Abs(value - previous) > .001
                        ? Math.Clamp((threshold - previous) / (value - previous), 0, 1) : 1;
                    crossing = t - .5 + .5 * fraction;
                }
                if (++run >= 3)
                    lastStableCrossing = crossing;
            }
            else run = 0;
            previous = value;
        }
        // 内部反光或孔洞之后若重新出现暗针体，前一次跃迁不能作为针体末端。
        // 采用最后一次进入连续背景的跃迁，防止把内部亮斑算成很长的缺损。
        if (run >= 3 && double.IsFinite(lastStableCrossing))
        {
            crossing = lastStableCrossing;
            if (crossing < -size * .60 || crossing > size * .08)
                return NeedleMeasurement.Failed("断口与理论针尖位置不一致");
            return new NeedleMeasurement
            {
                Success = true,
                MissingLengthPixels = Math.Max(0, -crossing),
                UpperStart = upperStart,
                LowerStart = lowerStart,
                ExpectedTip = tip,
                ActualTip = Add(tip, Scale(axis, crossing))
            };
        }
        return NeedleMeasurement.Failed("未找到可靠的断口灰度跃迁");
    }

    private static bool RefineLine(Mat edges, Point2d a, Point2d b, Point2d tip, double size,
        out Point2d p, out Point2d q, out string reason)
    {
        reason = "";
        p = q = default;
        var delta = Subtract(b, a);
        double length = Math.Sqrt(Dot(delta, delta));
        var direction = Unit(delta);
        double extension = size * .25;
        double alongEnd = Math.Min(length + extension, Dot(Subtract(tip, a), direction) - 3);
        var extendedA = Add(a, Scale(direction, -extension));
        var extendedB = Add(a, Scale(direction, alongEnd));
        var points = new List<Point2f>();
        int x1 = Math.Max(0, (int)Math.Min(extendedA.X, extendedB.X) - 3), x2 = Math.Min(edges.Width - 1, (int)Math.Max(extendedA.X, extendedB.X) + 3);
        int y1 = Math.Max(0, (int)Math.Min(extendedA.Y, extendedB.Y) - 3), y2 = Math.Min(edges.Height - 1, (int)Math.Max(extendedA.Y, extendedB.Y) + 3);
        for (int y = y1; y <= y2; y++)
            for (int x = x1; x <= x2; x++)
            {
                if (edges.At<byte>(y, x) == 0) continue;
                var offset = Subtract(new Point2d(x, y), a);
                double along = Dot(offset, direction);
                if (along >= -extension && along <= alongEnd && Math.Abs(Cross(offset, direction)) < 2)
                    points.Add(new Point2f(x, y));
            }
        if (points.Count < 8) { reason = "边缘点不足"; return false; }
        var line = Cv2.FitLine(points, DistanceTypes.Huber, 0, .01, .01);
        p = new Point2d(line.X1, line.Y1);
        q = new Point2d(line.X1 + line.Vx, line.Y1 + line.Vy);
        var origin = p;
        double residual = Median(points.Select(v => Math.Abs(Cross(Subtract(new Point2d(v.X, v.Y), origin),
            new Point2d(line.Vx, line.Vy)))).ToList());
        if (residual > 1.5) { reason = "边缘拟合残差过大"; return false; }
        double supportStart = points.Min(v => Dot(Subtract(new Point2d(v.X, v.Y), a), direction));
        double supportEnd = points.Max(v => Dot(Subtract(new Point2d(v.X, v.Y), a), direction));
        var first = points.Where(v => Dot(Subtract(new Point2d(v.X, v.Y), a), direction) <= supportStart + (supportEnd - supportStart) * .35).ToArray();
        var last = points.Where(v => Dot(Subtract(new Point2d(v.X, v.Y), a), direction) >= supportStart + (supportEnd - supportStart) * .65).ToArray();
        if (first.Length < 4 || last.Length < 4) { reason = "线段端部边缘不连续"; return false; }
        var firstLine = Cv2.FitLine(first, DistanceTypes.Huber, 0, .01, .01);
        var lastLine = Cv2.FitLine(last, DistanceTypes.Huber, 0, .01, .01);
        // 原图上的短线段分成首尾后，常常每段只剩6~10像素。一像素量化抖动
        // 就可能造成10°以上的局部倾角差，不能直接按固定6°误判为底座圆弧。
        double Span(Point2f[] pts)
        {
            var projected = pts.Select(v => Dot(Subtract(new Point2d(v.X, v.Y), a), direction)).ToArray();
            return projected.Max() - projected.Min();
        }
        double uncertainty = (Math.Atan2(1, Math.Max(1, Span(first))) +
            Math.Atan2(1, Math.Max(1, Span(last)))) * 180 / Math.PI;
        double allowedChange = 6 + Math.Min(10, uncertainty);
        double angleChange = Math.Acos(Math.Clamp(Math.Abs(firstLine.Vx * lastLine.Vx + firstLine.Vy * lastLine.Vy), 0, 1)) * 180 / Math.PI;
        if (angleChange > allowedChange) { reason = $"首尾切线变化{angleChange:F1}°超过允许{allowedChange:F1}°"; return false; }
        return true;
    }

    private static double Profile(Mat image, Point2d p, Point2d normal) =>
        Median(new List<double> { Sample(image, p), Sample(image, Add(p, normal)), Sample(image, Subtract(p, normal)) });

    private static double Sample(Mat image, Point2d p)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= image.Width - 1 || p.Y >= image.Height - 1) return double.NaN;
        int x = (int)p.X, y = (int)p.Y;
        double dx = p.X - x, dy = p.Y - y;
        return image.At<byte>(y, x) * (1 - dx) * (1 - dy) + image.At<byte>(y, x + 1) * dx * (1 - dy)
            + image.At<byte>(y + 1, x) * (1 - dx) * dy + image.At<byte>(y + 1, x + 1) * dx * dy;
    }

    private static bool PointOnLineAt(Point2d a, Point2d b, Point2d origin, Point2d axis, double t, out Point2d p)
    {
        var delta = Subtract(b, a);
        double denominator = Dot(delta, axis);
        p = default;
        if (Math.Abs(denominator) < .001) return false;
        p = Add(a, Scale(delta, (t - Dot(Subtract(a, origin), axis)) / denominator));
        return true;
    }

    private static bool Intersection(Point2d a, Point2d b, Point2d c, Point2d d, out Point2d p)
    {
        var ab = Subtract(b, a); var cd = Subtract(d, c);
        double denominator = Cross(ab, cd);
        p = default;
        if (Math.Abs(denominator) < 1e-6) return false;
        p = Add(a, Scale(ab, Cross(Subtract(c, a), cd) / denominator));
        return double.IsFinite(p.X) && double.IsFinite(p.Y);
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0 || values.Any(v => !double.IsFinite(v))) return double.NaN;
        values.Sort();
        return (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
    }
    private static Point2d ToPoint(Point p) => new(p.X, p.Y);
    private static Point2d Add(Point2d a, Point2d b) => new(a.X + b.X, a.Y + b.Y);
    private static Point2d Subtract(Point2d a, Point2d b) => new(a.X - b.X, a.Y - b.Y);
    private static Point2d Scale(Point2d a, double value) => new(a.X * value, a.Y * value);
    private static double Dot(Point2d a, Point2d b) => a.X * b.X + a.Y * b.Y;
    private static double Cross(Point2d a, Point2d b) => a.X * b.Y - a.Y * b.X;
    private static double Distance(Point2d a, Point2d b) => Math.Sqrt(Dot(Subtract(a, b), Subtract(a, b)));
    private static Point2d Unit(Point2d p) => Scale(p, 1 / Math.Max(.000001, Math.Sqrt(Dot(p, p))));
}
