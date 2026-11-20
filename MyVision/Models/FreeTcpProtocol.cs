using System;
using System.Globalization;

namespace MyVision.Models
{
    public enum FreeTcpCommand { Calibrate, Angle, Position }

    public readonly record struct FreeTcpRequest(FreeTcpCommand Command, double X = 0, double Y = 0)
    {
        public static bool TryParse(string line, out FreeTcpRequest request)
        {
            request = default;
            if (line == "R1") { request = new(FreeTcpCommand.Angle); return true; }
            if (line == "R2") { request = new(FreeTcpCommand.Position); return true; }
            string[] parts = (line ?? "").Split(',');
            if (parts.Length != 3 || parts[0] != "C") return false;
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.IsFinite(x) || !double.IsFinite(y)) return false;
            request = new(FreeTcpCommand.Calibrate, x, y);
            return true;
        }

        public static string Number(double value)
        {
            if (!double.IsFinite(value)) throw new InvalidOperationException("定位结果不是有限数值。");
            return (Math.Abs(value) < 0.00005 ? 0 : value).ToString("F4", CultureInfo.InvariantCulture);
        }
    }
}
