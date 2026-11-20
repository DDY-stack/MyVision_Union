using MyVision.Models.Structures;

internal static class Program
{
    private static int passed;

    private static void Main()
    {
        ClosedContourOpensAndJoinsAtSeam();
        SparseLinesSplitAtSubpixelIntersections();
        SweptBrushHasNoGaps();
        WholeRemovalAndUntouchedContours();
        NearestUsesSegments();
        InputValidation();
        Console.WriteLine($"PASS {passed} contour editing checks.");
    }

    private static void ClosedContourOpensAndJoinsAtSeam()
    {
        var square = Path((0, 0), (0, 20), (20, 20), (20, 0), (0, 0));
        foreach (bool rectangular in new[] { false, true })
        {
            var cut = TemplateContourEditor.Erase(new[] { square }, 0, 10, 0, 10, 2, rectangular);
            Expect(cut.Count == 1, "one cut in closed square leaves one open contour");
            ExpectPoint(cut[0], 0, 0, 12, "open contour begins after removed arc");
            ExpectPoint(cut[0], cut[0].Rows.Length - 1, 0, 8, "open contour ends before removed arc");
            Near(Length(cut[0]), 76, "cut does not invent a closing edge");
            Expect(!ReferenceEquals(cut[0], square), "changed contour is a new instance");
        }

        var circle = Enumerable.Range(0, 361)
            .Select(i => (Row: 20 * Math.Sin(i * Math.PI / 180), Col: 20 * Math.Cos(i * Math.PI / 180))).ToArray();
        // Force an exact seam; HALCON's closed contours also repeat their initial point.
        circle[^1] = circle[0];
        var circularPath = Path(circle);
        var result = TemplateContourEditor.Erase(new[] { circularPath }, 20, 0, 20, 0, 3, false);
        Expect(result.Count == 1, "circle arc deletion joins survivors across seam");
        Expect(result[0].Columns[0] < 0 && result[0].Columns[^1] > 0, "circle retains original point order after seam join");
        Expect(result[0].Rows[0] != result[0].Rows[^1] || result[0].Columns[0] != result[0].Columns[^1], "circle becomes open");

        var seamCut = TemplateContourEditor.Erase(new[] { square }, 0, 0, 0, 0, 2, false);
        Expect(seamCut.Count == 1, "erasing closed seam leaves one path");
        Near(Length(seamCut[0]), 76, "seam cut removes both adjacent edges without bridging");
    }

    private static void SparseLinesSplitAtSubpixelIntersections()
    {
        var line = Path((0.25, -100), (0.25, 100));
        var cut = TemplateContourEditor.Erase(new[] { line }, 0.25, 0.5, 0.25, 0.5, 2.75, false);
        Expect(cut.Count == 2, "sparse crossing split despite no original vertex in brush");
        ExpectPoint(cut[0], 1, 0.25, -2.25, "left subpixel intersection");
        ExpectPoint(cut[1], 0, 0.25, 3.25, "right subpixel intersection");
        Near(Length(cut[0]) + Length(cut[1]), 194.5, "precise removed length");
        Expect(line.Columns[0] == -100 && line.Columns[1] == 100, "erase preserves original arrays");

        var diagonal = Path((-10, -10), (10, 10));
        var rectangleCut = TemplateContourEditor.Erase(new[] { diagonal }, 0, 0, 0, 0, 2, true);
        Expect(rectangleCut.Count == 2, "square brush clips sparse diagonal");
        ExpectPoint(rectangleCut[0], 1, -2, -2, "square corner intersection");
        ExpectPoint(rectangleCut[1], 0, 2, 2, "square opposite corner intersection");

        var tangent = Path((2, -20), (2, 20));
        var tangentCut = TemplateContourEditor.Erase(new[] { tangent }, 0, 0, 0, 0, 2, false);
        Expect(tangentCut.Count == 1 && ReferenceEquals(tangentCut[0], tangent), "tangential contact does not create artificial cuts");
    }

    private static void SweptBrushHasNoGaps()
    {
        var crossing = Path((-20, 0), (20, 0));
        foreach (bool rectangular in new[] { false, true })
        {
            var cut = TemplateContourEditor.Erase(new[] { crossing }, 0, -50, 0, 50, 2, rectangular);
            Expect(cut.Count == 2, "fast brush movement cuts middle of sparse segment");
            ExpectPoint(cut[0], 1, -2, 0, "swept entry");
            ExpectPoint(cut[1], 0, 2, 0, "swept exit");
        }

        var horizontal = Path((0, -50), (0, 50));
        var diagonalSweep = TemplateContourEditor.Erase(new[] { horizontal }, -10, -10, 10, 10, 2, true);
        Expect(diagonalSweep.Count == 2, "diagonally swept square creates convex hexagon");
        ExpectPoint(diagonalSweep[0], 1, 0, -4, "diagonal square sweep includes translated corners");
        ExpectPoint(diagonalSweep[1], 0, 0, 4, "diagonal square sweep exit");

        var capsule = TemplateContourEditor.Erase(new[] { horizontal }, -10, -10, 10, 10, 2, false);
        ExpectPoint(capsule[0], 1, 0, -2 * Math.Sqrt(2), "diagonal circular sweep strip");
        ExpectPoint(capsule[1], 0, 0, 2 * Math.Sqrt(2), "diagonal circular sweep strip exit");

        var capLine = Path((-10, 20), (30, 20));
        var cap = TemplateContourEditor.Erase(new[] { capLine }, 0, 0, 0, 20, 3, false);
        ExpectPoint(cap[0], 1, -3, 20, "round stroke end cap clips beyond segment");
        ExpectPoint(cap[1], 0, 3, 20, "round end cap exit");
    }

