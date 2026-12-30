using System;
using System.Runtime.InteropServices;

using HalconDotNet;

using Veyora.Core;

namespace Veyora.Halcon
{
    /// <summary>从文件或紧密排列的 Mono8 缓冲区创建独立图像，写出无损 PNG。</summary>
    public sealed class HalconImageService : IHalconImageService
    {
        public OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path) => Kernel.Run("读取图像 " + path, () =>
        {
            Kernel.Require(!string.IsNullOrWhiteSpace(path), "图像路径为空。");
            return new HalconObjectGuard<HImage>(new HImage(path));
        });

        public OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height) => Kernel.Run("Mono8 图像", () =>
        {
            Kernel.Require(width > 0 && height > 0 && data?.LongLength == (long)width * height, "缓冲区与图像尺寸不符。");
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                return new HalconObjectGuard<HImage>(new HImage("byte", width, height, pin.AddrOfPinnedObject()));
            }
            finally
            {
                pin.Free();
            }
        });

        public OperationResult WriteLosslessPng(HImage image, string path)
        {
            try
            {
                Kernel.Input(image, path);
                Kernel.Require(!string.IsNullOrWhiteSpace(path), "输出路径为空。");
                image.WriteImage("png", 0, path);
                return OperationResult.Ok();
            }
            catch (Exception ex)
            {
                return OperationResult.FromException(ex, "保存 PNG " + path, ex is ArgumentException ? OperationFailureKind.ValidationError : OperationFailureKind.DeviceFault);
            }
        }
    }
}
