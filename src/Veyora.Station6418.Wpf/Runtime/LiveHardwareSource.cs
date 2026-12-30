using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Wpf.Runtime
{
    public sealed class LiveHardwareSource : IInspectionSource
    {
        public LiveHardwareSource(ILiveHardwareAdapter adapter = null)
        {
            // 本阶段无实机执行分支，即使外部误标为已确认也不接通设备。
        }

        public StationRunSourceKind SourceKind => StationRunSourceKind.LiveHardware;
        public string DisplayName => "现场硬件（待确认）";
        public bool SupportsManifestOverride => false;

        public Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct)
            => Reject<StationCatalogSnapshot>();

        public Task<OperationResult<StationCycleSummary>> RunCycleAsync(
            StationCycleRequest request, IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
            => Reject<StationCycleSummary>();

        private static Task<OperationResult<T>> Reject<T>() =>
            Task.FromResult(OperationResult<T>.Fail(OperationFailureKind.ValidationError,
                "LIVE_HARDWARE_NOT_CONFIRMED", "真机运行源尚未完成现场硬件确认（V01–V07）与相机/PLC 适配器接入，已拒绝执行真机检测。"));
    }
}
