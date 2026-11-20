using HalconDotNet;
using Models.Structures;
using Prism.Mvvm;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace MyVision.Models.Structures
{
    public class CalibrationPoint : BindableBase
    {
        public int Index { get; set; }
        public double Row { get; set; }
        public double Column { get; set; }
        public double MachineX { get; set; }
        public double MachineY { get; set; }
        double error;
        public double Error { get => error; set => SetProperty(ref error, value); }
    }

    public class MultiPointCalibrationInfo : BindableBase
    {
        CameraInfo camera = new();
        public CameraInfo Camera { get => camera; set => SetProperty(ref camera, value ?? new CameraInfo()); }
        double maxError = 1;
        public double MaxError { get => maxError; set => SetProperty(ref maxError, value); }
        double angleCoefficient = 1;
        /// <summary>自由协议角度的输出系数，用于匹配机器人的旋转方向。</summary>
        public double AngleCoefficient { get => angleCoefficient; set => SetProperty(ref angleCoefficient, value); }
        double angleOffset;
        /// <summary>角度乘系数后追加的补偿，单位为度。</summary>
        public double AngleOffset { get => angleOffset; set => SetProperty(ref angleOffset, value); }
        public double[] Matrix { get; set; } = Array.Empty<double>();
        public ObservableCollection<CalibrationPoint> Points { get; set; } = new();
        public double RmsError { get; set; }
        public string CalibratedCameraSn { get; set; } = "";
        public string CalibratedCameraBrand { get; set; } = "";
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public string CalibratedModelPath { get; set; } = "";
        public long CalibratedModelWriteTicks { get; set; }
        public MatchChannel CalibratedChannel { get; set; }
        public DateTime? CompletedAt { get; set; }
        [JsonIgnore]
        public bool HasMatrix => Matrix?.Length == 6 && Matrix.All(double.IsFinite)
            && Math.Abs(Matrix[0] * Matrix[4] - Matrix[1] * Matrix[3]) > 1e-15;

        public bool IsValidFor(TemplateMatchingInfo template)
        {
            // Calibration maps camera image coordinates to machine coordinates; templates are interchangeable.
            return HasMatrix
                && string.Equals(Camera.SerialNumber, CalibratedCameraSn, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Camera.CameraType, CalibratedCameraBrand, StringComparison.OrdinalIgnoreCase);
        }

        public static long ModelWriteTicks(TemplateMatchingInfo template)
        {
            string path = TemplateMatchingInfo.ToFullPath(template.ModelPath);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
        }

        public (double X, double Y) Transform(double row, double column)
        {
            if (!HasMatrix) throw new InvalidOperationException("请先完成九点标定。");
            return (Matrix[0] * row + Matrix[1] * column + Matrix[2],
                Matrix[3] * row + Matrix[4] * column + Matrix[5]);
        }

        public static MultiPointCalibrationInfo Fit(CalibrationPoint[] points, double maxError)
        {
            if (points.Length != 9) throw new InvalidOperationException("需要九个有效标定点。");
            if (!double.IsFinite(maxError) || maxError <= 0) throw new InvalidOperationException("允许误差必须大于零。");
            double[] rows = points.Select(p => p.Row).ToArray(), cols = points.Select(p => p.Column).ToArray();
            double[] xs = points.Select(p => p.MachineX).ToArray(), ys = points.Select(p => p.MachineY).ToArray();
            CheckPlane(rows, cols);
            CheckPlane(xs, ys);
            using var row = new HTuple(rows);
            using var col = new HTuple(cols);
            using var x = new HTuple(xs);
            using var y = new HTuple(ys);
            HOperatorSet.VectorToHomMat2d(row, col, x, y, out HTuple matrix);
            using (matrix)
            {
                var result = new MultiPointCalibrationInfo { Matrix = matrix.DArr };
                if (!result.HasMatrix) throw new InvalidOperationException("标定矩阵无效，请检查九点分布。");
                foreach (var p in points)
                {
                    var mapped = result.Transform(p.Row, p.Column);
                    p.Error = Math.Sqrt(Math.Pow(mapped.X - p.MachineX, 2) + Math.Pow(mapped.Y - p.MachineY, 2));
                }
                if (points.Any(p => !double.IsFinite(p.Error) || p.Error > maxError))
                    throw new InvalidOperationException($"标定最大误差 {points.Max(p => p.Error):F4} 超过允许值 {maxError:F4}，请重新标定。");
                result.RmsError = Math.Sqrt(points.Average(p => p.Error * p.Error));
                return result;
            }
        }

        static void CheckPlane(double[] x, double[] y)
        {
            if (x.Any(v => !double.IsFinite(v)) || y.Any(v => !double.IsFinite(v)))
                throw new InvalidOperationException("标定坐标必须为有限数值。");
            double mx = x.Average(), my = y.Average();
            double xx = x.Sum(v => (v - mx) * (v - mx));
            double yy = y.Sum(v => (v - my) * (v - my));
            double xy = x.Zip(y, (a, b) => (a - mx) * (b - my)).Sum();
            if (xx <= 1e-12 || yy <= 1e-12 || xx * yy - xy * xy <= xx * yy * 1e-8)
                throw new InvalidOperationException("标定点重复或接近共线，请按九宫格分布。");
        }
    }
}
