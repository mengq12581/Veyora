using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Wpf.Runtime
{
    public sealed class OfflineManifestSource : IInspectionSource
    {
        private readonly IIsolatedWorkerClient _client;

        public OfflineManifestSource(IIsolatedWorkerClient client = null)
        {
            _client = client ?? new IsolatedWorkerClient();
        }

        public StationRunSourceKind SourceKind => StationRunSourceKind.OfflineManifest;
        public string DisplayName => "离线清单";
        public bool SupportsManifestOverride => true;

        public Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct)
            => _client.LoadCatalogAsync(projectPath, ct);

        public Task<OperationResult<StationCycleSummary>> RunCycleAsync(
            StationCycleRequest request, IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
            => _client.RunCycleAsync(request, progress, ct);
    }
}
