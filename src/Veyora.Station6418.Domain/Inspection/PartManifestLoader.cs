using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;

using Veyora.Core;

namespace Veyora.Station6418.Domain.Inspection
{
    /// <summary>
    /// 单个点位与清单图像路径绑定后的不可变条目。
    /// </summary>
    public sealed class PartManifestEntry
    {
        /// <summary>
        /// 初始化清单条目。
        /// </summary>
        public PartManifestEntry(
            string holeKey,
            HolePoint point,
            string requestId,
            string preImagePath,
            string postImagePath)
        {
            HoleKey = holeKey ?? string.Empty;
            Point = point ?? throw new ArgumentNullException(nameof(point));
            RequestId = requestId;
            PreImagePath = preImagePath ?? string.Empty;
            PostImagePath = postImagePath ?? string.Empty;
        }

        /// <summary>孔位联合键（如 "A/01"，保留前导零）。</summary>
        public string HoleKey { get; }

        /// <summary>配方孔位定义。</summary>
        public HolePoint Point { get; }

        /// <summary>清单请求号；缺失请求时为 null。</summary>
        public string RequestId { get; }

        /// <summary>解析后的锁前图像完整路径；缺失请求时为空。</summary>
        public string PreImagePath { get; }

        /// <summary>解析后的锁后图像完整路径；缺失请求时为空。</summary>
        public string PostImagePath { get; }
    }

    /// <summary>
    /// 校验并装载完成的单件检测清单（按配方点表顺序排列，不受 TSV 行序倒序影响）。
    /// </summary>
    public sealed class LoadedPartManifest
    {
        /// <summary>
        /// 初始化已装载清单。
        /// </summary>
        public LoadedPartManifest(
            string manifestPath,
            string carrierId,
            string partSerial,
            IReadOnlyList<PartManifestEntry> entries)
        {
            ManifestPath = manifestPath ?? string.Empty;
            CarrierId = carrierId ?? string.Empty;
            PartSerial = partSerial ?? string.Empty;
            Entries = entries ?? new ReadOnlyCollection<PartManifestEntry>(new List<PartManifestEntry>());
        }

        public string ManifestPath { get; }

        public string CarrierId { get; }

        public string PartSerial { get; }

        public IReadOnlyList<PartManifestEntry> Entries { get; }
    }

    /// <summary>
    /// 6418 配方点表校验与 TSV 清单装载器：
    /// 固定 7 列表头、保留前导零联合键 "Face/Hole"、拒绝混入他件/表外孔/重复孔/重复请求/重复图路径。
    /// </summary>
    public static class PartManifestLoader
    {
        /// <summary>固定 TSV 清单表头。</summary>
        public const string ExpectedHeader = "carrier\tserial\tface\thole\trequest\tbefore\tafter";

        private static readonly char[] ForbiddenKeyChars = new[] { '/', ',', '\t', '\r', '\n' };

        /// <summary>
        /// 构造并校验 "Face/Hole" 联合键，保留前导零（如 "A/01" != "A/1"）。
        /// </summary>
        public static OperationResult<string> BuildHoleKey(string face, string hole)
        {
            if (IsInvalidKeyPart(face) || IsInvalidKeyPart(hole))
            {
                return OperationResult<string>.Fail(
                    OperationFailureKind.ValidationError,
                    "MANIFEST_INVALID_KEY",
                    "面和孔号须非空且不含分隔符");
            }

            return OperationResult<string>.Ok(face + "/" + hole);
        }

