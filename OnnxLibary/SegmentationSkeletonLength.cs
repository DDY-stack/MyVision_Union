using OpenCvSharp;
using OpenCvSharp.XImgProc;

namespace OnnxLibary
{
    /// <summary>分割骨架各连通部分的主路径长度之和，水平/垂直步长为1，对角步长为√2。</summary>
    public static class SegmentationSkeletonLength
    {
        public static double MeasurePixels(Mat? mask)
        {
            if (mask == null || mask.Empty()) return 0;
            if (mask.Channels() != 1)
                throw new ArgumentException("分割骨架测量需要单通道掩膜。", nameof(mask));
            using var binary = new Mat();
            using var padded = new Mat();
            using var skeleton = new Mat();
            Cv2.Compare(mask, 0, binary, CmpType.GT);
            // 掩膜贴着检测框边缘时也须完整细化，不能让细化算子保留整条边界。
            Cv2.CopyMakeBorder(binary, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
            CvXImgProc.Thinning(padded, skeleton, ThinningTypes.GUOHALL);
            return MeasureSkeletonPixels(skeleton);
        }

        public static double MeasureSkeletonPixels(Mat skeleton)
        {
            if (skeleton.Empty()) return 0;
            if (skeleton.Type() != MatType.CV_8UC1)
                throw new ArgumentException("骨架必须是单通道字节图像。", nameof(skeleton));
            var points = new HashSet<Point>();
            for (int y = 0; y < skeleton.Rows; y++)
                for (int x = 0; x < skeleton.Cols; x++)
                    if (skeleton.At<byte>(y, x) != 0) points.Add(new Point(x, y));

            var visited = new HashSet<Point>();
            double length = 0;
            foreach (Point seed in points)
            {
                if (visited.Contains(seed)) continue;
                var first = Farthest(seed, points);
                visited.UnionWith(first.Distances.Keys);
                length += Farthest(first.Point, points).Distance;
            }
            return length;
        }

        // 沿用参考项目的两次最远点搜索，以带权最短路计算对角步长，避免普通队列的遍历顺序影响长度。
        static (Point Point, double Distance, Dictionary<Point, double> Distances) Farthest(Point seed, HashSet<Point> points)
        {
            var distances = new Dictionary<Point, double> { [seed] = 0 };
            var queue = new PriorityQueue<Point, double>();
            queue.Enqueue(seed, 0);
            Point farthest = seed;
            double maximum = 0;
            while (queue.TryDequeue(out Point current, out double distance))
            {
                if (distance > distances[current]) continue;
                if (distance > maximum) { maximum = distance; farthest = current; }
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    var neighbor = new Point(current.X + dx, current.Y + dy);
                    if (!points.Contains(neighbor)) continue;
                    double next = distance + (dx != 0 && dy != 0 ? Math.Sqrt(2) : 1);
                    if (distances.TryGetValue(neighbor, out double previous) && previous <= next) continue;
                    distances[neighbor] = next;
                    queue.Enqueue(neighbor, next);
                }
            }
            return (farthest, maximum, distances);
        }
    }
}
