using System.IO;
using System.Security.Cryptography;
using OnnxLibary.GoldWire;
using OpenCvSharp;

static class SegmentationChecks
{
    public static void Run()
    {
        using var image = new Mat(49, 69, MatType.CV_8UC3);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                // An asymmetric BGR pattern exercises channel order and 8-bit resampling.
                image.Set(y, x, new Vec3b(
                    (byte)((x * 71 + y * 59 + x * y * 5 + 9) % 256),
                    (byte)((x * 67 + y * 17 + x * y * 3 + 111) % 256),
                    (byte)((x * 11 + y * 29 + x * y * 7 + 33) % 256)));
            }
        }
        CheckFixture(image, "Downsample",
            "081FDEB5967B0D9C3EA45BEC515162F527D8E602AB0000430D3C0CECFEB658FE",
            "C42E446C28CC5652F563CC80BC507275F242673314CD93BFDF7BECA7ACA9E5B9");
        CheckFixture(image, "Upsample",
            "84A16309C8FB86B1A56E25A5A20AE16481C4C99B363498B1D2A2B3B0C76BFF38",
            "AD788A49452F16F3BEE5DA96AA5AE17CC303EDB454134483CC1D41AAE0F123B5");
    }

    private static void CheckFixture(Mat image, string name, string defaultDigest, string boundaryDigest)
    {
        string model = Path.Combine(AppContext.BaseDirectory, "SegmentationFixtures", name, "tile.onnx");
        using var models = new GoldWireModels(model, null);
        // The fixtures score spatially biased RGB values as 0.1f or 0.9f. Reference masks
        // use Python/Pillow RGB BILINEAR and ORT on padded tiles, float32 sums, and a
        // float64 mean. The second threshold distinguishes an early float32 division.
        CheckMask(image, models, 0.5, defaultDigest, name);
        CheckMask(image, models, 0.36666668, boundaryDigest, name);
    }

    private static void CheckMask(Mat image, GoldWireModels models, double cutoff, string expected, string name)
    {
        using var mask = models.Segment(image, cutoff);
        if (mask.Size() != image.Size() || mask.Type() != MatType.CV_8UC1 || !mask.GetArray(out byte[] pixels))
            throw new InvalidOperationException($"Invalid segmentation mask shape for {name}.");
        string digest = Convert.ToHexString(SHA256.HashData(pixels));
        if (digest != expected)
            throw new InvalidOperationException($"{name} stitched mask mismatch at {cutoff}: expected {expected}, got {digest}.");
    }
}
