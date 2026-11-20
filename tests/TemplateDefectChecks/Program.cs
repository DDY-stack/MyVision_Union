using HalconDotNet;
using Models.Structures;
using static TestImages;

internal static class Program
{
    private static int scenarios;
    private static int assertions;

    private static void Main()
    {
        foreach (string polarity in new[] { "light", "dark" })
        {
            Run(polarity + ": complete/missing/extra", () => CheckBasic(polarity));
            Run(polarity + ": additive lighting changes", () => CheckLighting(polarity));
            Run(polarity + ": other characters outside local ROI", () => CheckNeighbours(polarity));
            Run(polarity + ": automatic completion of wide strokes", () => CheckWideStrokes(polarity));
            Run(polarity + ": complete and majority loss with automatic completion", () => CheckLargeLoss(polarity));
            Run(polarity + ": connected defect area thresholds", () => CheckAreaFilters(polarity));
            Run(polarity + ": edge tolerance", () => CheckEdgeTolerance(polarity));
            Run(polarity + ": reduced input domain and unchanged inputs", () => CheckReducedDomain(polarity));
        }
        Console.WriteLine($"PASS {scenarios} scenarios, {assertions} assertions.");
        IntegrationChecks.Run();
    }

    private static void CheckBasic(string polarity)
    {
        using HObject template = Glyph();
        using HObject image = Image(template, polarity);
        using HObject before = CopyImage(image);
        using HObject templateBefore = CopyRegion(template);
        foreach (bool autoPatch in new[] { false, true })
        {
            using HObject actual = Extract(image, template, polarity, autoPatch);
            Require(EqualRegions(template, actual), "complete glyph extracted pixel-exactly");
            RequireSingle(actual, "actual glyph");
            Inspect(image, template, polarity, autoPatch, 0, 1, 1, out HObject missing, out HObject extra);
            using (missing) using (extra)
                Require(Area(missing) == 0 && Area(extra) == 0, "complete glyph has no defects");

            using HObject gap = Rectangle(68, 70, 72, 74);
            using HObject damaged = Paint(image, gap, Background(polarity));
            Inspect(damaged, template, polarity, autoPatch, 0, 1, 1, out missing, out extra);
            using (missing) using (extra)
            {
                Require(EqualRegions(gap, missing), "missing stroke is exactly 25 pixels");
                Require(Area(extra) == 0, "missing stroke does not create Extra");
            }

            using HObject dirt = Rectangle(90, 90, 94, 94);
            using HObject enlarged = Paint(image, dirt, Ink(polarity));
            Inspect(enlarged, template, polarity, autoPatch, 0, 1, 1, out missing, out extra);
            using (missing) using (extra)
            {
                Require(Area(missing) == 0, "extra stroke does not create Missing");
                Require(EqualRegions(dirt, extra), "extra stroke is exactly 25 pixels");
            }
        }
        Require(EqualImages(before, image), "source pixels and domain unchanged");
        Require(EqualRegions(templateBefore, template), "source template unchanged");
    }

    private static void CheckLighting(string polarity)
    {
        using HObject template = Glyph();
        using HObject image = Image(template, polarity);
        using HObject gap = Rectangle(68, 70, 72, 74);
        using HObject dirt = Rectangle(90, 90, 94, 94);
        using HObject damaged = Paint(image, gap, Background(polarity));
        using HObject both = Paint(damaged, dirt, Ink(polarity));
        // These changes do not clip byte intensities; expected regions remain identical.
        foreach (int shift in polarity == "light" ? new[] { -20, 40 } : new[] { -30, 20 })
        foreach (bool autoPatch in new[] { false, true })
        {
            HOperatorSet.ScaleImage(both, out HObject changed, 1, shift);
            using (changed)
            {
                Inspect(changed, template, polarity, autoPatch, 0, 1, 1, out HObject missing, out HObject extra);
                using (missing) using (extra)
                {
                    Require(EqualRegions(gap, missing), $"Missing preserved after brightness shift {shift}");
                    Require(EqualRegions(dirt, extra), $"Extra preserved after brightness shift {shift}");
                }
            }
        }
    }

    private static void CheckNeighbours(string polarity)
    {
        using HObject template = Glyph();
        using HObject image = Image(template, polarity);
        using HObject near = Rectangle(60, 129, 100, 133);
        using HObject far = Rectangle(60, 190, 100, 194);
        using HObject oneNeighbour = Paint(image, near, Ink(polarity));
        using HObject neighbours = Paint(oneNeighbour, far, Ink(polarity));
        using HObject actual = Extract(neighbours, template, polarity, true);
        Require(EqualRegions(template, actual), "near and far characters excluded from extraction");
        Inspect(neighbours, template, polarity, true, 0, 1, 1, out HObject missing, out HObject extra);
        using (missing) using (extra)
            Require(Area(missing) == 0 && Area(extra) == 0, "neighbouring characters do not cause Extra");
    }

