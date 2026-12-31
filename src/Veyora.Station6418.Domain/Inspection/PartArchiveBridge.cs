using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;

using Veyora.Core;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 逐孔检测结果与追溯归档写入器的桥接辅助：将单孔原图编码为无损 PNG、叠加预览渲染为 JPG，
    /// 并将含生效阈值快照的孔位记录写入 <see cref="ITraceRunWriter"/>。
    /// </summary>
    public static class PartArchiveBridge
    {
        /// <summary>
        /// 将已完成单孔的进度事件写入归档写入器；所有位图编码资源均在方法内及时释放。
        /// </summary>
        public static async Task<OperationResult> AppendCompletedHoleAsync(
            ITraceRunWriter writer,
            HoleProgressEvent progressEvent,
            IHeadlessOverlayRenderer renderer,
            CancellationToken ct)
        {
            if (writer == null)
            {
                throw new ArgumentNullException(nameof(writer));
            }

            if (progressEvent == null || !progressEvent.IsCompleted || progressEvent.Result == null)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_BRIDGE_INVALID_EVENT",
                    "仅支持归档已完成的单孔进度事件。");
            }

            if (renderer == null)
            {
                throw new ArgumentNullException(nameof(renderer));
            }

            // 严格核验 (CarrierId, PartSerial, RunId) 三元组与归档写入器一致，杜绝跨件错绑。
            if (string.IsNullOrWhiteSpace(progressEvent.RunId)
                || !string.Equals(progressEvent.RunId, writer.RunId, StringComparison.Ordinal))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_IDENTITY_MISMATCH",
                    "归档写入器 RunId 不匹配：写入器为 " + writer.RunId + "，检测事件为 " + progressEvent.RunId);
            }

            if (!string.Equals(progressEvent.PartSerial ?? string.Empty, writer.PartSerial ?? string.Empty, StringComparison.Ordinal))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_IDENTITY_MISMATCH",
                    "归档写入器序列号不匹配：写入器为 " + writer.PartSerial + "，检测事件为 " + progressEvent.PartSerial);
            }

            if (!string.Equals(progressEvent.CarrierId ?? string.Empty, writer.CarrierId ?? string.Empty, StringComparison.Ordinal))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_IDENTITY_MISMATCH",
                    "归档写入器载具不匹配：写入器为 " + writer.CarrierId + "，检测事件为 " + progressEvent.CarrierId);
            }

            if ((progressEvent.PreRawSnapshot == null) != (progressEvent.PreAnnotatedSnapshot == null))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_BRIDGE_INCOMPLETE_SNAPSHOT",
                    "锁前原图与标注预览快照必须成对提供。");
            }

            if ((progressEvent.PostRawSnapshot == null) != (progressEvent.PostAnnotatedSnapshot == null))
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "ARCHIVE_BRIDGE_INCOMPLETE_SNAPSHOT",
                    "锁后原图与标注预览快照必须成对提供。");
            }

            HoleInspectionResult hole = progressEvent.Result;
            byte[] beforeRawPng = null;
            byte[] beforeAnnotatedJpg = null;
            byte[] afterRawPng = null;
            byte[] afterAnnotatedJpg = null;

            if (progressEvent.PreRawSnapshot != null && progressEvent.PreAnnotatedSnapshot != null)
            {
                OperationResult<byte[]> png = EncodeLosslessPngBytes(progressEvent.PreRawSnapshot.Image);
                if (!png.IsSuccess)
                {
                    return OperationResult.Fail(png.FailureKind, png.ErrorCode, png.Message);
                }

                OperationResult<HeadlessRenderResult> jpg = renderer.RenderAnnotatedJpeg(
                    progressEvent.PreAnnotatedSnapshot,
                    new HeadlessRenderOptions(string.Equals(hole.BeforeStatus, StageCodes.Ok, StringComparison.Ordinal)));
                if (!jpg.IsSuccess)
                {
                    return OperationResult.Fail(jpg.FailureKind, jpg.ErrorCode, jpg.Message);
                }

                beforeRawPng = png.Value;
                beforeAnnotatedJpg = jpg.Value.JpegBytes;
            }

            if (progressEvent.PostRawSnapshot != null && progressEvent.PostAnnotatedSnapshot != null)
            {
                OperationResult<byte[]> png = EncodeLosslessPngBytes(progressEvent.PostRawSnapshot.Image);
                if (!png.IsSuccess)
                {
                    return OperationResult.Fail(png.FailureKind, png.ErrorCode, png.Message);
                }

                OperationResult<HeadlessRenderResult> jpg = renderer.RenderAnnotatedJpeg(
                    progressEvent.PostAnnotatedSnapshot,
                    new HeadlessRenderOptions(string.Equals(hole.AfterStatus, StageCodes.Ok, StringComparison.Ordinal)));
                if (!jpg.IsSuccess)
                {
                    return OperationResult.Fail(jpg.FailureKind, jpg.ErrorCode, jpg.Message);
                }

                afterRawPng = png.Value;
                afterAnnotatedJpg = jpg.Value.JpegBytes;
            }

            var record = new TraceHoleRecord
            {
                Request = hole.RequestId ?? string.Empty,
                Inspected = hole.InspectedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                Key = hole.HoleKey,
                Target = ScrewJudgeService.FormatColor(hole.TargetColor),
                Serial = progressEvent.PartSerial,
                Carrier = progressEvent.CarrierId,
                Before = hole.BeforeStatus,
                After = hole.AfterStatus,
                Detail = hole.Detail,
                Pass = hole.IsPass,
                Pre = hole.HoleDistancePx,
                Post = hole.HeadDistancePx,
                Mean = hole.LumaMean,
                Max = hole.LumaMax,
                HoleDeltaXPx = hole.HoleDeltaXPx,
                HoleDeltaYPx = hole.HoleDeltaYPx,
                HeadDeltaXPx = hole.HeadDeltaXPx,
                HeadDeltaYPx = hole.HeadDeltaYPx,
                LumaValidAreaPx = hole.LumaValidAreaPx,
                AppliedLimits = hole.AppliedLimits != null ? hole.AppliedLimits.ToTraceAppliedLimits() : null
            };

            var writeRequest = new TraceHoleWriteRequest
            {
                ExpectedRunId = progressEvent.RunId,
                Hole = record,
                BeforeRawPng = beforeRawPng,
                BeforeAnnotatedJpg = beforeAnnotatedJpg,
                AfterRawPng = afterRawPng,
                AfterAnnotatedJpg = afterAnnotatedJpg
            };

            return await writer.AppendHoleAsync(writeRequest, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// 将单通道 8 位灰度或三通道彩色 HImage 无损编码为内存 PNG 字节（零临时文件、零 GDI 句柄残留）。
        /// </summary>
        internal static OperationResult<byte[]> EncodeLosslessPngBytes(HImage image)
        {
            if (image == null || !image.IsInitialized())
            {
                return OperationResult<byte[]>.Fail(
                    OperationFailureKind.ValidationError,
                    "PNG_ENCODE_INVALID_IMAGE",
                    "待编码图像无效。");
            }

            try
            {
                HalconRuntime.EnsureInitialized();
                int channels = image.CountChannels();
                if (channels == 1)
                {
                    IntPtr pointer = image.GetImagePointer1(out string type, out int width, out int height);
                    if (!string.Equals(type, "byte", StringComparison.Ordinal))
                    {
                        return OperationResult<byte[]>.Fail(
                            OperationFailureKind.ValidationError,
                            "PNG_ENCODE_UNSUPPORTED_TYPE",
                            "仅支持 8 位字节图像无损编码，实际类型：" + type);
                    }

                    using (var bitmap = new Bitmap(width, height, PixelFormat.Format8bppIndexed))
                    {
                        ColorPalette palette = bitmap.Palette;
                        for (int i = 0; i < 256; i++)
                        {
                            palette.Entries[i] = Color.FromArgb(i, i, i);
                        }

                        bitmap.Palette = palette;
                        BitmapData bits = bitmap.LockBits(
                            new Rectangle(0, 0, width, height),
                            ImageLockMode.WriteOnly,
                            PixelFormat.Format8bppIndexed);
                        try
                        {
                            byte[] row = new byte[width];
                            for (int y = 0; y < height; y++)
                            {
                                Marshal.Copy(IntPtr.Add(pointer, y * width), row, 0, width);
                                Marshal.Copy(row, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), width);
                            }
                        }
                        finally
                        {
                            bitmap.UnlockBits(bits);
                        }

                        using (var stream = new MemoryStream())
                        {
                            bitmap.Save(stream, ImageFormat.Png);
                            return OperationResult<byte[]>.Ok(stream.ToArray());
                        }
                    }
                }

                using (HImage packed = image.InterleaveChannels("argb", "match", 255))
                {
                    IntPtr pointer = packed.GetImagePointer1(out string type, out int stride, out int height);
                    if (!string.Equals(type, "byte", StringComparison.Ordinal) || stride <= 0 || (stride % 4) != 0)
                    {
                        return OperationResult<byte[]>.Fail(
                            OperationFailureKind.ValidationError,
                            "PNG_ENCODE_UNSUPPORTED_TYPE",
                            "彩色图像通道格式不匹配。");
                    }

                    int width = stride / 4;
                    using (var bitmap = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, pointer))
                    using (var stream = new MemoryStream())
                    {
                        bitmap.Save(stream, ImageFormat.Png);
                        return OperationResult<byte[]>.Ok(stream.ToArray());
                    }
                }
            }
            catch (Exception ex)
            {
                return OperationResult<byte[]>.FromException(ex, "无损 PNG 编码", OperationFailureKind.AlgorithmFailed);
            }
        }
    }
}
