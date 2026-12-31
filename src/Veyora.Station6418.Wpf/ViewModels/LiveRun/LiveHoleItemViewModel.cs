using CommunityToolkit.Mvvm.ComponentModel;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Wpf.Common.Models;

namespace Veyora.Station6418.Wpf.ViewModels.LiveRun
{
    /// <summary>主操作页单个孔位的展示状态：孔位图节点、判定、偏移与实测值，缺失值统一显示“—”。</summary>
    public sealed class LiveHoleItemViewModel : ObservableObject
    {
        public LiveHoleItemViewModel(StationHoleSpec spec, string slot)
        {
            Map = new HoleMapItem(string.IsNullOrEmpty(slot) ? spec.HoleKey : slot + ":" + spec.HoleKey,
                spec.Face, spec.HoleLabel, slot);
            IsSilver = spec.TargetColor == ScrewColor.Silver;
        }

        internal const string SkipStatus = "SKIP";
        public HoleMapItem Map { get; }
        public string Key => Map.HoleKey;
        public bool IsSilver { get; }
        public string Color => IsSilver ? "银色" : "黑色";
        public StationCycleProgressEvent Point { get; private set; }
        public bool IsFailed => Point != null && !Point.IsPass;
        public double? MeanLimit => IsSilver ? Point?.AppliedLimits?.SilverMeanLowerLimit : Point?.AppliedLimits?.BlackMeanUpperLimit;
        private static string Value(double? number) => number?.ToString("F2") ?? "—";
        public string Offset => $"锁前 ΔX/Y   {Value(Point?.HoleDeltaXPx)} / {Value(Point?.HoleDeltaYPx)} px\n锁后 ΔX/Y   {Value(Point?.HeadDeltaXPx)} / {Value(Point?.HeadDeltaYPx)} px";

        public void Apply(StationCycleProgressEvent point)
        {
            Point = point.IsCompleted ? point : null;
            bool skipped = point.BeforeStatus == SkipStatus && point.AfterStatus == SkipStatus;
            Map.Status = !point.IsCompleted ? HoleMapStatus.Running : point.IsPass ? HoleMapStatus.Ok :
                skipped ? HoleMapStatus.Skip : HoleMapStatus.Ng;
            Map.StatusCode = !point.IsCompleted ? "检测中" : point.IsPass ? "OK" : skipped ? SkipStatus : "NG";
            Map.TooltipSummary = Key + "  " + point.Detail;
            OnPropertyChanged(string.Empty);
        }
    }
}
