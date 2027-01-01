namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// Studio 流程画布与工作区布局的共享度量常量（纯界面度量，不进入工程数据）。
    /// 节点位置/视口以画布世界坐标写入 extensions["studio.layout"]。
    /// </summary>
    public static class StudioCanvasMetrics
    {
        /// <summary>流程节点卡片宽度（DIP）。</summary>
        public const double NodeWidth = 194.0;

        /// <summary>流程节点卡片高度（DIP）。</summary>
        public const double NodeHeight = 46.0;

        /// <summary>缺省布局的节点 X 坐标（DIP）。</summary>
        public const double DefaultNodeX = 48.0;

        /// <summary>缺省布局的首个节点 Y 坐标（DIP，避开左上角面包屑覆盖层）。</summary>
        public const double DefaultNodeY = 46.0;

        /// <summary>缺省布局的节点纵向步进（DIP）。</summary>
        public const double DefaultNodeStepY = 72.0;

        /// <summary>流程画布最小缩放。</summary>
        public const double MinZoom = 0.4;

        /// <summary>流程画布最大缩放。</summary>
        public const double MaxZoom = 2.0;

        /// <summary>均衡编辑默认左侧流程区比例。</summary>
        public const double BalancedSplitRatio = 0.5;

        /// <summary>大图调试默认左侧流程区比例（右侧图像与调试侧栏占 64%）。</summary>
        public const double DebugSplitRatio = 0.36;

        /// <summary>可拖动分隔条允许的最小左侧比例。</summary>
        public const double MinSplitRatio = 0.24;

        /// <summary>可拖动分隔条允许的最大左侧比例。</summary>
        public const double MaxSplitRatio = 0.72;
    }
}
