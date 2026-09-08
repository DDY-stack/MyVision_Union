using HalconDotNet;
using HslCommunication.Profinet.OpenProtocol;
using OnnxLibary;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Media.Media3D;

namespace MyVision.Models.Personalized
{
    public class CYsteel:BindableBase
    {
        private bool isCY = false;
        /// <summary>
        /// 是否长盈钢片
        /// </summary>
        public bool IsCY
        {
            get { return isCY; }
            set { SetProperty(ref isCY, value); }
        }

        private List<int> pointNums = new List<int>();
        public List<int> PointNums
        {
            get { return pointNums; }
            set { SetProperty(ref pointNums, value); }
        }

        private List<int> pointAreas = new List<int>();
        public List<int> PointAreas
        {
            get { return pointAreas; }
            set { SetProperty(ref pointAreas, value); }
        }

        private int okIndex = 0;
        public int OKIndex
        {
            get { return okIndex; }
            set { SetProperty(ref okIndex, value); }
        }

        private int blueIndex = 1;
        public int BlueIndex
        {
            get { return blueIndex; }
            set { SetProperty(ref blueIndex, value); }
        }

        private int blackIndex = 2;
        public int BlackIndex
        {
            get { return blackIndex; }
            set { SetProperty(ref blackIndex, value); }
        }

        private int solderIndex = 3;
        public int SolderIndex
        {
            get { return solderIndex; }
            set { SetProperty(ref solderIndex, value); }
        }

        private int unplumpIndex = 4;
        public int UnplumpIndex
        {
            get { return unplumpIndex; }
            set { SetProperty(ref unplumpIndex, value); }
        }

        private int blueArea = 70;
        public int BlueArea
        {
            get { return blueArea; }
            set { SetProperty(ref blueArea, value); }
        }

        private float solderConfidence = 0.5f;
        public float SolderConfidence
        {
            get { return solderConfidence; }
            set { SetProperty(ref solderConfidence, value); }
        }

        private int pointDistance = 70;
        public int PointDistance
        {
            get { return pointDistance; }
            set { SetProperty(ref pointDistance, value); }
        }

        private double ngPwecent = 0.15;
        public double NGPercent
        {
            get { return ngPwecent; }
            set { SetProperty(ref ngPwecent, value); }
        }

        public void Filtering_CYsteel(ref List<OnnxResult> data,HObject image,int index)
        {
            try
            {
                var pointList = new List<int> { OKIndex, BlueIndex, BlackIndex, SolderIndex, UnplumpIndex };
                for (int i = 0; i < data.Count; i++)
                {
                    if ((int)data[i].basic.Label == BlueIndex - 1)
                    {
                        HOperatorSet.GenRectangle1(out HObject rect, data[i].basic.Y1, data[i].basic.X1, data[i].basic.Y2, data[i].basic.X2);
                        HOperatorSet.ReduceDomain(image, rect, out HObject imgReduce);
                        rect.Dispose();
                        HOperatorSet.CropDomain(imgReduce, out imgReduce);
                        HOperatorSet.CountChannels(imgReduce, out HTuple channels);
                        if (channels.I == 1)
                        {
                            // 灰度图无法做 HSV 蓝胶判定，跳过该框
                            imgReduce.Dispose();
                        }
                        else
                        {
                        HOperatorSet.Decompose3(imgReduce, out HObject R, out HObject G, out HObject B);
                        imgReduce.Dispose();
                        HOperatorSet.TransFromRgb(R, G, B, out HObject H, out HObject S, out HObject V, "hsv");
                        R.Dispose(); G.Dispose(); B.Dispose();
                        HOperatorSet.Threshold(H, out HObject blueRegion, 150, 225);
                        H.Dispose(); S.Dispose(); V.Dispose();
                        HOperatorSet.Connection(blueRegion, out HObject connectedRegions);
                        blueRegion.Dispose();
                        HOperatorSet.AreaCenter(connectedRegions, out HTuple area, out _, out _);
                        connectedRegions.Dispose();
                        // 无连通域时 LArr 为空，直接 Max 会抛异常 → 外层变成“过滤失败！！”
                        long maxBlueArea = area.Length > 0 ? area.LArr.Max() : 0;
                        if (maxBlueArea < BlueArea)
                        {
                            var copy=data[i].basic;
                            copy.Label= OKIndex - 1;
                            data[i].basic=copy;
                        }
                        }
                    }
                    if (pointList.Contains((int)data[i].basic.Label + 1))
                    {
                        if (index < 0 || index >= PointAreas.Count)
                            throw new Exception($"PointAreas 未配置或越界: index={index}, Count={PointAreas.Count}");
                        var area = PointAreas[index];
                        if ((data[i].basic.X2 - data[i].basic.X1) * (data[i].basic.Y2 - data[i].basic.Y1) > area)
                        {
                            if ((int)data[i].basic.Label == OKIndex - 1)
                            {
                                var copy = data[i].basic;
                                copy.Label = BlueIndex - 1;
                                data[i].basic = copy;
                            }
                        }
                    }
                    if ((int)data[i].basic.Label == SolderIndex - 1)
                    {
                        if (data[i].basic.Confidence < SolderConfidence)
                        {
                            var copy = data[i].basic;
                            copy.Label = OKIndex - 1;
                            data[i].basic = copy;
                        }
                    }
                }

                data = DoNMS(data, 0.3f, 0.8f, pointList, BlueIndex);
            }
            catch (Exception ex)
            {
                throw new Exception("过滤失败！！", ex);
            }
        }

