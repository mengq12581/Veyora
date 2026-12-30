using System;
using System.IO;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Geometry;
using Veyora.Core.Overlay;
using Veyora.Core.Roi;

namespace Veyora.Halcon
{
    /// <summary>训练或只读加载形状与灰度模板，匹配时仅借用模型和图像。</summary>
    public sealed class MatchingService : IMatchingService
    {
        public OperationResult<HalconHandleGuard<HHandle>> TrainModel(HImage image, MatchingTrainRequest request) => Kernel.Run("训练模板", () =>
        {
            Kernel.Input(image, request);
            var q = request;
            Kernel.Finite(q.StartDeg, q.EndDeg, q.MinScale, q.MaxScale);
            Kernel.Require(q.EndDeg >= q.StartDeg && q.MinScale > 0 && q.MaxScale >= q.MinScale && q.Threshold >= 20, "训练范围无效。");
            using (var region = RoiCreationService.Region(q.Template))
            using (var reduced = image.ReduceDomain(region))
            using (var auto = new HTuple("auto"))
            {
                double start = Radians(q.StartDeg), extent = Radians(q.EndDeg - q.StartDeg);
                return Create(q.Kind, model =>
                {
                    if (model is HShapeModel shape)
                    {
                        using (var edges = reduced.EdgesSubPix("canny", 1.0, 20.0, q.Threshold))
                            shape.CreateScaledShapeModelXld(edges, auto, start, extent, auto, q.MinScale, q.MaxScale, auto, auto, q.Metric, 5);
                    }
                    else
                        ((HNCCModel)model).CreateNccModel(reduced, auto, start, extent, auto, q.Metric);
                });
            }
        });

        public OperationResult<HalconHandleGuard<HHandle>> LoadModel(string path, MatchingModelKind kind) => Kernel.Run("读取模板 " + path, () =>
        {
            Kernel.Require(File.Exists(path), "模板文件不存在。");
            return Create(kind, model =>
            {
                if (model is HShapeModel shape)
                    shape.ReadShapeModel(path);
                else
                    ((HNCCModel)model).ReadNccModel(path);
            });
        });

        public OperationResult SaveModel(HHandle model, string path)
        {
            try
            {
                Kernel.Require(!string.IsNullOrWhiteSpace(path), "模板路径为空。");
                if (model is HShapeModel shape)
                    shape.WriteShapeModel(path);
                else if (model is HNCCModel ncc)
                    ncc.WriteNccModel(path);
                else
                    throw new ArgumentException("未知模板类型。");
                return OperationResult.Ok();
            }
            catch (Exception ex)
            {
                return OperationResult.FromException(ex, "保存模板 " + path, ex is ArgumentException ? OperationFailureKind.ValidationError : OperationFailureKind.DeviceFault);
            }
        }

        public OperationResult<MatchingResult> FindModel(HImage image, HHandle model, MatchingFindRequest request) => Kernel.Run("模板匹配", () =>
        {
            Kernel.Input(image, request);
            var q = request;
            Kernel.Finite(q.ModelOriginPhi, q.MinScore, q.MaxOverlap, q.Greediness);
            Kernel.Require(q.Count >= 0 && q.MinScore >= 0 && q.MinScore <= 1 && q.MaxOverlap >= 0 && q.MaxOverlap <= 1 && q.Greediness >= 0 && q.Greediness <= 1, "匹配参数无效。");
            // 只读加载时，历史搜索范围没有被训练参数覆盖。
            bool legacy = q.UseLegacyLoadedDefaults;
            double start = legacy ? -3.142 : Radians(q.StartDeg);
            double extent = legacy ? 6.283 : Radians(q.EndDeg - q.StartDeg);
            double min = legacy ? 0.8 : q.MinScale, max = legacy ? 1.1 : q.MaxScale;
            int levels = legacy ? 0 : q.Levels;
            Kernel.Finite(start, extent, min, max);
            Kernel.Require(extent >= 0 && min > 0 && max >= min && levels >= 0, "搜索范围无效。");
            using (var region = RoiCreationService.Region(q.Search))
            using (var reduced = image.ReduceDomain(region))
            {
                HTuple rows, cols, angles, scores, scales = null;
                if (model is HShapeModel shape)
                    shape.FindScaledShapeModel(reduced, start, extent, min, max, q.MinScore, q.Count, q.MaxOverlap, "least_squares", levels, q.Greediness, out rows, out cols, out angles, out scales, out scores);
                else if (model is HNCCModel ncc)
                    ncc.FindNccModel(reduced, start, extent, legacy ? 0.8 : q.MinScore, legacy ? 1 : q.Count, legacy ? 0.5 : q.MaxOverlap, "true", levels, out rows, out cols, out angles, out scores);
                else
                    throw new ArgumentException("模板类型无效。");
                using (rows)
                using (cols)
                using (angles)
                using (scores)
                using (scales)
                {
                    if (scores.Length == 0)
                        throw new InvalidOperationException("搜索区域内未找到模板。");
                    bool round = q.LegacyFourDecimalRounding && model is HShapeModel;
                    var pose = new ImagePosePx(Kernel.Round(rows[0].D, round), Kernel.Round(cols[0].D, round), Kernel.Round(angles[0].D, round) - q.ModelOriginPhi);
                    Kernel.Finite(pose.RowPx, pose.ColumnPx, pose.AngleRad);
                    return new MatchingResult(pose, scores[0].D, scales == null ? 1 : scales[0].D, new[] { new OverlayShapeDescriptor(OverlayLayer.SearchRoi, "#00FFFF", 1, q.Search), new OverlayShapeDescriptor(OverlayLayer.FeaturePoint, "#00FF7F", 2, new PointRoiShape("match", pose.RowPx, pose.ColumnPx)) });
                }
            }
        });

        private static double Radians(double deg) => Math.Round(deg * Math.PI / 180, 3);

        private static HalconHandleGuard<HHandle> Create(MatchingModelKind kind, Action<HHandle> initialize)
        {
            Kernel.Require(kind == MatchingModelKind.Shape || kind == MatchingModelKind.Ncc, "模板类型无效。");
            HHandle handle = kind == MatchingModelKind.Shape ? (HHandle)new HShapeModel() : new HNCCModel();
            return new HalconHandleGuard<HHandle>(Kernel.Publish(handle, initialize));
        }
    }
}
