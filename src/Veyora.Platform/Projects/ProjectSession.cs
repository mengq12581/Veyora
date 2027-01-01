using System;
using System.Collections.Generic;
using System.IO;

using Veyora.Core;
using Veyora.Flow;

namespace Veyora.Platform.Projects
{
    /// <summary>工程师端工程会话入口的稳定错误码。</summary>
    public static class ProjectSessionErrorCodes
    {
        /// <summary>当前会话没有打开的工程。</summary>
        public const string NotOpen = "SESSION_NOT_OPEN";

        /// <summary>工程路径为空或格式非法。</summary>
        public const string PathInvalid = "SESSION_PATH_INVALID";

        /// <summary>当前文件没有保存路径（新建后必须先另存）。</summary>
        public const string SavePathRequired = "PROJECT_SAVE_PATH_REQUIRED";

        /// <summary>流程名称为空。</summary>
        public const string FlowNameInvalid = "PROJECT_FLOW_NAME_INVALID";

        /// <summary>不支持的工程文件扩展名。</summary>
        public const string FormatUnsupported = "PROJECT_FORMAT_UNSUPPORTED";

        /// <summary>旧 .RV 工程只能通过离线迁移工具转换。</summary>
        public const string LegacyFormatUnsupported = "PROJECT_LEGACY_FORMAT_UNSUPPORTED";

        /// <summary>打开文件时的系统 IO 失败。</summary>
        public const string OpenFailed = "PROJECT_OPEN_FAILED";

        /// <summary>工程文件内容不符合当前契约。</summary>
        public const string OpenInvalid = "PROJECT_OPEN_INVALID";

        /// <summary>保存文件时的系统 IO 失败。</summary>
        public const string SaveFailed = "PROJECT_SAVE_FAILED";

        /// <summary>保存前校验失败。</summary>
        public const string SaveValidationFailed = "PROJECT_SAVE_VALIDATION_FAILED";

        /// <summary>旧来源工程必须另存为新文件，禁止覆盖原件。</summary>
        public const string SaveRequiresSaveAs = "PROJECT_SAVE_REQUIRES_SAVE_AS";

        /// <summary>目标文件被其他进程独占锁定。</summary>
        public const string FileLocked = "PROJECT_FILE_LOCKED";

        /// <summary>内存升级到节点 ID 模式失败（文档保持升级前状态）。</summary>
        public const string UpgradeInvalid = "PROJECT_UPGRADE_INVALID";
    }

    /// <summary>
    /// 工程师端可复用的工程会话入口：统一处理新建、打开、保存、另存，兼容 .vy 单文件包与旧 .rvproj.json。
    /// 资源根约定：打开 .vy 时解压到会话独占的资源根（<see cref="OwnsResourceRoot"/> 为 true，关闭/释放时删除）；
    /// 打开 .rvproj.json 时资源根即工程文件所在目录（不归会话所有，不删除）；新建未落盘工程资源根为空。
    /// 任何打开或保存失败均不改动原文件与当前会话状态（文档对象、路径、资源根与脏状态保持原样）。
    /// </summary>
    public sealed class ProjectSession<TStation> : IDisposable
    {
        private readonly VyPackageOptions _options;
        private readonly List<IProjectPackageExtension> _extensions;

        private ProjectDocument<TStation> _document;
        private string _filePath;
        private string _resourceRoot;
        private bool _ownsResourceRoot;
        private string _savedJson;

        /// <summary>创建会话；可传入资源根/限额选项与工程包扩展层。</summary>
        public ProjectSession(VyPackageOptions options = null, IEnumerable<IProjectPackageExtension> extensions = null)
        {
            _options = options ?? new VyPackageOptions();
            _options.Validate();
            _extensions = new List<IProjectPackageExtension>();
            if (extensions != null)
            {
                foreach (IProjectPackageExtension extension in extensions)
                {
                    if (extension != null)
                    {
                        _extensions.Add(extension);
                    }
                }
            }
        }

        /// <summary>当前打开的工程文档；未打开时为 null。</summary>
        public ProjectDocument<TStation> Document
        {
            get { return _document; }
        }

        /// <summary>当前工程文件完整路径；新建未落盘或已关闭时为 null。</summary>
        public string FilePath
        {
            get { return _filePath; }
        }

        /// <summary>当前工程相对资源（models/、calibrations/ 等）的基准目录；新建未落盘时为 null。</summary>
        public string ResourceRoot
        {
            get { return _resourceRoot; }
        }