        #region IOU and IOF

        /// <summary>
        /// 改进版 NMS：支持跨类别抑制与特定标签优先级
        /// </summary>
        /// <param name="priorityLabel">优先保留的类别索引。若为 -1 则只按置信度排序</param>
        public static List<OnnxResult> DoNMS(
            List<OnnxResult> items,
            float iouThreshold,
            float iofThreshold = 0.8f,
            List<int> groupLabels = null,
            int priorityLabel = -1)
        {
            if (items.Count == 0) return items;

            int[] indices = new int[items.Count];
            for (int i = 0; i < items.Count; i++) indices[i] = i;

            // 使用 HashSet 提高跨类别查找效率
            HashSet<int> groupSet = groupLabels != null ? new HashSet<int>(groupLabels) : new HashSet<int>();

            // --- 核心修改：动态优先级的排序逻辑 ---
            Array.Sort(indices, (a, b) =>
            {
                int labelA = (int)items[a].basic.Label;
                int labelB = (int)items[b].basic.Label;

                // 如果启用了优先级标签
                if (priorityLabel != -1)
                {
                    if (labelA == priorityLabel && labelB != priorityLabel) return -1;
                    if (labelA != priorityLabel && labelB == priorityLabel) return 1;
                }

                // 如果类别权重相同，则按置信度(basic[4])降序排列
                return items[b].basic.Confidence.CompareTo(items[a].basic.Confidence);
            });

            List<OnnxResult> result = new List<OnnxResult>();
            bool[] isSuppressed = new bool[items.Count];

            for (int i = 0; i < indices.Length; i++)
            {
                int idxA = indices[i];
                if (isSuppressed[idxA]) continue;

                OnnxResult boxA = items[idxA];
                result.Add(boxA);

                int labelA = (int)boxA.basic.Label;

                for (int j = i + 1; j < indices.Length; j++)
                {
                    int idxB = indices[j];
                    if (isSuppressed[idxB]) continue;

                    int labelB = (int)items[idxB].basic.Label;

                    // 判定是否需要比较：
                    // 1. 同类别
                    // 2. 或者 两个类别都在 groupLabels 组内
                    bool shouldCompare = (labelA == labelB) || (groupSet.Contains(labelA + 1) && groupSet.Contains(labelB + 1));

                    if (!shouldCompare) continue;

                    float interArea = GetIntersectionArea(boxA, items[idxB]);
                    if (interArea <= 0) continue;

                    float iou = CalculateIoUWithInter(boxA, items[idxB], interArea);
                    float iof = CalculateIoF(boxA, items[idxB], interArea);

                    // 只要满足 IOU 或 IOF 阈值，就剔除置信度低（或非优先类别）的框
                    if (iou > iouThreshold || iof > iofThreshold)
                    {
                        isSuppressed[idxB] = true;
                    }
                }
            }
            return result;
        }

        private static float GetIntersectionArea(OnnxResult a, OnnxResult b)
        {
            float x1 = Math.Max(a.basic.X1, b.basic.X1);
            float y1 = Math.Max(a.basic.Y1, b.basic.Y1);
            float x2 = Math.Min(a.basic.X2, b.basic.X2);
            float y2 = Math.Min(a.basic.Y2, b.basic.Y2);

            float w = Math.Max(0, x2 - x1);
            float h = Math.Max(0, y2 - y1);
            return w * h;
        }

