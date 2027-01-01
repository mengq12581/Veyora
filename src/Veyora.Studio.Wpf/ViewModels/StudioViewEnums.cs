namespace Veyora.Studio.Wpf.ViewModels
{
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