        /// <summary>资源根是否由本会话持有并在关闭/释放时删除（仅打开 .vy 解压出的目录为 true）。</summary>
        public bool OwnsResourceRoot
        {
            get { return _ownsResourceRoot; }
        }

        /// <summary>当前是否有打开的工程。</summary>
        public bool IsOpen
        {
            get { return _document != null; }
        }

        /// <summary>当前文档相对上次打开/新建/保存基线是否有未保存改动；无法序列化的非法文档视为有改动。</summary>
        public bool HasUnsavedChanges
        {
            get
            {
                if (_document == null || _savedJson == null)
                {
                    return _document != null;
                }

                try
                {
                    return !string.Equals(_savedJson, ProjectJson.Write(_document), StringComparison.Ordinal);
                }
                catch (InvalidDataException)
                {
                    return true;
                }
            }
        }

        /// <summary>对当前位置执行“保存”是否被旧来源保护规则拒绝（v1 原件或 v2 升级 v3 覆盖同一 .rvproj.json）。</summary>
        public bool RequiresSaveAs
        {
            get
            {
                if (_document == null || string.IsNullOrWhiteSpace(_filePath) || !ProjectPackageFormat.IsLegacyJsonExtension(_filePath)
                    || string.IsNullOrWhiteSpace(_document.SourcePath))
                {
                    return false;
                }

                string sourceFull;
                string targetFull;
                try
                {
                    sourceFull = Path.GetFullPath(_document.SourcePath);
                    targetFull = Path.GetFullPath(_filePath);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
                {
                    return false;
                }

                if (!string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return _document.SourceSchemaVersion == 1
                    || (_document.SourceSchemaVersion == 2 && _document.SchemaVersion == ProjectJson.NodeIdentitySchemaVersion);
            }
        }

        /// <summary>新建一个节点 ID 模式（schemaVersion 3）的单流程空工程；会释放旧会话资源根。</summary>
        public OperationResult New(string flowName = "流程0")
        {
            if (string.IsNullOrWhiteSpace(flowName))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.FlowNameInvalid, "流程名称不能为空。");
            }

            ProjectDocument<TStation> document = ProjectJson.CreateNodeIdentityDocument<TStation>();
            document.Flows.Add(new ProjectFlow<TStation> { Name = flowName });
            string baseline;
            try
            {
                baseline = ProjectJson.Write(document);
            }
            catch (InvalidDataException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.SaveValidationFailed, "新建工程校验失败：" + ex.Message);
            }

            ReleaseCurrentResourceRoot();
            _document = document;
            _filePath = null;
            _resourceRoot = null;
            _ownsResourceRoot = false;
            _savedJson = baseline;
            return OperationResult.Ok();
        }

