using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>节点 7 态运行语义到界面中文文案与稳定键的统一映射（纯静态、无状态）。</summary>
    public static class StudioRunStateFormat
    {
        /// <summary>未运行文案。</summary>
        public const string NotRunText = "未运行";

        /// <summary>禁用文案。</summary>
        public const string DisabledText = "已禁用";

        /// <summary>跳过文案。</summary>
        public const string SkippedText = "已跳过";

        /// <summary>OK 文案。</summary>
        public const string OkText = "OK";

        /// <summary>业务 NG 文案。</summary>
        public const string BusinessNgText = "业务 NG";

        /// <summary>算法失败文案。</summary>
        public const string AlgorithmFailedText = "算法失败";

        /// <summary>已取消文案。</summary>
        public const string CanceledText = "已取消";

        /// <summary>把 7 态运行语义转换为界面中文文案。</summary>
        public static string ToText(StudioNodeRunState state)
        {
            switch (state)
            {
                case StudioNodeRunState.Disabled:
                    return DisabledText;
                case StudioNodeRunState.Skipped:
                    return SkippedText;
                case StudioNodeRunState.Ok:
                    return OkText;
                case StudioNodeRunState.BusinessNg:
                    return BusinessNgText;
                case StudioNodeRunState.AlgorithmFailed:
                    return AlgorithmFailedText;
                case StudioNodeRunState.Canceled:
                    return CanceledText;
                default:
                    return NotRunText;
            }
        }

        /// <summary>把 7 态运行语义转换为稳定英文键（供样式/日志复用）。</summary>
        public static string ToKey(StudioNodeRunState state)
        {
            switch (state)
            {
                case StudioNodeRunState.Disabled:
                    return "Disabled";
                case StudioNodeRunState.Skipped:
                    return "Skipped";
                case StudioNodeRunState.Ok:
                    return "Ok";
                case StudioNodeRunState.BusinessNg:
                    return "BusinessNg";
                case StudioNodeRunState.AlgorithmFailed:
                    return "AlgorithmFailed";
                case StudioNodeRunState.Canceled:
                    return "Canceled";
                default:
                    return "NotRun";
            }
        }
    }

    /// <summary>工作区布局模式：均衡编辑（左右 50/50、结果区在图像下方）与大图调试（左 36/右 64、结果区为右侧调试侧栏）。</summary>
    public enum StudioLayoutMode
    {
        /// <summary>均衡编辑：左右双区近似等宽，图像与结果上下排布。</summary>
        Balanced = 0,

        /// <summary>大图调试：右侧放大图像，结果区改为右侧调试侧栏。</summary>
        Debug = 1
    }

    /// <summary>右侧图像区顶部页签。</summary>
    public enum StudioRightPaneTab
    {
        /// <summary>图像页：公共视觉画布（无真实图像时显示空态）。</summary>
        Image = 0,

        /// <summary>模块结果页：当前选中节点的输出端口只读表。</summary>
        ModuleResults = 1
    }

    /// <summary>右下结果区页签。</summary>
    public enum StudioResultTab
    {
        /// <summary>当前结果（无真实执行结果时显示空态）。</summary>
        Current = 0,

        /// <summary>历史结果（无执行历史时显示空态）。</summary>
        History = 1,

        /// <summary>工作台帮助说明。</summary>
        Help = 2
    }
}
