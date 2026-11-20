using GxIAPINET;
using HalconDotNet;
using System;

namespace MyVision.Models.Camera
{
    static class DahengImageConverter
    {
        public static HObject ToHObject(IBaseData frame)
        {
            if (frame == null || frame.GetStatus() != GX_FRAME_STATUS_LIST.GX_FRAME_STATUS_SUCCESS)
                return null;
            int width = checked((int)frame.GetWidth());
            int height = checked((int)frame.GetHeight());
            if (width <= 0 || height <= 0)
                return null;

            string format = frame.GetPixelFormat().ToString();
            var bits = GetValidBits(format);
            HObject raw;
            if (format.StartsWith("GX_PIXEL_FORMAT_MONO", StringComparison.Ordinal))
            {
                IntPtr buffer = frame.GetPixelFormat() == GX_PIXEL_FORMAT_ENTRY.GX_PIXEL_FORMAT_MONO8
                    ? frame.GetBuffer() : frame.ConvertToRaw8(bits);
                HOperatorSet.GenImage1Extern(out raw, "byte", width, height, buffer, IntPtr.Zero);
            }
            else
            {
                IntPtr buffer = frame.ConvertToRGB24(bits, GX_BAYER_CONVERT_TYPE_LIST.GX_RAW2RGB_NEIGHBOUR, false);
                // Galaxy ConvertToRGB24(false) returns RGB order; false means no vertical flip.
                HOperatorSet.GenImageInterleaved(out raw, buffer, "rgb", width, height,
                    -1, "byte", 0, 0, 0, 0, -1, 0);
            }
            using (raw)
            {
                // SDK buffers are released/reused immediately after polling or the callback returns.
                HOperatorSet.CopyImage(raw, out HObject image);
                return image;
            }
        }

        static GX_VALID_BIT_LIST GetValidBits(string format)
        {
            if (format.Contains("10")) return GX_VALID_BIT_LIST.GX_BIT_2_9;
            if (format.Contains("12")) return GX_VALID_BIT_LIST.GX_BIT_4_11;
            if (format.Contains("14")) return GX_VALID_BIT_LIST.GX_BIT_6_13;
            if (format.Contains("16")) return GX_VALID_BIT_LIST.GX_BIT_8_15;
            return GX_VALID_BIT_LIST.GX_BIT_0_7;
        }
    }
}
