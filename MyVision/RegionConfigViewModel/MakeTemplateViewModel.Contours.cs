using HalconDotNet;
using Models.Structures;
using MyVision.Models.Structures;
using Prism.Commands;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace MyVision.RegionConfigViewModel
{
    public partial class MakeTemplateViewModel
    {
        // Paths stay in image coordinates. Never rebuild regions from edited paths:
        // doing so would close the gaps made by the eraser.
        List<TemplateContourPath> contourPaths = new List<TemplateContourPath>();
        HObject editedContours = new HObject();
        bool isContourEditing;
        bool contourStroke;
        double strokeRow, strokeCol;

        public bool IsContourEditing => isContourEditing;
        public bool IsRegionEditingAllowed => !IsContourEditing;
        public bool CanUseContourEditor => IsTemplateMode && IsShapeTemplate;
        public DelegateCommand RegionToContoursCmd { get; private set; }
        public DelegateCommand EraseContoursCmd { get; private set; }

        void InitializeContourEditor()
        {
            RegionToContoursCmd = new DelegateCommand(RegionToContours);
            EraseContoursCmd = new DelegateCommand(StartContourErasing);
        }

        void NotifyContourEditor()
        {
            RaisePropertyChanged(nameof(IsContourEditing));
            RaisePropertyChanged(nameof(IsRegionEditingAllowed));
            RaisePropertyChanged(nameof(CanUseContourEditor));
        }

        static List<TemplateContourPath> ReadContourPaths(HObject contours)
        {
            var result = new List<TemplateContourPath>();
            HOperatorSet.CountObj(contours, out HTuple count);
            using (count)
            for (int i = 1; i <= count.I; i++)
            {
                HOperatorSet.SelectObj(contours, out HObject one, i);
                using (one)
                {
                    HOperatorSet.GetContourXld(one, out HTuple rows, out HTuple columns);
                    using (rows)
                    using (columns)
                        if (rows.Length >= 2)
                            result.Add(new TemplateContourPath(rows.ToDArr(), columns.ToDArr()));
                }
            }
            return result;
        }

        static HObject BuildContours(IReadOnlyList<TemplateContourPath> paths)
        {
            HOperatorSet.GenEmptyObj(out HObject result);
            try
            {
                foreach (var path in paths)
                {
                    using (var rows = new HTuple(path.Rows))
                    using (var cols = new HTuple(path.Columns))
                    {
                        HOperatorSet.GenContourPolygonXld(out HObject one, rows, cols);
                        using (one)
                        {
                            HOperatorSet.ConcatObj(result, one, out HObject next);
                            result.Dispose();
                            result = next;
                        }
                    }
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        void SetContourPaths(List<TemplateContourPath> paths)
        {
            var native = BuildContours(paths);
            editedContours.Dispose();
            editedContours = native;
            contourPaths = paths;
            isContourEditing = true;
            NotifyContourEditor();
            Redraw(false);
        }

        void LoadExistingContours()
        {
            if (!Info.IsOpenContour || !IsShapeTemplate) return;
            // A missing sidecar must remain an empty contour template, so Confirm cannot
            // silently build a closed border from its old inspection margin region.
            SetContourPaths(new List<TemplateContourPath>());
            Info.EnsureContoursLoaded(forceReload: true);
            if (!TemplateMatchingInfo.IsXldValid(Info.TemplateContours))
                throw new InvalidOperationException("开放轮廓文件缺失或为空，无法继续编辑，请重新制作模板。");
            SetContourPaths(ReadContourPaths(Info.TemplateContours));
            QueueRedraw();
        }

        void RegionToContours()
        {
            if (!CanEdit || !CanUseContourEditor) return;
            try
            {
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出区域或使用阈值画区，再转为可编辑轮廓");
                    return;
                }
                HOperatorSet.GenContourRegionXld(finalRegion, out HObject contours, "border_holes");
                using (contours)
                {
                    var paths = ReadContourPaths(contours);
                    SetContourPaths(paths);
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        void StartContourErasing()
        {
            if (!CanEdit || !CanUseContourEditor) return;
            if (!IsContourEditing || contourPaths.Count == 0)
            {
                MessageBox.Show("请先将区域转为轮廓");
                return;
            }
            paintAction = "erase-contour";
            contourStroke = false;
            BuildBrush();
            DrawModel = true;
            Redraw(true);
        }

        bool HandleContourMouseDown(HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (paintAction != "erase-contour") return false;
            contourStroke = false;
            EraseContoursAt(e.Row, e.Column);
            return true;
        }

        bool HandleContourMouseMove(HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (paintAction != "erase-contour") return false;
            if (Mouse.LeftButton == MouseButtonState.Pressed || IsLeftButton(e))
                EraseContoursAt(e.Row, e.Column);
            else contourStroke = false;
            Redraw(true, e.Row, e.Column);
            return true;
        }

        void OnHMouseUp(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (DrawModel && paintAction == "erase-contour" && contourStroke && IsLeftButton(e))
                RunContourMouseAction(() => { EraseContoursAt(e.Row, e.Column); return true; });
            contourStroke = false;
        }

        void OnContourMouseLeave(object sender, MouseEventArgs e)
        {
            contourStroke = false;
        }

        bool RunContourMouseAction(Func<bool> action)
        {
            try { return action(); }
            catch (Exception ex)
            {
                EndDraw();
                MessageBox.Show("轮廓编辑失败：" + ex.Message);
                return true;
            }
        }

        void EraseContoursAt(double row, double col)
        {
            if (!IsPointInside(row, col))
            {
                contourStroke = false;
                return;
            }
            if (!contourStroke)
            {
                strokeRow = row;
                strokeCol = col;
                contourStroke = true;
            }
            var remaining = TemplateContourEditor.Erase(contourPaths, strokeRow, strokeCol,
                row, col, IsRectBrush ? BrushSize / 2.0 : BrushSize, IsRectBrush);
            if (!remaining.SequenceEqual(contourPaths))
            {
                SetContourPaths(remaining);
            }
            strokeRow = row;
            strokeCol = col;
        }

        void DrawContourEditor(HWindow window)
        {
            if (IsContourEditing && TemplateMatchingInfo.IsXldValid(editedContours))
            {
                window.SetColor("green");
                window.SetLineWidth(2);
                window.DispObj(editedContours);
                window.SetLineWidth(1);
            }
        }

        void FinishContourInteraction()
        {
            contourStroke = false;
        }

        void DisposeContourEditor()
        {
            editedContours.Dispose();
            editedContours = new HObject();
            contourPaths.Clear();
            isContourEditing = false;
            FinishContourInteraction();
        }
    }
}