    private static void WholeRemovalAndUntouchedContours()
    {
        var shortLine = Path((0, -1), (0, 1));
        var far = Path((30, -20), (30, 20));
        foreach (bool rectangular in new[] { false, true })
        {
            var all = TemplateContourEditor.Erase(new[] { shortLine }, 0, 0, 0, 0, 3, rectangular);
            Expect(all.Count == 0, "whole contour removal");
            var mixed = TemplateContourEditor.Erase(new[] { shortLine, far }, 0, 0, 0, 0, 3, rectangular);
            Expect(mixed.Count == 1 && ReferenceEquals(mixed[0], far), "untouched contour identity and order retained");
            var empty = TemplateContourEditor.Erase(Array.Empty<TemplateContourPath>(), 0, 0, 0, 0, 3, rectangular);
            Expect(empty.Count == 0, "empty contour list remains empty");
        }
        var vertices = Path((0, -10), (0, -2), (0, 0), (0, 2), (0, 10));
        var split = TemplateContourEditor.Erase(new[] { vertices }, 0, 0, 0, 0, 2, false);
        Expect(split.Count == 2, "cut exactly at existing vertices yields two pieces");
        Near(Length(split[0]) + Length(split[1]), 16, "no duplicate short fragments at cut vertices");
    }

    private static void NearestUsesSegments()
    {
        var paths = new[] { Path((0, -1000), (0, 1000)), Path((4, -1000), (4, 1000)) };
        Expect(TemplateContourEditor.FindNearest(paths, 0.5, 0, 1) == 0, "nearest picks sparse segment center");
        Expect(TemplateContourEditor.FindNearest(paths, 3.5, 0, 1) == 1, "nearest segment selection");
        Expect(TemplateContourEditor.FindNearest(paths, 2, 0, 1) == -1, "miss outside tolerance");
        Expect(TemplateContourEditor.FindNearest(paths, 2, 0, 2) == 0, "equal distances choose first contour");
        Expect(TemplateContourEditor.FindNearest(paths, 0, 0, 0) == 0, "exact zero-tolerance hit");
        Expect(TemplateContourEditor.FindNearest(paths, 0, 1002, 1) == -1, "nearest distance clamps at endpoint");
        Expect(TemplateContourEditor.FindNearest(Array.Empty<TemplateContourPath>(), 0, 0, 10) == -1, "empty selection misses");
    }

    private static void InputValidation()
    {
        Throws(() => new TemplateContourPath(new[] { 1.0 }, new[] { 1.0 }), "reject single-point contour");
        Throws(() => new TemplateContourPath(new[] { 1.0, 2.0 }, new[] { 1.0 }), "reject mismatched lengths");
        Throws(() => Path((double.NaN, 0), (1, 1)), "reject invalid contour coordinates");
        var line = Path((0, 0), (1, 1));
        Throws(() => TemplateContourEditor.Erase(new[] { line }, 0, 0, 0, 0, 0, false), "reject nonpositive radius");
        Throws(() => TemplateContourEditor.Erase(new[] { line }, 0, double.PositiveInfinity, 0, 0, 1, false), "reject invalid brush point");
        Throws(() => TemplateContourEditor.FindNearest(new[] { line }, 0, 0, -1), "reject negative selection tolerance");
        double[] rows = { 0, 1 }, cols = { 0, 1 };
        var independent = new TemplateContourPath(rows, cols);
        rows[0] = 100;
        cols[0] = 100;
        ExpectPoint(independent, 0, 0, 0, "constructor owns coordinate arrays");
    }

    private static TemplateContourPath Path(params (double Row, double Col)[] points) =>
        new TemplateContourPath(points.Select(p => p.Row).ToArray(), points.Select(p => p.Col).ToArray());

    private static double Length(TemplateContourPath path)
    {
        double length = 0;
        for (int i = 1; i < path.Rows.Length; i++)
            length += Math.Sqrt(Math.Pow(path.Rows[i] - path.Rows[i - 1], 2) + Math.Pow(path.Columns[i] - path.Columns[i - 1], 2));
        return length;
    }

    private static void ExpectPoint(TemplateContourPath path, int index, double row, double col, string message)
    {
        Near(path.Rows[index], row, message + " row");
        Near(path.Columns[index], col, message + " column");
    }

    private static void Near(double actual, double expected, string message) =>
        Expect(Math.Abs(actual - expected) < 1e-7, $"{message}: expected {expected}, got {actual}");

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        passed++;
    }

    private static void Throws(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException) { passed++; return; }
        throw new InvalidOperationException(message);
    }
}
