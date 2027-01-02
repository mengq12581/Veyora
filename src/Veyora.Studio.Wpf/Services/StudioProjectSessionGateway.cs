using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Platform.Projects;
using Veyora.Studio.Wpf.Managers;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>
    /// Studio 工程网关实现：直接适配内核 <see cref="ProjectSession{TStation}"/>（<c>TStation = JObject</c>），
    /// 不在界面层重复造 JSON/包格式。会话仅在切换成功后释放旧会话（含 .VY 解压资源根），
    /// 任何打开/升级/保存失败都会释放试探会话并完整保留当前工程、路径与资源根。
    /// 未安装扩展时：含未识别工具、非空工站数据、未知顶层扩展键（studio.layout / studio.comms 之外）或 Studio 无法重新收集的
    /// 随包资源，均无法保证无损迁移/另存，进入只读保护（可安全查看，禁止升级/编辑/保存）；
    /// 仅含 studio.layout 与 studio.comms 扩展的工程保持正常可编辑。
    /// </summary>
    public sealed class StudioProjectSessionGateway : IStudioAsyncProjectGateway, IDisposable
    {
        /// <summary>新建工程默认流程名。</summary>
        public const string DefaultFlowName = "流程1";

        /// <summary>只读保护错误码：工程含未安装扩展的工站/工具数据，禁止保存。</summary>
        public const string ReadOnlyProtectedErrorCode = "PROJECT_READ_ONLY_PROTECTED";

        private readonly VyPackageOptions _options;
        private readonly IReadOnlyList<IProjectPackageExtension> _packageExtensions;
        // 同步与异步入口共用的串行门锁：严禁并发重叠新建/打开/导入/保存导致的会话与资源根竞态。
        private readonly SemaphoreSlim _ioGate = new SemaphoreSlim(1, 1);
        private ProjectSession<JObject> _session;
        private StudioProjectSessionData _current;
        private bool _disposed;

        /// <summary>创建网关；可注入包限额/工作根选项与包扩展（Studio 不引用 6418 域，默认均为空）。</summary>
        public StudioProjectSessionGateway(
            VyPackageOptions options = null,
            IEnumerable<IProjectPackageExtension> packageExtensions = null)
        {
            _options = options ?? new VyPackageOptions();
            _packageExtensions = packageExtensions == null
                ? new List<IProjectPackageExtension>()
                : packageExtensions.Where(item => item != null).ToList();
        }

        /// <inheritdoc />
        public string NativeExtension => ProjectPackageFormat.FileExtension;

        /// <inheritdoc />
        public StudioProjectSessionData CreateNew()
        {
            ThrowIfDisposed();
            _ioGate.Wait();
            try
            {
                ThrowIfDisposed();
                return CreateNewCore(CancellationToken.None);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public StudioProjectSessionData Open(string path)
        {
            ThrowIfDisposed();
            _ioGate.Wait();
            try
            {
                ThrowIfDisposed();
                return OpenCore(path, CancellationToken.None);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public StudioProjectSessionData ImportLegacyJson(string path)
        {
            ThrowIfDisposed();
            _ioGate.Wait();
            try
            {
                ThrowIfDisposed();
                return ImportLegacyJsonCore(path, CancellationToken.None);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public StudioProjectSessionData Save(StudioProjectSessionData session, string nativePath)
        {
            ThrowIfDisposed();
            _ioGate.Wait();
            try
            {
                ThrowIfDisposed();
                return SaveCore(session, nativePath, CancellationToken.None);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public bool HasUnsavedChanges(StudioProjectSessionData session)
        {
            ThrowIfDisposed();
            _ioGate.Wait();
            try
            {
                ThrowIfDisposed();
                EnsureCurrentSession(session);
                return _session.HasUnsavedChanges;
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <inheritdoc />
        public Task<StudioProjectSessionData> CreateNewAsync(CancellationToken cancellationToken)
        {
            return RunAsync(() => CreateNewCore(cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task<StudioProjectSessionData> OpenAsync(string path, CancellationToken cancellationToken)
        {
            return RunAsync(() => OpenCore(path, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task<StudioProjectSessionData> ImportLegacyJsonAsync(string path, CancellationToken cancellationToken)
        {
            return RunAsync(() => ImportLegacyJsonCore(path, cancellationToken), cancellationToken);
        }

        /// <inheritdoc />
        public Task<StudioProjectSessionData> SaveAsync(StudioProjectSessionData session, string nativePath, CancellationToken cancellationToken)
        {
            return RunAsync(() => SaveCore(session, nativePath, cancellationToken), cancellationToken);
        }

        /// <summary>释放当前内核会话及其持有的 .VY 解压资源根；重复调用安全，等待在途工程 I/O 完成后释放。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _ioGate.Wait();
            try
            {
                _current = null;
                ProjectSession<JObject> session = _session;
                _session = null;
                if (session != null)
                {
                    session.Dispose();
                }
            }
            finally
            {
                _ioGate.Release();
            }
        }

        /// <summary>
        /// 异步统一入口：先串行取得门锁（支持取消等待），再经 <see cref="Task.Run(Func{StudioProjectSessionData})"/>
        /// 把解包/升级/压缩/哈希等重 I/O 移出 UI 线程；任何取消或失败都在核心方法内释放试探会话后再回传。
        /// </summary>
        private async Task<StudioProjectSessionData> RunAsync(
            Func<StudioProjectSessionData> operation,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            await EnterGateAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                cancellationToken.ThrowIfCancellationRequested();
                return await Task.Run(operation).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        private async Task EnterGateAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
            {
                if (ex.GetType() != typeof(OperationCanceledException))
                {
                    throw new OperationCanceledException("工程操作已取消。", ex, cancellationToken);
                }

                throw;
            }
        }

        private StudioProjectSessionData CreateNewCore(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectSession<JObject> tentative = CreateTentativeSession();
            bool adopted = false;
            try
            {
                OperationResult created = tentative.New(DefaultFlowName);
                if (!created.IsSuccess)
                {
                    throw ToException(created, "新建工程失败");
                }

                cancellationToken.ThrowIfCancellationRequested();
                ProjectDocument<JObject> document = tentative.Document;
                var data = new StudioProjectSessionData(
                    document,
                    StudioProjectOrigin.New,
                    nativePath: null,
                    sourcePath: null,
                    sourceSchemaVersion: 0,
                    resourceRoot: tentative.ResourceRoot);
                adopted = true;
                return SwapTo(tentative, data);
            }
            finally
            {
                if (!adopted)
                {
                    tentative.Dispose();
                }
            }
        }

        private StudioProjectSessionData OpenCore(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new StudioProjectException("SESSION_PATH_INVALID", "工程文件路径不能为空。");
            }

            string fullPath = ResolveFullPath(path, "工程文件路径");

            bool isPackage = ProjectPackageFormat.IsPackageExtension(fullPath);
            bool isLegacyJson = ProjectPackageFormat.IsLegacyJsonExtension(fullPath);
            if (!isPackage && !isLegacyJson)
            {
                throw new StudioProjectException(
                    "PROJECT_FORMAT_UNSUPPORTED",
                    "不支持的工程文件类型：" + fullPath + "（支持 " + NativeExtension + " 单文件工程与旧版 *.rvproj.json 工程）。");
            }

            return OpenWithSessionCore(
                fullPath,
                isPackage ? StudioProjectOrigin.NativePackage : StudioProjectOrigin.LegacyJsonImport,
                cancellationToken);
        }

        private StudioProjectSessionData ImportLegacyJsonCore(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new StudioProjectException("SESSION_PATH_INVALID", "旧工程文件路径不能为空。");
            }

            string fullPath = ResolveFullPath(path, "旧工程文件路径");

            if (!ProjectPackageFormat.IsLegacyJsonExtension(fullPath))
            {
                throw new StudioProjectException(
                    "PROJECT_FORMAT_UNSUPPORTED",
                    "仅支持导入旧版 *.rvproj.json 工程文件：" + fullPath);
            }

            return OpenWithSessionCore(fullPath, StudioProjectOrigin.LegacyJsonImport, cancellationToken);
        }

        private StudioProjectSessionData SaveCore(
            StudioProjectSessionData session,
            string nativePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureCurrentSession(session);

            if (session.IsReadOnlyProtected)
            {
                throw new StudioProjectException(
                    ReadOnlyProtectedErrorCode,
                    "当前工程处于只读保护，禁止保存：" + session.ProtectionReason);
            }

            if (string.IsNullOrWhiteSpace(nativePath))
            {
                throw new StudioProjectException("SESSION_PATH_INVALID", "保存路径不能为空。");
            }

            string fullPath = ResolveFullPath(nativePath, "保存路径");

            if (!ProjectPackageFormat.IsPackageExtension(fullPath))
            {
                throw new StudioProjectException(
                    "PROJECT_SAVE_EXTENSION",
                    "工程保存必须使用单文件扩展名 " + NativeExtension + "：" + fullPath);
            }

            if (session.Origin == StudioProjectOrigin.LegacyJsonImport
                && !string.IsNullOrEmpty(session.SourcePath)
                && string.Equals(Path.GetFullPath(session.SourcePath), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new StudioProjectSaveRequiresSaveAsException(
                    "旧工程来源文件只读，禁止覆盖原件，请另存为新的 " + NativeExtension + " 文件：" + fullPath,
                    fullPath);
            }

            cancellationToken.ThrowIfCancellationRequested();

            string currentFilePath = _session.FilePath;
            bool sameNativeTarget = !string.IsNullOrWhiteSpace(currentFilePath)
                && ProjectPackageFormat.IsPackageExtension(currentFilePath)
                && string.Equals(Path.GetFullPath(currentFilePath), fullPath, StringComparison.OrdinalIgnoreCase);

            OperationResult saved = sameNativeTarget ? _session.Save() : _session.SaveAs(fullPath);
            if (!saved.IsSuccess)
            {
                if (string.Equals(saved.ErrorCode, ProjectSessionErrorCodes.SaveRequiresSaveAs, StringComparison.Ordinal))
                {
                    throw new StudioProjectSaveRequiresSaveAsException(saved.Message, fullPath);
                }

                throw ToException(saved, "保存工程失败");
            }

            // 内核原子落盘保证临时文件清理或临时文件刷新后原子替换，不会留半成品、不会破坏既有目标；
            // 若在落盘期间收到取消，则回传取消异常且不提交新的会话元数据（会话引用与原件仍保持一致可用）。
            cancellationToken.ThrowIfCancellationRequested();

            string effectivePath = string.IsNullOrWhiteSpace(_session.FilePath) ? fullPath : _session.FilePath;
            _current = _current.WithSaved(effectivePath, _session.ResourceRoot);
            return _current;
        }

        private StudioProjectSessionData OpenWithSessionCore(
            string fullPath,
            StudioProjectOrigin origin,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProjectSession<JObject> tentative = CreateTentativeSession();
            bool adopted = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                OperationResult opened = tentative.Open(fullPath);
                if (!opened.IsSuccess)
                {
                    throw ToException(opened, "打开工程失败");
                }

                cancellationToken.ThrowIfCancellationRequested();

                ProjectDocument<JObject> document = tentative.Document;
                int sourceVersion = document.SourceSchemaVersion > 0 ? document.SourceSchemaVersion : document.SchemaVersion;

                string protectionReason;
                bool isProtected = HasUnrecognizedDomainData(
                    document,
                    origin == StudioProjectOrigin.NativePackage ? tentative.ResourceRoot : null,
                    out protectionReason);
                if (!isProtected)
                {
                    if (document.SchemaVersion != ProjectJson.NodeIdentitySchemaVersion)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        OperationResult upgraded = tentative.UpgradeToNodeIdentity();
                        if (!upgraded.IsSuccess)
                        {
                            throw ToException(upgraded, "升级到节点 ID 模式（v3）失败");
                        }
                    }

                    ValidateLayoutExtension(document, fullPath);
                }

                cancellationToken.ThrowIfCancellationRequested();

                var data = new StudioProjectSessionData(
                    document,
                    origin,
                    nativePath: origin == StudioProjectOrigin.NativePackage ? fullPath : null,
                    sourcePath: fullPath,
                    sourceSchemaVersion: sourceVersion,
                    isReadOnlyProtected: isProtected,
                    protectionReason: protectionReason,
                    resourceRoot: tentative.ResourceRoot);
                adopted = true;
                return SwapTo(tentative, data);
            }
            finally
            {
                if (!adopted)
                {
                    tentative.Dispose();
                }
            }
        }

        private static string ResolveFullPath(string path, string label)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new StudioProjectException("SESSION_PATH_INVALID", label + "无效：" + path + "：" + ex.Message, ex);
            }
        }

        private StudioProjectSessionData SwapTo(ProjectSession<JObject> tentative, StudioProjectSessionData data)
        {
            ProjectSession<JObject> previous = _session;
            _session = tentative;
            _current = data;
            if (previous != null)
            {
                previous.Dispose();
            }

            return data;
        }

        private ProjectSession<JObject> CreateTentativeSession()
        {
            return new ProjectSession<JObject>(_options, _packageExtensions);
        }

        private void EnsureCurrentSession(StudioProjectSessionData session)
        {
            if (session == null)
            {
                throw new ArgumentNullException(nameof(session));
            }

            if (_session == null || !ReferenceEquals(session, _current))
            {
                throw new StudioProjectException("PROJECT_SESSION_STALE", "会话已切换或关闭，拒绝操作旧的工程引用。");
            }
        }

        /// <summary>
        /// 识别未安装扩展时无法确保无损往返的领域数据：
        /// 1) 未内置工具（如 6418 的 ScrewResult）或非空工站数据；
        /// 2) 顶层 extensions 中除 studio.layout 与 studio.comms 之外的未知扩展键——Studio 不识别其语义，升级时无法改写其中的节点引用，
        ///    另存时也无法调用对应扩展收集其关联资源；
        /// 3) 打开 .VY 时资源根内存在节点/标定/已装扩展之外的文件——Studio 另存只会按已知引用重新收集资源，
        ///    这些文件会被静默丢弃。
        /// 命中任意一项时只允许只读查看，避免破坏引用或丢失随包资源。
        /// </summary>
        private bool HasUnrecognizedDomainData(ProjectDocument<JObject> document, string packageResourceRoot, out string reason)
        {
            reason = string.Empty;
            if (document == null)
            {
                return false;
            }

            bool hasStationData = false;
            var unknownTools = new List<string>();
            if (document.Flows != null)
            {
                foreach (ProjectFlow<JObject> flow in document.Flows)
                {
                    if (flow == null)
                    {
                        continue;
                    }

                    if (flow.Station != null && flow.Station.HasValues)
                    {
                        hasStationData = true;
                    }

                    if (flow.Nodes == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                    {
                        if (node == null || string.IsNullOrEmpty(node.ToolTypeId))
                        {
                            continue;
                        }

                        if (!IsBuiltInTool(node.ToolTypeId) && !unknownTools.Contains(node.ToolTypeId))
                        {
                            unknownTools.Add(node.ToolTypeId);
                        }
                    }
                }
            }

            List<string> unknownExtensionKeys = CollectUnknownExtensionKeys(document);
            List<string> unownedResources = packageResourceRoot == null
                ? new List<string>()
                : FindUnownedPackageResources(document, packageResourceRoot);

            if (!hasStationData && unknownTools.Count == 0 && unknownExtensionKeys.Count == 0 && unownedResources.Count == 0)
            {
                return false;
            }

            var parts = new List<string>();
            if (unknownTools.Count > 0)
            {
                parts.Add("未识别工具：" + string.Join("、", unknownTools));
            }

            if (hasStationData)
            {
                parts.Add("含工站数据");
            }

            if (unknownExtensionKeys.Count > 0)
            {
                parts.Add("未知顶层扩展键：" + string.Join("、", unknownExtensionKeys));
            }

            if (unownedResources.Count > 0)
            {
                parts.Add("Studio 无法重新收集的随包资源：" + string.Join("、", unownedResources));
            }

            reason = "检测到未安装扩展的数据（" + string.Join("；", parts)
                + "）。当前仅允许安全查看，已禁止升级、编辑与保存，以免破坏引用或丢失随包资源；请安装对应扩展或使用旧版工具处理。";
            return true;
        }

        /// <summary>收集顶层 extensions 中 Studio 不认识的扩展键（仅 studio.layout 与 studio.comms 属于 Studio 已知边界）。</summary>
        private static List<string> CollectUnknownExtensionKeys(ProjectDocument<JObject> document)
        {
            var keys = new List<string>();
            if (document.Extensions == null)
            {
                return keys;
            }

            foreach (string key in document.Extensions.Keys)
            {
                if (!StudioKnownExtensionKeys.IsKnownStudioKey(key))
                {
                    keys.Add(key);
                }
            }

            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        /// <summary>
        /// 核对 .VY 解压资源根中的文件能否被 Studio 另存时按已知引用完整重新收集（节点 ModelPath、
        /// 标定 resource/resources、已安装包扩展登记的引用）；把工程正文外未被覆盖的文件列为不可回收资源。
        /// </summary>
        private List<string> FindUnownedPackageResources(ProjectDocument<JObject> document, string packageResourceRoot)
        {
            var unowned = new List<string>();
            if (string.IsNullOrWhiteSpace(packageResourceRoot) || !Directory.Exists(packageResourceRoot))
            {
                return unowned;
            }

            HashSet<string> owned = CollectKnownResourcePaths(document);
            if (owned == null)
            {
                unowned.Add("（已安装扩展无法给出资源清单）");
                return unowned;
            }

            string root;
            string[] files;
            try
            {
                root = Path.GetFullPath(packageResourceRoot);
                files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PathTooLongException || ex is ArgumentException)
            {
                // 无法列出资源根时按最保守方式只读保护，避免另存丢失无法核对的资源。
                unowned.Add("（无法核对资源根：" + ex.Message + "）");
                return unowned;
            }

            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (string file in files)
            {
                string full;
                try
                {
                    full = Path.GetFullPath(file);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                    unowned.Add("（资源路径无法解析：" + file + "）");
                    continue;
                }

                if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relative = full.Substring(rootPrefix.Length).Replace('\\', '/');
                if (string.Equals(relative, ProjectPackageFormat.ProjectEntryName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!owned.Contains(relative))
                {
                    unowned.Add(relative);
                }
            }

            unowned.Sort(StringComparer.Ordinal);
            return unowned;
        }

        /// <summary>
        /// 与工程包写入器相同的已知资源引用口径：节点 ModelPath、标定 resource/resources 与已注入扩展登记的引用。
        /// 返回 null 表示已安装扩展无法给出资源清单，调用方按无法核对处理。
        /// </summary>
        private HashSet<string> CollectKnownResourcePaths(ProjectDocument<JObject> document)
        {
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (document == null)
            {
                return owned;
            }

            if (document.Flows != null)
            {
                foreach (ProjectFlow<JObject> flow in document.Flows)
                {
                    if (flow == null || flow.Nodes == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                    {
                        if (node != null && !string.IsNullOrEmpty(node.ModelPath))
                        {
                            owned.Add(NormalizeResourcePath(node.ModelPath));
                        }
                    }
                }
            }

            if (document.Calibrations != null)
            {
                foreach (ProjectCalibrationConfig calibration in document.Calibrations)
                {
                    JObject data = calibration != null ? calibration.Data : null;
                    if (data == null)
                    {
                        continue;
                    }

                    JToken single = data["resource"];
                    if (single != null && single.Type == JTokenType.String)
                    {
                        owned.Add(NormalizeResourcePath(single.Value<string>()));
                    }

                    JArray multiple = data["resources"] as JArray;
                    if (multiple != null)
                    {
                        foreach (JToken item in multiple)
                        {
                            if (item != null && item.Type == JTokenType.String)
                            {
                                owned.Add(NormalizeResourcePath(item.Value<string>()));
                            }
                        }
                    }
                }
            }

            if (_packageExtensions.Count > 0)
            {
                var collector = new ProjectPackageResourceCollector();
                try
                {
                    foreach (IProjectPackageExtension extension in _packageExtensions)
                    {
                        extension.CollectResources(document, collector);
                    }
                }
                catch (Exception ex) when (ex is ProjectPackageException || ex is InvalidDataException)
                {
                    return null;
                }

                foreach (ProjectPackageResourceReference reference in collector.References)
                {
                    owned.Add(NormalizeResourcePath(reference.Path));
                }
            }

            return owned;
        }

        private static string NormalizeResourcePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/');
        }

        private static bool IsBuiltInTool(string toolTypeId)
        {
            IReadOnlyList<string> builtIn = ToolTypeIds.BuiltInToolIds;
            for (int i = 0; i < builtIn.Count; i++)
            {
                if (string.Equals(builtIn[i], toolTypeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>v3 工程加载即校验布局扩展结构与数值边界；布局损坏显式失败，不加载半个工程。</summary>
        private static void ValidateLayoutExtension(ProjectDocument<JObject> document, string sourcePath)
        {
            try
            {
                foreach (ProjectFlow<JObject> flow in document.Flows)
                {
                    StudioLayoutService.TryGetViewport(document, flow.Name, out _);
                    if (flow.Nodes == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                    {
                        if (!string.IsNullOrEmpty(node.Id))
                        {
                            StudioLayoutService.TryGetNodeLayout(document, flow.Name, node.Id, out _);
                        }
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                throw new StudioProjectException(
                    "PROJECT_LAYOUT_INVALID",
                    "工程布局扩展（studio.layout）无效（" + sourcePath + "）：" + ex.Message,
                    ex);
            }
        }

        private static StudioProjectException ToException(OperationResult result, string context)
        {
            string code = string.IsNullOrWhiteSpace(result.ErrorCode) ? "PROJECT_ERROR" : result.ErrorCode;
            string message = string.IsNullOrWhiteSpace(result.Message) ? code : result.Message;
            return new StudioProjectException(code, context + "：" + message);
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(StudioProjectSessionGateway));
            }
        }
    }
}