        /// <summary>
        /// 打开 .vy 工程包或 .rvproj.json 工程；失败时当前会话状态与文件保持原样，不遗留解压目录。
        /// 旧 .RV 仅允许离线迁移，显式拒绝。
        /// </summary>
        public OperationResult Open(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "工程路径不能为空。");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "工程路径无效：" + ex.Message);
            }

            if (ProjectPackageFormat.IsPackageExtension(fullPath))
            {
                return OpenPackage(fullPath);
            }

            if (ProjectPackageFormat.IsLegacyJsonExtension(fullPath))
            {
                return OpenLegacyJson(fullPath);
            }

            if (fullPath.EndsWith(".rv", StringComparison.OrdinalIgnoreCase))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.LegacyFormatUnsupported,
                    "旧 .RV 工程仅支持离线迁移工具转换，不能直接打开：" + fullPath);
            }

            return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.FormatUnsupported,
                "不支持的工程格式：" + fullPath + "（仅支持 .vy 工程包与 .rvproj.json 工程）");
        }

        /// <summary>保存到当前文件路径；旧来源覆盖限制返回 <see cref="ProjectSessionErrorCodes.SaveRequiresSaveAs"/>。</summary>
        public OperationResult Save()
        {
            if (_document == null)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.NotOpen, "当前没有打开的工程。");
            }

            if (string.IsNullOrWhiteSpace(_filePath))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.SavePathRequired, "新建工程尚未指定保存路径，请使用另存为。");
            }

            return SaveTo(_filePath, null);
        }

        /// <summary>
        /// 另存到目标路径（.vy 或 .rvproj.json）；保存 .vy 时用当前资源根（或显式传入的源资源目录）收集被引用资源。
        /// 失败时目标原件、当前文档、路径与资源根均保持不变。
        /// </summary>
        public OperationResult SaveAs(string path, string sourceBaseDirectory = null)
        {
            if (_document == null)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.NotOpen, "当前没有打开的工程。");
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "另存路径不能为空。");
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "另存路径无效：" + ex.Message);
            }

            if (!ProjectPackageFormat.IsPackageExtension(fullPath) && !ProjectPackageFormat.IsLegacyJsonExtension(fullPath))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.FormatUnsupported,
                    "仅支持另存为 .vy 工程包或 .rvproj.json 工程：" + fullPath);
            }

            return SaveTo(fullPath, sourceBaseDirectory);
        }

        /// <summary>在内存中把当前工程升级到节点 ID 模式（schemaVersion 3），不触碰任何磁盘文件；失败零部分修改。</summary>
        public OperationResult UpgradeToNodeIdentity(IEnumerable<IProjectReferenceExtension> extensions = null)
        {
            if (_document == null)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.NotOpen, "当前没有打开的工程。");
            }

            try
            {
                ProjectIdentityMigration.Upgrade(_document, extensions);
                return OperationResult.Ok();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.UpgradeInvalid, "升级到节点 ID 模式失败：" + ex.Message);
            }
        }

        /// <summary>关闭当前工程并释放会话持有的资源根；不删除非会话持有的原工程目录。</summary>
        public void Close()
        {
            ReleaseCurrentResourceRoot();
            _document = null;
            _filePath = null;
            _resourceRoot = null;
            _ownsResourceRoot = false;
            _savedJson = null;
        }

        /// <summary>释放会话持有的资源根；重复调用安全。</summary>
        public void Dispose()
        {
            Close();
        }

        private OperationResult OpenPackage(string fullPath)
        {
            LoadedVyPackage loaded = null;
            try
            {
                loaded = VyPackageReader.Open(fullPath, _options);
                ProjectDocument<TStation> document;
                try
                {
                    document = ProjectJson.Read<TStation>(loaded.ProjectJson);
                }
                catch (InvalidDataException ex)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程包内工程正文无效：" + ex.Message, ex);
                }

                ValidateExtensions(document, ProjectPackageDocumentSource.Package);
                string baseline;
                try
                {
                    baseline = ProjectJson.Write(document);
                }
                catch (InvalidDataException ex)
                {
                    throw new ProjectPackageException(ProjectPackageErrorCodes.Corrupt, "工程包内工程正文无法序列化：" + ex.Message, ex);
                }

                ReleaseCurrentResourceRoot();
                _document = document;
                _filePath = fullPath;
                _resourceRoot = loaded.ResourceRoot;
                _ownsResourceRoot = true;
                _savedJson = baseline;
                loaded = null;
                return OperationResult.Ok();
            }
            catch (ProjectPackageException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ex.ErrorCode, ex.DetailMessage);
            }
            catch (InvalidDataException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectPackageErrorCodes.Corrupt, "工程包内容无效：" + ex.Message);
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                return FailIo(ex, true);
            }
            finally
            {
                if (loaded != null)
                {
                    loaded.Dispose();
                }
            }
        }

        private OperationResult OpenLegacyJson(string fullPath)
        {
            try
            {
                ProjectDocument<TStation> document = ProjectJson.ReadFile<TStation>(fullPath);
                ValidateExtensions(document, ProjectPackageDocumentSource.LegacyJson);
                string baseline = ProjectJson.Write(document);
                ReleaseCurrentResourceRoot();
                _document = document;
                _filePath = fullPath;
                _resourceRoot = Path.GetDirectoryName(fullPath);
                _ownsResourceRoot = false;
                _savedJson = baseline;
                return OperationResult.Ok();
            }
            catch (ProjectPackageException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ex.ErrorCode, ex.DetailMessage);
            }
            catch (InvalidDataException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.OpenInvalid, "工程文件无效：" + ex.Message);
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                return FailIo(ex, true);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "工程路径无效：" + ex.Message);
            }
        }

        private OperationResult SaveTo(string targetPath, string sourceBaseDirectory)
        {
            if (ProjectPackageFormat.IsPackageExtension(targetPath))
            {
                return SavePackage(targetPath, sourceBaseDirectory);
            }

            return SaveLegacyJson(targetPath);
        }

        private OperationResult SavePackage(string targetPath, string sourceBaseDirectory)
        {
            string baseDirectory = string.IsNullOrWhiteSpace(sourceBaseDirectory) ? _resourceRoot : sourceBaseDirectory;
            LoadedVyPackage stagedRoot = null;
            try
            {
                byte[] packageBytes = VyPackageWriter.Build(_document, baseDirectory, _options, _extensions);
                string baseline = ProjectJson.Write(_document);
                bool reusesOwnedRoot = _ownsResourceRoot
                    && !string.IsNullOrWhiteSpace(_resourceRoot)
                    && !string.IsNullOrWhiteSpace(baseDirectory)
                    && SamePath(baseDirectory, _resourceRoot);
                if (!reusesOwnedRoot)
                {
                    // 另存前先把新包解压到会话自持的独立资源根：之后源目录/源副本删除也不影响当前会话继续保存与使用资源。
                    // 暂存根在失败时由 finally 释放，保证不触碰原目标与原会话状态。
                    stagedRoot = VyPackageReader.OpenBytes(packageBytes, _options, targetPath);
                }

                VyPackageWriter.WriteBytes(targetPath, packageBytes);

                string previousRoot = _resourceRoot;
                bool previousOwned = _ownsResourceRoot;
                if (stagedRoot != null)
                {
                    _resourceRoot = stagedRoot.ResourceRoot;
                    _ownsResourceRoot = true;
                    stagedRoot = null;
                    if (previousOwned && !string.IsNullOrWhiteSpace(previousRoot) && !SamePath(previousRoot, _resourceRoot))
                    {
                        LoadedVyPackage.DeleteDirectoryQuietly(previousRoot);
                    }
                }

                _filePath = targetPath;
                _savedJson = baseline;
                return OperationResult.Ok();
            }
            catch (ProjectPackageException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ex.ErrorCode, ex.DetailMessage);
            }
            catch (InvalidDataException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.SaveValidationFailed, "工程校验失败：" + ex.Message);
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                return FailIo(ex, false);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "工程包路径无效：" + ex.Message);
            }
            finally
            {
                if (stagedRoot != null)
                {
                    stagedRoot.Dispose();
                }
            }
        }

        private static bool SamePath(string left, string right)
        {
            try
            {
                return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }
        }

        private OperationResult SaveLegacyJson(string targetPath)
        {
            try
            {
                ProjectJson.WriteFile(targetPath, _document);
                string baseline = ProjectJson.Write(_document);
                ReleaseCurrentResourceRoot();
                _filePath = targetPath;
                _resourceRoot = Path.GetDirectoryName(targetPath);
                _ownsResourceRoot = false;
                _savedJson = baseline;
                return OperationResult.Ok();
            }
            catch (ProjectSaveRequiresSaveAsException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.SaveRequiresSaveAs, ex.Message);
            }
            catch (InvalidDataException ex)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.SaveValidationFailed, "工程校验失败：" + ex.Message);
            }
            catch (Exception ex) when (IsIoFailure(ex))
            {
                return FailIo(ex, false);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return Fail(OperationFailureKind.ValidationError, ProjectSessionErrorCodes.PathInvalid, "工程路径无效：" + ex.Message);
            }
        }

        private void ValidateExtensions(ProjectDocument<TStation> document, ProjectPackageDocumentSource source)
        {
            ProjectPackageExtensionValidator.Validate(_extensions, document, source);
        }

        private void ReleaseCurrentResourceRoot()
        {
            if (_ownsResourceRoot && !string.IsNullOrWhiteSpace(_resourceRoot))
            {
                LoadedVyPackage.DeleteDirectoryQuietly(_resourceRoot);
            }

            _resourceRoot = null;
            _ownsResourceRoot = false;
        }

        private static bool IsIoFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException;
        }

        private static OperationResult FailIo(Exception ex, bool opening)
        {
            IOException io = ex as IOException;
            string code;
            if (io != null && ProjectPackagePath.IsLocked(io))
            {
                code = ProjectSessionErrorCodes.FileLocked;
            }
            else
            {
                code = opening ? ProjectSessionErrorCodes.OpenFailed : ProjectSessionErrorCodes.SaveFailed;
            }

            return Fail(OperationFailureKind.DeviceFault, code, (opening ? "打开工程失败：" : "保存工程失败：") + ex.Message);
        }

        private static OperationResult Fail(OperationFailureKind kind, string code, string message)
        {
            return OperationResult.Fail(kind, code, string.IsNullOrWhiteSpace(message) ? code : message);
        }
    }
}
