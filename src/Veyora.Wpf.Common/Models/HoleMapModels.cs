using CommunityToolkit.Mvvm.ComponentModel;

namespace Veyora.Wpf.Common.Models
{
    /// <summary>孔位可视化状态（纯视图枚举，零领域耦合）。</summary>
    public enum HoleMapStatus
    {
        /// <summary>待检 / 未检测。</summary>
        Pending = 0,

        /// <summary>检测中。</summary>
        Running = 1,

        /// <summary>合格。</summary>
        Ok = 2,

        /// <summary>不合格。</summary>
        Ng = 3,

        /// <summary>跳过。</summary>
        Skip = 4
    }

    /// <summary>
    /// 单孔可视化节点（纯视图 DTO，零领域耦合）。
    /// 由 Phase 4 宿主从领域结果投影喂入，控件本身不依赖任何领域程序集。
    /// </summary>
    public sealed class HoleMapItem : ObservableObject
    {
        private HoleMapStatus _status;
        private string _statusCode = string.Empty;
        private string _tooltipSummary = string.Empty;
        private bool _isSelected;

        /// <summary>创建空孔位节点（归一化坐标为 NaN，走自动网格布局）。</summary>
        public HoleMapItem()
        {
            HoleKey = string.Empty;
            Face = string.Empty;
            HoleLabel = string.Empty;
            PartSlot = null;
            NormalizedX = double.NaN;
            NormalizedY = double.NaN;
        }

        /// <summary>创建孔位节点；坐标缺省为 NaN 时控件自动按面分组采用等距网格布局。</summary>
        public HoleMapItem(
            string holeKey,
            string face,
            string holeLabel,
            string partSlot = null,
            double normalizedX = double.NaN,
            double normalizedY = double.NaN)
        {
            HoleKey = holeKey ?? string.Empty;
            Face = face ?? string.Empty;
            HoleLabel = holeLabel ?? string.Empty;
            PartSlot = string.IsNullOrEmpty(partSlot) ? null : partSlot;
            NormalizedX = normalizedX;
            NormalizedY = normalizedY;
        }

        /// <summary>联合键，如 "A/01"（保留前导零）。</summary>
        public string HoleKey { get; }

        /// <summary>面标识，如 "A" / "B"。</summary>
        public string Face { get; }

        /// <summary>短标签，如 "01"。</summary>
        public string HoleLabel { get; }

        /// <summary>单件为空；双件载具为 "L" / "R"（或序列号）。</summary>
        public string PartSlot { get; }

        /// <summary>[0.0, 1.0] 工件轮廓内归一化横坐标；NaN 时走自动网格布局。</summary>
        public double NormalizedX { get; }

        /// <summary>[0.0, 1.0] 工件轮廓内归一化纵坐标；NaN 时走自动网格布局。</summary>
        public double NormalizedY { get; }

        /// <summary>孔位状态。</summary>
        public HoleMapStatus Status
        {
            get { return _status; }
            set { SetProperty(ref _status, value); }
        }

        /// <summary>状态码文本，如 "OK" / "OFFSET" / "WRONG" / "MISSING" / "SKIP"。</summary>
        public string StatusCode
        {
            get { return _statusCode; }
            set { SetProperty(ref _statusCode, value ?? string.Empty); }
        }

        /// <summary>ToolTip 明细摘要。</summary>
        public string TooltipSummary
        {
            get { return _tooltipSummary; }
            set { SetProperty(ref _tooltipSummary, value ?? string.Empty); }
        }

        /// <summary>是否被选中（与控件 SelectedHole / SelectedHoleKey 双向同步）。</summary>
        public bool IsSelected
        {
            get { return _isSelected; }
            set { SetProperty(ref _isSelected, value); }
        }

        /// <summary>是否具备可用的归一化物理坐标（有限数值）。</summary>
        public bool HasNormalizedPosition
        {
            get
            {
                return !double.IsNaN(NormalizedX)
                    && !double.IsNaN(NormalizedY)
                    && !double.IsInfinity(NormalizedX)
                    && !double.IsInfinity(NormalizedY);
            }
        }
    }
}