    private static void CheckWideStrokes(string polarity)
    {
        using HObject template = Rectangle(60, 60, 140, 140);
        using HObject image = Image(template, polarity);
        using HObject dynamicOnly = Extract(image, template, polarity, false, meanSize: 15);
        Require(!HasPixel(dynamicOnly, 100, 100), "local mean alone cannot select uniform wide-stroke center");
        Require(Area(dynamicOnly) > 0, "local mean selects wide-stroke edge samples");
        using HObject completed = Extract(image, template, polarity, true, meanSize: 15);
        Require(EqualRegions(template, completed), "automatic completion restores wide-stroke center without background");
        TemplateDefectInspection.Inspect(image, template, polarity, 15, 8, 10, true, 0.6,
            0, 1, 1, out HObject missing, out HObject extra);
        using (missing) using (extra)
            Require(Area(missing) == 0 && Area(extra) == 0, "completed wide stroke has no defects");
    }

    private static void CheckLargeLoss(string polarity)
    {
        using HObject template = Glyph();
        using HObject blank = Blank(Background(polarity));
        using HObject actual = Extract(blank, template, polarity, true);
        Require(Area(actual) == 0, "complete loss does not supplement plain background as product");
        RequireSingle(actual, "empty actual region");
        Inspect(blank, template, polarity, true, 0, 1, 1, out HObject missing, out HObject extra);
        using (missing) using (extra)
        {
            Require(EqualRegions(template, missing), "complete loss reports entire template Missing");
            Require(Area(extra) == 0, "complete loss has no artificial Extra");
        }
        using HObject remaining = Rectangle(60, 70, 69, 74);
        using HObject mostMissing = Difference(template, remaining);
        using HObject partial = Image(remaining, polarity);
        using HObject partialActual = Extract(partial, template, polarity, true);
        Require(EqualRegions(remaining, partialActual), "minority surviving stroke controls automatic completion");
        Inspect(partial, template, polarity, true, 0, 1, 1, out missing, out extra);
        using (missing) using (extra)
        {
            Require(EqualRegions(mostMissing, missing), "majority loss is not hidden by background histogram mode");
            Require(Area(extra) == 0, "majority loss has no artificial Extra");
        }
    }

    private static void CheckAreaFilters(string polarity)
    {
        using HObject template = Glyph();
        using HObject image = Image(template, polarity);
        using HObject smallMissing1 = Rectangle(65, 70, 67, 72);
        using HObject smallMissing2 = Rectangle(90, 70, 92, 72);
        using HObject smallMissing = Union(smallMissing1, smallMissing2);
        using HObject smallExtra1 = Rectangle(65, 90, 67, 92);
        using HObject smallExtra2 = Rectangle(91, 90, 93, 92);
        using HObject smallExtra = Union(smallExtra1, smallExtra2);
        using HObject damaged = Paint(image, smallMissing, Background(polarity));
        using HObject smallDefects = Paint(damaged, smallExtra, Ink(polarity));
        Inspect(smallDefects, template, polarity, true, 0, 10, 10, out HObject missing, out HObject extra);
        using (missing) using (extra)
            Require(Area(missing) == 0 && Area(extra) == 0,
                "two independent 9-pixel defects are both filtered although their sum exceeds 10");

        using HObject largeMissing = Rectangle(65, 110, 68, 113);
        using HObject largeExtra = Rectangle(70, 90, 73, 93);
        using HObject moreMissing = Paint(smallDefects, largeMissing, Background(polarity));
        using HObject mixed = Paint(moreMissing, largeExtra, Ink(polarity));
        Inspect(mixed, template, polarity, true, 0, 10, 10, out missing, out extra);
        using (missing) using (extra)
        {
            Require(EqualRegions(largeMissing, missing), "only 16-pixel Missing component survives 10-pixel threshold");
            Require(EqualRegions(largeExtra, extra), "only 16-pixel Extra component survives 10-pixel threshold");
        }
        Inspect(mixed, template, polarity, true, 0, 16, 16, out missing, out extra);
        using (missing) using (extra)
            Require(Area(missing) == 16 && Area(extra) == 16, "components equal to area threshold are retained");
    }

