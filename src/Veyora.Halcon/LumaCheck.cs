using System;

using HalconDotNet;

using Veyora.Core;

namespace Veyora.Halcon
{
    /// <summary>统计灰度定义域，单独返回阈值区间内的面积。</summary>
    public sealed class LumaCheckService : ILumaCheckService
    {
        public OperationResult<LumaCheckResult> CheckLuma(HImage image, LumaCheckRequest request) => Kernel.Run("灰度统计", () =>
        {
            Kernel.Input(image, request);
            Kernel.Require(request.MinThresh >= 0 && request.MaxThresh <= 255 && request.MinThresh <= request.MaxThresh && image.CountChannels() == 1, "灰度阈值或通道无效。");
            using (var domain = image.GetDomain())
            using (var selected = image.Threshold(request.MinThresh, request.MaxThresh))
            {
                Kernel.Require(domain.Area > 0, "统计域为空。");
                // 阈值只限定面积，统计量始终基于裁剪图本身的域。
                var mean = image.Intensity(domain, out double deviation);
                image.MinMaxGray(domain, 0.0, out double min, out double max, out double range);
                return new LumaCheckResult(selected.Area, mean, min, max, range);
            }
        });
    }
}
