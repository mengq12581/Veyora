namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站专属流程端口常量；通用视觉端口已迁至 <c>Veyora.Platform.FlowAdapters.PlatformFlowPorts</c>。
    /// </summary>
    public static class StationFlowPorts
    {
        public const string Before = "Before";
        public const string After = "After";
        public const string Detail = "Detail";
        public const string Pass = "Pass";
        public const string HoleDistance = "HoleDistance";
        public const string HeadDistance = "HeadDistance";
        public const string HoleResult = "HoleResult";
    }

    /// <summary>
    /// 6418 工站专属稳定工具类型标识；由 6418 领域扩展包注册，不进入通用内核枚举。
    /// </summary>
    public static class Station6418ToolIds
    {
        public const string ScrewResult = "ScrewResult";
    }

    /// <summary>
    /// 6418 编排器使用的 FlowRunOverrides.AmbientValues 共享键常量；
    /// 通用键 ProjectBaseDirectory 见 <c>PlatformAmbientKeys</c>。
    /// </summary>
    public static class StationAmbientKeys
    {
        public const string SkipInlineScrewResult = "SkipInlineScrewResult";
        public const string TargetColor = "TargetColor";
        public const string AppliedLimits = "AppliedLimits";
        public const string FlowDefinition = "FlowDefinition";
        public const string HoleKey = "HoleKey";
        public const string RequestId = "RequestId";
        public const string PreImagePath = "PreImagePath";
        public const string PostImagePath = "PostImagePath";
    }
}