    private static void CheckEdgeTolerance(string polarity)
    {
        using HObject template = Rectangle(60, 60, 99, 99);
        using HObject image = Image(template, polarity);
        using HObject shallowGap = Rectangle(70, 60, 79, 61);
        using HObject shallowExtra = Rectangle(80, 100, 89, 101);
        using HObject notched = Paint(image, shallowGap, Background(polarity));
        using HObject shallow = Paint(notched, shallowExtra, Ink(polarity));
        Inspect(shallow, template, polarity, true, 0, 1, 1, out HObject missing, out HObject extra);
        using (missing) using (extra)
            Require(EqualRegions(shallowGap, missing) && EqualRegions(shallowExtra, extra),
                "zero edge tolerance reports both 2-pixel-wide boundary changes");
        Inspect(shallow, template, polarity, true, 3, 1, 1, out missing, out extra);
        using (missing) using (extra)
            Require(Area(missing) == 0 && Area(extra) == 0, "3-pixel tolerance ignores shallow boundary changes");

        using HObject deepGap = Rectangle(70, 60, 79, 65);
        using HObject deepExtra = Rectangle(80, 100, 89, 105);
        using HObject deepNotched = Paint(image, deepGap, Background(polarity));
        using HObject deep = Paint(deepNotched, deepExtra, Ink(polarity));
        Inspect(deep, template, polarity, true, 3, 1, 1, out missing, out extra);
        using (missing) using (extra)
        {
            Require(HasPixel(missing, 75, 65) && !HasPixel(missing, 75, 61),
                "deep gap retains interior Missing while ignoring boundary band");
            Require(HasPixel(extra, 85, 105) && !HasPixel(extra, 85, 101),
                "deep protrusion retains exterior Extra while ignoring boundary band");
        }
    }

    private static void CheckReducedDomain(string polarity)
    {
        using HObject template = Glyph();
        using HObject image = Image(template, polarity);
        using HObject domainOuter = Rectangle(20, 20, 120, 110);
        using HObject domainHole = Rectangle(78, 88, 80, 92);
        using HObject domain = Difference(domainOuter, domainHole);
        HOperatorSet.ReduceDomain(image, domain, out HObject reduced);
        using (reduced)
        using (HObject before = CopyImage(reduced))
        using (HObject templateBefore = CopyRegion(template))
        using (HObject expected = Intersection(template, domain))
        using (HObject expectedMissing = Difference(template, domain))
        {
            using HObject actual = Extract(reduced, template, polarity, true);
            Require(EqualRegions(expected, actual), "actual region is restricted to irregular input domain");
            Inspect(reduced, template, polarity, true, 0, 1, 1, out HObject missing, out HObject extra);
            using (missing) using (extra)
            {
                Require(EqualRegions(expectedMissing, missing), "template outside observable domain keeps existing Missing semantics");
                Require(Area(extra) == 0, "reduced domain creates no Extra");
            }
            Require(EqualImages(before, reduced), "reduced source pixels and domain unchanged after results disposed");
            Require(EqualRegions(templateBefore, template), "template still usable after results disposed");
        }

        using HObject away = Rectangle(160, 160, 180, 180);
        HOperatorSet.ReduceDomain(image, away, out HObject noOverlap);
        using (noOverlap)
        using (HObject actual = Extract(noOverlap, template, polarity, true))
        {
            Require(Area(actual) == 0, "non-overlapping input domain produces empty actual region");
            RequireSingle(actual, "non-overlapping actual region");
        }
    }

    private static HObject Extract(HObject image, HObject template, string polarity, bool autoPatch, int meanSize = 21)
        => TemplateDefectInspection.ExtractActualRegion(image, template, polarity, meanSize, 8, 10, autoPatch, 0.6);

    private static void Inspect(HObject image, HObject template, string polarity, bool autoPatch,
        double edge, double minMissing, double minExtra, out HObject missing, out HObject extra)
        => TemplateDefectInspection.Inspect(image, template, polarity, 21, 8, 10, autoPatch, 0.6,
            edge, minMissing, minExtra, out missing, out extra);

    private static void RequireSingle(HObject region, string name)
    {
        HOperatorSet.CountObj(region, out HTuple count);
        using (count)
            Require(count.I == 1, name + " returns one region object");
    }

    private static void Run(string name, Action check)
    {
        check();
        scenarios++;
        Console.WriteLine("PASS " + name);
    }

    private static void Require(bool condition, string message)
    {
        assertions++;
        if (!condition) throw new InvalidOperationException("FAIL " + message);
    }
}