        /// <summary>
        /// 校验配方产品名与版本唯一性。
        /// </summary>
        public static OperationResult ValidateRecipeNames(IEnumerable<PartRecipe> recipes)
        {
            if (recipes == null)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "RECIPE_LIST_NULL",
                    "配方集合为空。");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PartRecipe recipe in recipes)
            {
                if (recipe == null || string.IsNullOrWhiteSpace(recipe.ProductName) || string.IsNullOrWhiteSpace(recipe.Version))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "RECIPE_NAME_EMPTY",
                        "产品和版本不能为空");
                }

                string label = recipe.ProductName + " · " + recipe.Version;
                if (!seen.Add(label))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "RECIPE_NAME_DUPLICATE",
                        "产品和版本重复 " + label);
                }
            }

            return OperationResult.Ok();
        }

        /// <summary>
        /// 校验配方点表本身（非空、键合法且无重复、钉色合法、示教外圈合法）。
        /// </summary>
        public static OperationResult ValidatePoints(PartRecipe recipe)
        {
            if (recipe == null || recipe.Points == null || recipe.Points.Count == 0)
            {
                return OperationResult.Fail(
                    OperationFailureKind.ValidationError,
                    "MANIFEST_EMPTY_POINTS",
                    "点表为空");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < recipe.Points.Count; i++)
            {
                HolePoint point = recipe.Points[i];
                if (point == null)
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "MANIFEST_NULL_POINT",
                        "点表包含空孔位。");
                }

                OperationResult<string> keyResult = BuildHoleKey(point.Face, point.Hole);
                if (!keyResult.IsSuccess)
                {
                    return keyResult;
                }

                string key = keyResult.Value;
                if (!seen.Add(key))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "MANIFEST_DUPLICATE_POINT",
                        "点表重复 " + key);
                }

                if (!Enum.IsDefined(typeof(ScrewColor), point.Color))
                {
                    return OperationResult.Fail(
                        OperationFailureKind.ValidationError,
                        "MANIFEST_INVALID_COLOR",
                        "钉色无效 " + key);
                }

                if (point.Rim != null)
                {
                    OperationResult rimValid = Teaching.RimTeachingService.ValidateTaughtRim(point.Rim);
                    if (!rimValid.IsSuccess)
                    {
                        return rimValid;
                    }
                }
            }

            return OperationResult.Ok();
        }

        /// <summary>
        /// 装载并校验 TSV 清单，按配方点表顺序返回条目（TSV 行序任意/倒序均按 Face/Hole 精准匹配）。
        /// </summary>
        public static OperationResult<LoadedPartManifest> Load(
            PartRecipe recipe,
            string manifestPath,
            CancellationToken ct = default(CancellationToken))
        {
            if (ct.IsCancellationRequested)
            {
                return OperationResult<LoadedPartManifest>.Canceled("装载清单已取消。");
            }

            OperationResult pointsValidation = ValidatePoints(recipe);
            if (!pointsValidation.IsSuccess)
            {
                return OperationResult<LoadedPartManifest>.Fail(
                    pointsValidation.FailureKind,
                    pointsValidation.ErrorCode,
                    pointsValidation.Message);
            }

            if (string.IsNullOrWhiteSpace(manifestPath))
            {
                return OperationResult<LoadedPartManifest>.Fail(
                    OperationFailureKind.ValidationError,
                    "MANIFEST_PATH_EMPTY",
                    "清单路径为空。");
            }

            string fullManifestPath;
            try
            {
                fullManifestPath = Path.GetFullPath(manifestPath);
            }
            catch (Exception ex)
            {
                return OperationResult<LoadedPartManifest>.FromException(
                    ex,
                    "解析清单路径",
                    OperationFailureKind.ValidationError);
            }

            if (!File.Exists(fullManifestPath))
            {
                return OperationResult<LoadedPartManifest>.Fail(
                    OperationFailureKind.DeviceFault,
                    "MANIFEST_NOT_FOUND",
                    "清单文件不存在：" + fullManifestPath);
            }

            string manifestFolder = Path.GetDirectoryName(fullManifestPath) ?? string.Empty;
            var orderedKeys = new List<string>(recipe.Points.Count);
            var pointByKey = new Dictionary<string, HolePoint>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < recipe.Points.Count; i++)
            {
                HolePoint point = recipe.Points[i];
                string key = point.Face + "/" + point.Hole;
                orderedKeys.Add(key);
                pointByKey.Add(key, point);
            }

            var matchedRows = new Dictionary<string, ManifestRowData>(StringComparer.OrdinalIgnoreCase);
            var seenRequests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenFrames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string carrier = null;
            string serial = null;

            try
            {
                using (StreamReader reader = File.OpenText(fullManifestPath))
                {
                    string headerLine = reader.ReadLine();
                    if (!string.Equals(headerLine, ExpectedHeader, StringComparison.Ordinal))
                    {
                        return OperationResult<LoadedPartManifest>.Fail(
                            OperationFailureKind.ValidationError,
                            "MANIFEST_INVALID_HEADER",
                            "请检查清单表头");
                    }

                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return OperationResult<LoadedPartManifest>.Canceled("检测停止");
                        }

                        string[] fields = line.Split('\t');
                        if (fields.Length != 7 || HasInvalidColumn(fields))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_INVALID_COLUMNS",
                                "清单需七列且无空项");
                        }

                        if (serial == null)
                        {
                            carrier = fields[0];
                            serial = fields[1];
                        }
                        else if (!string.Equals(carrier, fields[0], StringComparison.Ordinal)
                            || !string.Equals(serial, fields[1], StringComparison.Ordinal))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_MIXED_PART",
                                "混入其他载具或工件");
                        }

                        OperationResult<string> keyResult = BuildHoleKey(fields[2], fields[3]);
                        if (!keyResult.IsSuccess)
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                keyResult.FailureKind,
                                keyResult.ErrorCode,
                                keyResult.Message);
                        }

                        string key = keyResult.Value;
                        if (!pointByKey.ContainsKey(key))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_UNKNOWN_HOLE",
                                "点表外孔位 " + key);
                        }

                        if (matchedRows.ContainsKey(key))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_DUPLICATE_HOLE",
                                "重复孔位 " + key);
                        }

                        if (!seenRequests.Add(fields[4]))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_DUPLICATE_REQUEST",
                                "重复请求 " + fields[4]);
                        }

                        string prePath = Path.GetFullPath(Path.Combine(manifestFolder, fields[5]));
                        string postPath = Path.GetFullPath(Path.Combine(manifestFolder, fields[6]));
                        if (!seenFrames.Add(prePath) || !seenFrames.Add(postPath))
                        {
                            return OperationResult<LoadedPartManifest>.Fail(
                                OperationFailureKind.ValidationError,
                                "MANIFEST_DUPLICATE_IMAGE",
                                "重复图像路径 " + key);
                        }

                        matchedRows.Add(key, new ManifestRowData(fields[4], prePath, postPath));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return OperationResult<LoadedPartManifest>.Canceled("检测停止");
            }
            catch (Exception ex)
            {
                return OperationResult<LoadedPartManifest>.FromException(
                    ex,
                    "读取清单文件 " + fullManifestPath,
                    OperationFailureKind.DeviceFault);
            }

            var entries = new List<PartManifestEntry>(orderedKeys.Count);
            for (int i = 0; i < orderedKeys.Count; i++)
            {
                string key = orderedKeys[i];
                HolePoint point = pointByKey[key];
                ManifestRowData row;
                if (matchedRows.TryGetValue(key, out row))
                {
                    entries.Add(new PartManifestEntry(key, point, row.RequestId, row.PreImagePath, row.PostImagePath));
                }
                else
                {
                    entries.Add(new PartManifestEntry(key, point, null, string.Empty, string.Empty));
                }
            }

            return OperationResult<LoadedPartManifest>.Ok(
                new LoadedPartManifest(
                    fullManifestPath,
                    carrier ?? string.Empty,
                    serial ?? string.Empty,
                    new ReadOnlyCollection<PartManifestEntry>(entries)));
        }

        private static bool IsInvalidKeyPart(string value)
        {
            return string.IsNullOrWhiteSpace(value)
                || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
                || value.IndexOfAny(ForbiddenKeyChars) >= 0;
        }

        private static bool HasInvalidColumn(string[] fields)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                string value = fields[i];
                if (string.IsNullOrWhiteSpace(value)
                    || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class ManifestRowData
        {
            public ManifestRowData(string requestId, string preImagePath, string postImagePath)
            {
                RequestId = requestId;
                PreImagePath = preImagePath;
                PostImagePath = postImagePath;
            }

            public string RequestId { get; }

            public string PreImagePath { get; }

            public string PostImagePath { get; }
        }
    }
}
