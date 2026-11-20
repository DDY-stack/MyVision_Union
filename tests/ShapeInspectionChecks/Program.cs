using HalconDotNet;
using MyVision.Models.Structures;
using System.Text.Json;

int passed = 0;
using HObject plain = Make(false);
using HObject frame = Make(true);
using (HObject thick = Make(true, 8))
{
    Check("legacy reports thickness", frame, thick, true, false);
    Check("new accepts thicker frame", frame, thick, false, true);
    using HObject sensitiveResult = ShapeTemplateInspection.Run(frame, thick, 2, 5, 20, 1, new());
    HOperatorSet.CountObj(sensitiveResult, out HTuple sensitiveCount);
    if (sensitiveCount.I != 0) throw new Exception("Frame halo at gray difference 5");
    Console.WriteLine("PASS no frame halo at gray difference 5"); passed++;
}
using (HObject thin = Make(true, -8)) Check("new accepts thinner frame", frame, thin, false, true);
using (HObject bump = Paint(frame, 120, 55, 159, 89, 0))
{
    Check("black protrusion", frame, bump, true, true);
    Check("dark polarity sees protrusion", frame, bump, true, true, 0);
    Check("bright polarity ignores protrusion", frame, bump, false, true, 1);
}
using (HObject notch = Paint(frame, 120, 35, 159, 65, 100))
{
    Check("black notch", frame, notch, true, true);
    Check("bright polarity sees notch", frame, notch, true, true, 1);
    Check("dark polarity ignores notch", frame, notch, false, true, 0);
}
using (HObject dirt = Paint(frame, 140, 140, 160, 160, 0)) Check("internal foreign object", frame, dirt, true, true);
using (HObject dirt = Paint(plain, 140, 140, 160, 160, 10))
{
    foreach (int polarity in new[] { 0, 1, 2 })
    foreach (int gray in new[] { 10, 150 })
    foreach (int radius in new[] { 0, 2 })
    {
        using HObject oldResult = ShapeTemplateInspection.Run(plain, dirt, polarity, gray, 30, radius);
        using HObject newResult = ShapeTemplateInspection.Run(plain, dirt, polarity, gray, 30, radius, new());
        HOperatorSet.CountObj(oldResult, out HTuple oldCount);
        HOperatorSet.CountObj(newResult, out HTuple newCount);
        if (oldCount.I != newCount.I) throw new Exception("Legacy parity: different count");
        if (oldCount.I > 0)
        {
            HOperatorSet.Union1(oldResult, out HObject a);
            HOperatorSet.Union1(newResult, out HObject b);
            using (a) using (b)
            {
                HOperatorSet.SymmDifference(a, b, out HObject difference);
                using (difference)
                {
                    HOperatorSet.AreaCenter(difference, out HTuple area, out _, out _);
                    if (area.TupleSum().D != 0) throw new Exception("Legacy parity: different pixels");
                }
            }
        }
        passed++;
    }
}
var settings = JsonSerializer.Deserialize<ShapeInspectionSettings>("{\"BlackThreshold\":55,\"BlackFrameTolerance\":9,\"DetectShape\":false,\"ForeignWidth\":99}");
if (settings.BlackThreshold != 55 || settings.BlackFrameTolerance != 9) throw new Exception("Config compatibility");
passed++;
Console.WriteLine($"PASS {passed} checks, including 12 pixel-exact legacy parity cases and old configuration compatibility.");
CacheChecks.RunSynthetic();
if (args.Length >= 4) PairChecks.Run(args[0], args[1], args[2], args[3]);

void Check(string name, HObject template, HObject image, bool ng, bool useNew, int polarity = 2)
{
    using HObject result = ShapeTemplateInspection.Run(template, image, polarity, 22, 20, 1, useNew ? new() : null);
    HOperatorSet.CountObj(result, out HTuple count);
    if ((count.I > 0) != ng) throw new Exception($"FAIL {name}: {count.I}");
    Console.WriteLine("PASS " + name); passed++;
}
static HObject Make(bool frame, int change = 0)
{
    HOperatorSet.GenImageConst(out HObject zero, "byte", 300, 300);
    using (zero)
    {
        HOperatorSet.ScaleImage(zero, out HObject background, 1, 210);
        using (background)
        {
            if (!frame) return Paint(background, 60, 60, 239, 239, 100);
            using HObject outer = Paint(background, 30, 30, 269, 269, 0);
            return Paint(outer, 60 + change, 60 + change, 239 - change, 239 - change, 100);
        }
    }
}
static HObject Paint(HObject source, int r1, int c1, int r2, int c2, int gray)
{
    HOperatorSet.GenRectangle1(out HObject region, r1, c1, r2, c2);
    using (region)
    {
        HOperatorSet.PaintRegion(region, source, out HObject result, gray, "fill");
        return result;
    }
}
