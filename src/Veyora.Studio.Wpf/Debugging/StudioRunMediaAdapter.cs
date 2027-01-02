using System;
using System.Collections.Generic;
using System.Reflection;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Halcon;
using Veyora.Studio.Wpf.Media;

namespace Veyora.Studio.Wpf.Debugging
{
    /// <summary>
    /// 总装桥接适配器：把调试运行会话输出的 <see cref="StudioRawRunOutputs"/> 转为右侧媒体选源契约
    /// <see cref="StudioRunMediaSnapshot"/>。
    /// 为彻底避免与 <see cref="StudioRawRunOutputs.Dispose"/> 双重释放同一 <see cref="VisionFrameSnapshot"/>，
    /// 适配器为每个已捕获帧生成独立显示副本（归一化显示域），原始帧仍由 <see cref="StudioDebugRunResult"/> 统一释放；
    /// 转换中途失败时立即释放已创建副本，保证绝不泄漏。
    /// </summary>
    public static class StudioRunMediaAdapter
    {
        private const string ImagePropertyName = "Image";
        private const string CreateOwnedCopyMethodName = "CreateOwnedCopy";

        private static readonly PropertyInfo ImageProperty = typeof(VisionFrameSnapshot).GetProperty(
            ImagePropertyName,
            BindingFlags.Public | BindingFlags.Instance);

        private static readonly MethodInfo CreateOwnedCopyMethod = ResolveCreateOwnedCopyMethod();

        /// <summary>
        /// 把单轮调试运行的原始媒体与端口值输出转换为右侧媒体快照（帧为独立显示副本，所有权交由返回快照接管）。
        /// 调用方须在转换成功后释放原始 <paramref name="rawOutputs"/> 所属结果；转换失败时已创建副本全部释放。
        /// </summary>
        public static StudioRunMediaSnapshot Convert(StudioRawRunOutputs rawOutputs)
        {
            if (rawOutputs == null)
            {
                return new StudioRunMediaSnapshot(0);
            }

            var entries = new List<StudioImageSourceEntry>();
            bool adopted = false;
            try
            {
                IReadOnlyList<StudioCapturedFrameEntry> frames = rawOutputs.CapturedFrames;
                for (int i = 0; i < frames.Count; i++)
                {
                    StudioCapturedFrameEntry frame = frames[i];
                    if (frame == null || frame.Snapshot == null)
                    {
                        continue;
                    }

                    VisionFrameSnapshot displayCopy = CloneDisplaySnapshot(frame.Snapshot);
                    bool registered = false;
                    try
                    {
                        entries.Add(new StudioImageSourceEntry(
                            frame.NodeKey,
                            frame.NodeName,
                            frame.PortName,
                            frame.PortDisplayName,
                            displayCopy,
                            frame.HasReducedDomain));
                        registered = true;
                    }
                    finally
                    {
                        // 显示副本登记进条目列表前构造失败时，由局部兜底立即释放未登记的副本，避免泄漏。
                        if (!registered)
                        {
                            try
                            {
                                displayCopy.Dispose();
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Trace.TraceWarning("回滚媒体适配器未登记显示副本失败：{0}", ex.Message);
                            }
                        }
                    }
                }

                var values = new List<StudioPortValueSnapshot>();
                foreach (KeyValuePair<string, IReadOnlyDictionary<string, object>> node in rawOutputs.PortValues)
                {
                    if (string.IsNullOrWhiteSpace(node.Key) || node.Value == null)
                    {
                        continue;
                    }

                    foreach (KeyValuePair<string, object> port in node.Value)
                    {
                        if (string.IsNullOrWhiteSpace(port.Key))
                        {
                            continue;
                        }

                        values.Add(StudioPortValueSnapshot.Create(node.Key, port.Key, port.Value));
                    }
                }

                var snapshot = new StudioRunMediaSnapshot(rawOutputs.GenerationId, entries, values);
                adopted = true;
                return snapshot;
            }
            finally
            {
                if (!adopted)
                {
                    for (int i = 0; i < entries.Count; i++)
                    {
                        try
                        {
                            entries[i].Frame.Dispose();
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Trace.TraceWarning("回滚媒体适配器已复制帧失败：{0}", ex.Message);
                        }
                    }
                }
            }
        }

        private static VisionFrameSnapshot CloneDisplaySnapshot(VisionFrameSnapshot source)
        {
            if (ImageProperty == null || CreateOwnedCopyMethod == null)
            {
                throw new InvalidOperationException(
                    StudioDebugErrorCodes.FrameCaptureFailed + "：VisionFrameSnapshot 帧副本复制契约缺失。");
            }

            try
            {
                object sourceImage = ImageProperty.GetValue(source, null);
                object[] arguments =
                {
                    sourceImage,
                    source.SourceNodeName,
                    source.Overlays,
                    source.Texts,
                    true,
                    source.ScaleXPxToMm,
                    source.ScaleYPxToMm
                };
                object result = CreateOwnedCopyMethod.Invoke(null, arguments);
                var copy = result as OperationResult<VisionFrameSnapshot>;
                if (copy == null || !copy.IsSuccess || copy.Value == null)
                {
                    string detail = copy == null
                        ? "未返回 VisionFrameSnapshot 结果。"
                        : (string.IsNullOrWhiteSpace(copy.ErrorCode) ? copy.Message : copy.ErrorCode + " " + copy.Message);
                    throw new InvalidOperationException(StudioDebugErrorCodes.FrameCaptureFailed + "：" + detail);
                }

                return copy.Value;
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                throw new InvalidOperationException(StudioDebugErrorCodes.FrameCaptureFailed + "：" + inner.Message, inner);
            }
        }

        private static MethodInfo ResolveCreateOwnedCopyMethod()
        {
            if (ImageProperty == null)
            {
                return null;
            }

            return typeof(VisionFrameSnapshot).GetMethod(
                CreateOwnedCopyMethodName,
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[]
                {
                    ImageProperty.PropertyType,
                    typeof(string),
                    typeof(IReadOnlyList<OverlayShapeDescriptor>),
                    typeof(IReadOnlyList<OverlayTextDescriptor>),
                    typeof(bool),
                    typeof(double),
                    typeof(double)
                },
                null);
        }
    }
}
