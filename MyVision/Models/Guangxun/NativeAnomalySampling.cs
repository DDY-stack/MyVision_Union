using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HalconDotNet;

namespace MyVision.Models.Guangxun;

/// <summary>Tensor resampling used by torchvision's bilinear antialias input and anomalib's calibrated score map.</summary>
internal sealed class NativeAnomalySampling
{
    readonly record struct Filter(int First, float[] Weights);
    readonly Filter[] xAxis, yAxis;
    readonly int sw, sh;

    internal NativeAnomalySampling(int width, int height, int outWidth, int outHeight)
    {
        sw = width; sh = height;
        xAxis = Filters(width,outWidth);
        yAxis = Filters(height,outHeight);
    }

    static Filter[] Filters(int source, int target)
    {
        var axis = new Filter[target];
        double scale = (double)source / target, radius = Math.Max(scale,1);
        for (int i = 0; i < target; i++)
        {
            double origin = (i + .5) * scale - .5;
            int first = Math.Max(0,(int)Math.Ceiling(origin-radius));
            int last = Math.Min(source-1,(int)Math.Floor(origin+radius));
            var weights = new float[last-first+1];
            double sum = 0;
            for (int j = first; j <= last; j++)
            {
                weights[j-first] = (float)Math.Max(0,1-Math.Abs(j-origin)/radius);
                sum += weights[j-first];
            }
            for (int j = 0; j < weights.Length; j++) weights[j] /= (float)sum;
            axis[i] = new Filter(first,weights);
        }
        return axis;
    }

    internal float[] ResizeBytePlane(byte[] input)
    {
        int w = xAxis.Length, h = yAxis.Length;
        var intermediate = new float[checked(sh*w)];
        var output = new float[checked(h*w)];
        Parallel.For(0,sh,y =>
        {
            for (int x = 0; x < w; x++)
            {
                var f = xAxis[x];
                float sum = 0;
                for (int k = 0; k < f.Weights.Length; k++) sum += (input[y*sw+f.First+k] * (1/255f)) * f.Weights[k];
                intermediate[y*w+x] = sum;
            }
        });
        Parallel.For(0,h,y =>
        {
            var f = yAxis[y];
            for (int x = 0; x < w; x++)
            {
                float sum = 0;
                for (int k = 0; k < f.Weights.Length; k++) sum += intermediate[(f.First+k)*w+x]*f.Weights[k];
                output[y*w+x] = sum;
            }
        });
        return output;
    }

    static int Reflect(int n, int size)
    {
        int period = 2*(size-1);
        n %= period;
        if (n < 0) n += period;
        return Math.Min(n,period-n);
    }

    internal static unsafe HObject FieldMap(float[] heat, NativeAnomalyRecipe recipe, NativeAnomalyLegacy legacy,
                                            out double maximum)
    {
        int w = recipe.Width, h = recipe.Height, gw = recipe.GridWidth, gh = recipe.GridHeight;
        var data = new float[checked(w*h)];
        Parallel.For(0,h,y =>
        {
            float sy = Math.Clamp((y+.5f)*gh/h-.5f, 0, gh-1);
            int ya = (int)sy, yb = Math.Min(ya+1,gh-1);
            float fy=sy-ya;
            for (int x=0; x<w; x++)
            {
                float sx=Math.Clamp((x+.5f)*gw/w-.5f,0,gw-1);
                int xa=(int)sx, xb=Math.Min(xa+1,gw-1);
                float fx=sx-xa;
                data[y*w+x] = (heat[ya*gw+xa]*(1-fx)+heat[ya*gw+xb]*fx)*(1-fy) +
                              (heat[yb*gw+xa]*(1-fx)+heat[yb*gw+xb]*fx)*fy;
            }
        });
        // anomalib GaussianBlur2d(sigma=4): radius 16 and reflect padding.
        var kernel = Enumerable.Range(-16,33).Select(i => Math.Exp(-i*i/32.0)).ToArray();
        double divisor = kernel.Sum();
        for (int i=0; i<kernel.Length; i++) kernel[i] /= divisor;
        var scratch = new float[data.Length];
        Parallel.For(0,h,y =>
        {
            for (int x=0; x<w; x++)
            {
                double sum=0;
                for(int k=-16;k<=16;k++) sum+=data[y*w+Reflect(x+k,w)]*kernel[k+16];
                scratch[y*w+x]=(float)sum;
            }
        });
        Parallel.For(0,h,y =>
        {
            for (int x=0; x<w; x++)
            {
                double sum=0;
                for (int k=-16;k<=16;k++) sum+=scratch[Reflect(y+k,h)*w+x]*kernel[k+16];
                data[y*w+x]=(float)sum;
            }
        });
        maximum=data.Max();
        if (recipe.Kind=="padim") legacy.NormalizePixels(data);
        if (Array.Exists(data,v=>!float.IsFinite(v))) throw new InvalidDataException("现场模型的异常热力图含无效数值。");
        fixed(float* p=data)
        {
            HOperatorSet.GenImage1(out var map,"real",w,h,(IntPtr)p);
            return map;
        }
    }
}
