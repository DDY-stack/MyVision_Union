using HalconDotNet;

internal static class TestImages
{
    internal static HObject Rectangle(int row1, int col1, int row2, int col2)
    {
        HOperatorSet.GenRectangle1(out HObject result, row1, col1, row2, col2);
        return result;
    }

    // A narrow H glyph provides both stroke pixels and holes inside its convex hull.
    internal static HObject Glyph()
    {
        using HObject left = Rectangle(60, 70, 100, 74);
        using HObject right = Rectangle(60, 110, 100, 114);
        using HObject middle = Rectangle(78, 70, 82, 114);
        using HObject sides = Union(left, right);
        return Union(sides, middle);
    }

    internal static HObject Union(HObject a, HObject b)
    {
        HOperatorSet.Union2(a, b, out HObject result);
        return result;
    }

    internal static HObject Difference(HObject a, HObject b)
    {
        HOperatorSet.Difference(a, b, out HObject result);
        return result;
    }

    internal static HObject Intersection(HObject a, HObject b)
    {
        HOperatorSet.Intersection(a, b, out HObject result);
        return result;
    }

    internal static int Ink(string polarity) => polarity == "light" ? 180 : 50;
    internal static int Background(string polarity) => polarity == "light" ? 50 : 210;

    internal static HObject Image(HObject shape, string polarity)
    {
        using HObject background = Blank(Background(polarity));
        return Paint(background, shape, Ink(polarity));
    }

    internal static HObject Blank(int gray)
    {
        HOperatorSet.GenImageConst(out HObject zero, "byte", 240, 240);
        using (zero)
        {
            HOperatorSet.ScaleImage(zero, out HObject result, 1, gray);
            return result;
        }
    }

    internal static HObject Paint(HObject image, HObject shape, int gray)
    {
        HOperatorSet.PaintRegion(shape, image, out HObject result, gray, "fill");
        return result;
    }

    internal static HObject CopyImage(HObject image)
    {
        HOperatorSet.CopyImage(image, out HObject copy);
        return copy;
    }

    internal static HObject CopyRegion(HObject region)
    {
        HOperatorSet.CopyObj(region, out HObject copy, 1, -1);
        return copy;
    }

    internal static double Area(HObject region)
    {
        HOperatorSet.CountObj(region, out HTuple count);
        using (count)
        {
            if (count.I == 0) return 0;
            HOperatorSet.AreaCenter(region, out HTuple areas, out HTuple rows, out HTuple cols);
            using (areas) using (rows) using (cols)
            using (HTuple total = areas.TupleSum())
                return areas.Length == 0 ? 0 : total.D;
        }
    }

    internal static bool EqualRegions(HObject expected, HObject actual)
    {
        if (!actual.IsInitialized()) return false;
        // Both the empty-object tuple and the empty region represent zero defect pixels.
        if (Area(expected) == 0 || Area(actual) == 0) return Area(expected) == Area(actual);
        HOperatorSet.SymmDifference(expected, actual, out HObject difference);
        using (difference)
            return Area(difference) == 0;
    }

    internal static bool EqualImages(HObject expected, HObject actual)
    {
        if (!actual.IsInitialized()) return false;
        HOperatorSet.GetDomain(expected, out HObject expectedDomain);
        HOperatorSet.GetDomain(actual, out HObject actualDomain);
        using (expectedDomain) using (actualDomain)
        {
            if (!EqualRegions(expectedDomain, actualDomain)) return false;
            HOperatorSet.AbsDiffImage(expected, actual, out HObject difference, 1);
            using (difference)
            {
                HOperatorSet.MinMaxGray(expectedDomain, difference, 0,
                    out HTuple minimum, out HTuple maximum, out HTuple range);
                using (minimum) using (maximum) using (range)
                    return maximum.D == 0;
            }
        }
    }

    internal static bool HasPixel(HObject region, int row, int col)
    {
        using HObject point = Rectangle(row, col, row, col);
        using HObject overlap = Intersection(region, point);
        return Area(overlap) == 1;
    }
}