        private static float CalculateIoUWithInter(OnnxResult a, OnnxResult b, float interArea)
        {
            float areaA = (a.basic.X2-a.basic.X1) * (a.basic.Y2 - a.basic.Y1);
            float areaB = (b.basic.X2 - b.basic.X1) * (b.basic.Y2 - b.basic.Y1);
            float unionArea = areaA + areaB - interArea;
            return interArea / unionArea;
        }

        private static float CalculateIoF(OnnxResult a, OnnxResult b, float interArea)
        {
            float areaA = (a.basic.X2 - a.basic.X1) * (a.basic.Y2 - a.basic.Y1);
            float areaB = (b.basic.X2 - b.basic.X1) * (b.basic.Y2 - b.basic.Y1);

            // IoF 的分母是两个框中较小的那个面积
            float minArea = Math.Min(areaA, areaB);
            return interArea / minArea;
        }
        #endregion

        /// <summary>
        /// 验证 YOLO 数据集合是否满足距离分组且每组标签0占比 >= 0.9 的条件
        /// </summary>
        /// <param name="data">YOLO数据列表</param>
        /// <returns>是否所有分组都满足条件</returns>
        public bool CheckYOLOGroups(List<OnnxResult> data)
        {
            float L = PointDistance;
            double percent = 1 - NGPercent;
            float targetOkIndex = OKIndex-1;
            if (data == null || data.Count == 0) return false;

            int n = data.Count;
            int[] parent = new int[n];

            // 初始化并查集，每个元素的初始父节点是自己
            for (int i = 0; i < n; i++)
            {
                parent[i] = i;
            }

            // 查找根节点（带路径压缩优化）
            int Find(int i)
            {
                if (parent[i] == i) return i;
                return parent[i] = Find(parent[i]);
            }

            // 合并两个集合
            void Union(int i, int j)
            {
                int rootI = Find(i);
                int rootJ = Find(j);
                if (rootI != rootJ)
                {
                    parent[rootI] = rootJ;
                }
            }

            // 1. 构建图并合并距离小于 L 的点
            // 使用距离的平方进行比较，避免消耗性能的 Math.Sqrt 开方运算
            float thresholdSq = L * L;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    float dx = (data[i].basic.X1 + data[i].basic.X2) / 2 - (data[j].basic.X1 + data[j].basic.X2) / 2;
                    float dy = (data[i].basic.Y1 + data[i].basic.Y2) / 2 - (data[j].basic.Y1 + data[j].basic.Y2) / 2;
                    float distSq = dx * dx + dy * dy;

                    if (distSq < thresholdSq) // 小于距离 L
                    {
                        Union(i, j); // 放入同一个集合
                    }
                }
            }

            // 2. 统计每个集合的总元素数和标签为 0 的元素数
            // 字典的 Key 是集合的根节点索引，Value 是统计数据
            Dictionary<int, int> totalCounts = new Dictionary<int, int>();
            Dictionary<int, int> label0Counts = new Dictionary<int, int>();

            for (int i = 0; i < n; i++)
            {
                int root = Find(i); // 找到当前元素最终所属的集合根节点

                if (!totalCounts.ContainsKey(root))
                {
                    totalCounts[root] = 0;
                    label0Counts[root] = 0;
                }

                totalCounts[root]++;

                // basic[5] 是第 6 个元素 (标签索引)
                // 浮点数判断是否等于 0，引入一个极小的容差避免精度丢失问题
                if (Math.Abs(data[i].basic.Label - targetOkIndex) < 1e-5f)
                {
                    label0Counts[root]++;
                }
            }

            // 3. 判断是否所有集合中标签 0 的占比都 >= 0.9
            foreach (var kvp in totalCounts)
            {
                int root = kvp.Key;
                int total = kvp.Value;
                int label0 = label0Counts[root];

                float ratio = (float)label0 / total;

                if (ratio < percent)
                {
                    if (total <= 6 & total - label0 > 1)
                    {
                        return false;
                    }
                    else if (ratio < (total - 2f) / (float)total)
                    {
                        return false;
                    }
                }
            }

            // 所有集合都经过了检验且满足条件
            return true;
        }
    }
}
