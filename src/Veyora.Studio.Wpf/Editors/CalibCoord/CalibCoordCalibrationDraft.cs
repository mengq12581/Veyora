using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;

using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Halcon;

namespace Veyora.Studio.Wpf.Editors.CalibCoord
{
    /// <summary>
    /// 标定资源引用（<c>ProjectNode.CalibrationRef</c>）校验器：
    /// 1. 空值或空白视为未配置（允许）；
    /// 2. 含路径分隔符或盘符时按工程包标定资源路径强制校验：必须为 <c>calibrations/&lt;file&gt;</c> 规范
    ///    （正斜杠、无 <c>..</c> / 盘符 / 反斜杠 / 保留设备名 / 非法字符）；
    /// 3. 否则按逻辑标定 ID 校验：非空合法标识（字母或下划线开头，仅字母、数字、下划线、连字符与点号）。
    /// </summary>
    public static class CalibCoordCalibrationRefValidator
    {
        private const int MaxPathLength = 240;
        private const int MaxLogicalIdLength = 128;
        private const string CalibrationDirectory = "calibrations";
        private const string CalibrationDirectoryPrefix = "calibrations/";

        private static readonly string[] ReservedDeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly char[] ForbiddenNameChars = { '<', '>', ':', '"', '|', '?', '*' };

        /// <summary>校验标定引用文本：合法返回 true 且 error 为 null；非法返回 false 并给出中文原因。</summary>
        public static bool TryValidate(string value, out string error)
        {
            error = null;
            if (value == null)
            {
                return true;
            }

            string trimmed = value.Trim();
            if (trimmed.Length == 0)
            {
                return true;
            }

            if (!string.Equals(value, trimmed, StringComparison.Ordinal))
            {
                error = "标定引用不得包含首尾空白字符。";
                return false;
            }

            if (LooksLikePath(trimmed))
            {
                return TryValidateCalibrationPath(trimmed, out error);
            }

            return TryValidateLogicalId(trimmed, out error);
        }

        private static bool LooksLikePath(string value)
        {
            return value.IndexOf('/') >= 0
                || value.IndexOf('\\') >= 0
                || value.IndexOf(':') >= 0
                || value.StartsWith(CalibrationDirectoryPrefix, StringComparison.Ordinal)
                || value.StartsWith("calibrations\\", StringComparison.Ordinal);
        }

        private static bool TryValidateCalibrationPath(string relativePath, out string error)
        {
            error = null;
            if (relativePath.Length > MaxPathLength)
            {
                error = "标定资源路径过长（最多 " + MaxPathLength + " 个字符）：" + relativePath;
                return false;
            }

            if (relativePath[0] == '/' || relativePath[0] == '\\')
            {
                error = "标定资源路径不得以根分隔符开头：" + relativePath;
                return false;
            }

            if (relativePath.IndexOf('\\') >= 0)
            {
                error = "标定资源路径必须统一使用正斜杠 '/' 分隔，不得包含反斜杠：" + relativePath;
                return false;
            }

            if (relativePath.EndsWith("/", StringComparison.Ordinal))
            {
                error = "标定资源路径不得为目录或以 '/' 结尾：" + relativePath;
                return false;
            }

            for (int i = 0; i < relativePath.Length; i++)
            {
                char ch = relativePath[i];
                if (ch < 0x20 || ch == 0x7F)
                {
                    error = "标定资源路径包含控制字符：" + relativePath;
                    return false;
                }
            }

            if (relativePath.IndexOfAny(ForbiddenNameChars) >= 0)
            {
                error = "标定资源路径包含非法字符（禁止 <>:\"|?* 与盘符）：" + relativePath;
                return false;
            }

            if (!relativePath.StartsWith(CalibrationDirectoryPrefix, StringComparison.Ordinal))
            {
                error = "标定资源路径必须位于工程包 calibrations/ 子目录下（以 calibrations/ 开头并紧跟文件名）：" + relativePath;
                return false;
            }

            string[] segments = relativePath.Split('/');
            for (int i = 0; i < segments.Length; i++)
            {
                string segment = segments[i];
                if (segment.Length == 0)
                {
                    error = "标定资源路径包含空分段：" + relativePath;
                    return false;
                }

                if (string.Equals(segment, ".", StringComparison.Ordinal) || string.Equals(segment, "..", StringComparison.Ordinal))
                {
                    error = "标定资源路径不得包含 . 或 .. 分段：" + relativePath;
                    return false;
                }

                if (!string.Equals(segment, segment.Trim(), StringComparison.Ordinal) || segment.EndsWith(".", StringComparison.Ordinal))
                {
                    error = "标定资源路径分段不得以空白开头/结尾或以句点结尾：" + relativePath;
                    return false;
                }

                if (IsReservedDeviceName(segment))
                {
                    error = "标定资源路径包含 Windows 保留设备名：" + relativePath;
                    return false;
                }
            }

            if (!string.Equals(segments[0], CalibrationDirectory, StringComparison.Ordinal))
            {
                error = "标定资源路径首段必须为 calibrations：" + relativePath;
                return false;
            }

            if (segments.Length < 2 || segments[segments.Length - 1].Length == 0)
            {
                error = "标定资源路径必须包含位于 calibrations/ 下的文件名：" + relativePath;
                return false;
            }

            return true;
        }

        private static bool TryValidateLogicalId(string value, out string error)
        {
            error = null;
            if (value.Length > MaxLogicalIdLength)
            {
                error = "逻辑标定 ID 过长（最多 " + MaxLogicalIdLength + " 个字符）：" + value;
                return false;
            }

            if (value.IndexOf("..", StringComparison.Ordinal) >= 0)
            {
                error = "逻辑标定 ID 不得包含 '..'：" + value;
                return false;
            }

            if (value.EndsWith(".", StringComparison.Ordinal))
            {
                error = "逻辑标定 ID 不得以句点结尾：" + value;
                return false;
            }

            char first = value[0];
            if (!IsAsciiLetter(first) && first != '_')
            {
                error = "逻辑标定 ID 必须以字母或下划线开头，仅允许字母、数字、下划线、连字符与点号：" + value;
                return false;
            }

            for (int i = 1; i < value.Length; i++)
            {
                char ch = value[i];
                if (!IsAsciiLetter(ch) && !(ch >= '0' && ch <= '9') && ch != '_' && ch != '-' && ch != '.')
                {
                    error = "逻辑标定 ID 仅允许字母、数字、下划线、连字符与点号：" + value;
                    return false;
                }
            }

            return true;
        }

        private static bool IsAsciiLetter(char ch)
        {
            return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
        }

        private static bool IsReservedDeviceName(string segment)
        {
            int dot = segment.IndexOf('.');
            string stem = dot >= 0 ? segment.Substring(0, dot) : segment;
            for (int i = 0; i < ReservedDeviceNames.Length; i++)
            {
                if (string.Equals(stem, ReservedDeviceNames[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// 独立标定草稿中的一对像素↔机械对应点行（文本保持用户输入原文，计算/提交时再严格解析有限数）。
    /// </summary>
    public sealed class CalibCoordCalibrationPointRow : INotifyPropertyChanged
    {
        private string _pixelX = string.Empty;
        private string _pixelY = string.Empty;
        private string _robotX = string.Empty;
        private string _robotY = string.Empty;

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>像素 X（图像列坐标，单位 px）。</summary>
        public string PixelX
        {
            get { return _pixelX; }
            set { SetField(ref _pixelX, value ?? string.Empty, nameof(PixelX)); }
        }

        /// <summary>像素 Y（图像行坐标，单位 px）。</summary>
        public string PixelY
        {
            get { return _pixelY; }
            set { SetField(ref _pixelY, value ?? string.Empty, nameof(PixelY)); }
        }

        /// <summary>机械 X（单位 mm）。</summary>
        public string RobotX
        {
            get { return _robotX; }
            set { SetField(ref _robotX, value ?? string.Empty, nameof(RobotX)); }
        }

        /// <summary>机械 Y（单位 mm）。</summary>
        public string RobotY
        {
            get { return _robotY; }
            set { SetField(ref _robotY, value ?? string.Empty, nameof(RobotY)); }
        }

        /// <summary>四个坐标字段全部留空时视为空白行（计算与提交时忽略）。</summary>
        public bool IsBlank
        {
            get
            {
                return string.IsNullOrWhiteSpace(_pixelX)
                    && string.IsNullOrWhiteSpace(_pixelY)
                    && string.IsNullOrWhiteSpace(_robotX)
                    && string.IsNullOrWhiteSpace(_robotY);
            }
        }

        private void SetField(ref string field, string value, string propertyName)
        {
            if (string.Equals(field, value, StringComparison.Ordinal))
            {
                return;
            }

            field = value;
            OnPropertyChanged(propertyName);
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }

    /// <summary>
    /// 独立标定草稿中的可选旋转点行（像素坐标文本，全部留空表示不启用旋转中心）。
    /// </summary>
    public sealed class CalibCoordCalibrationRotationPointRow : INotifyPropertyChanged
    {
        private string _pixelX = string.Empty;
        private string _pixelY = string.Empty;

        /// <inheritdoc />
        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>像素 X（图像列坐标，单位 px）。</summary>
        public string PixelX
        {
            get { return _pixelX; }
            set { SetField(ref _pixelX, value ?? string.Empty, nameof(PixelX)); }
        }

        /// <summary>像素 Y（图像行坐标，单位 px）。</summary>
        public string PixelY
        {
            get { return _pixelY; }
            set { SetField(ref _pixelY, value ?? string.Empty, nameof(PixelY)); }
        }

        /// <summary>两个坐标字段全部留空时视为空白行（计算与提交时忽略）。</summary>
        public bool IsBlank
        {
            get { return string.IsNullOrWhiteSpace(_pixelX) && string.IsNullOrWhiteSpace(_pixelY); }
        }

        private void SetField(ref string field, string value, string propertyName)
        {
            if (string.Equals(field, value, StringComparison.Ordinal))
            {
                return;
            }

            field = value;
            OnPropertyChanged(propertyName);
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }

    /// <summary>
    /// 有效标定结果快照（<c>mValidCalibSummary</c> 的结构化映射）：
    /// <c>{ matrix[6], rms, scaleX, scaleY, rotationDeg, tiltDeg, rotationCenterX, rotationCenterY, pointCount, updatedUtc }</c>。
    /// </summary>
    public sealed class CalibCoordValidCalibrationSummary
    {
        private readonly double[] _matrix;

        /// <summary>初始化有效标定结果快照。</summary>
        public CalibCoordValidCalibrationSummary(
            double[] matrix,
            double rms,
            double scaleX,
            double scaleY,
            double rotationDeg,
            double tiltDeg,
            double rotationCenterX,
            double rotationCenterY,
            int pointCount,
            string updatedUtc)
        {
            _matrix = new double[6];
            if (matrix != null)
            {
                for (int i = 0; i < 6 && i < matrix.Length; i++)
                {
                    _matrix[i] = matrix[i];
                }
            }

            Rms = rms;
            ScaleX = scaleX;
            ScaleY = scaleY;
            RotationDeg = rotationDeg;
            TiltDeg = tiltDeg;
            RotationCenterX = rotationCenterX;
            RotationCenterY = rotationCenterY;
            PointCount = pointCount;
            UpdatedUtc = updatedUtc ?? string.Empty;
        }

        /// <summary>像素到机械仿射矩阵 6 元素（行主序 M00,M01,M02,M10,M11,M12）。</summary>
        public IReadOnlyList<double> Matrix
        {
            get { return Array.AsReadOnly(_matrix); }
        }

        /// <summary>反投影均方根误差（px）。</summary>
        public double Rms { get; }

        /// <summary>X 方向缩放比例（mm/px）。</summary>
        public double ScaleX { get; }

        /// <summary>Y 方向缩放比例（mm/px）。</summary>
        public double ScaleY { get; }

        /// <summary>旋转角（deg）。</summary>
        public double RotationDeg { get; }

        /// <summary>倾角（deg）。</summary>
        public double TiltDeg { get; }

        /// <summary>旋转中心 X（px）。</summary>
        public double RotationCenterX { get; }

        /// <summary>旋转中心 Y（px）。</summary>
        public double RotationCenterY { get; }

        /// <summary>参与拟合的有效对应点数量。</summary>
        public int PointCount { get; }

        /// <summary>最近一次计算更新时间（ISO-8601 UTC 文本）。</summary>
        public string UpdatedUtc { get; }

        /// <summary>序列化为规范 <c>mValidCalibSummary</c> JSON 对象。</summary>
        public JObject ToJson()
        {
            return new JObject
            {
                ["matrix"] = new JArray(_matrix[0], _matrix[1], _matrix[2], _matrix[3], _matrix[4], _matrix[5]),
                ["rms"] = Rms,
                ["scaleX"] = ScaleX,
                ["scaleY"] = ScaleY,
                ["rotationDeg"] = RotationDeg,
                ["tiltDeg"] = TiltDeg,
                ["rotationCenterX"] = RotationCenterX,
                ["rotationCenterY"] = RotationCenterY,
                ["pointCount"] = PointCount,
                ["updatedUtc"] = UpdatedUtc ?? string.Empty
            };
        }

        /// <summary>从既有 <c>mValidCalibSummary</c> JSON 宽松解析快照（仅用于只读展示）；非对象返回 null。</summary>
        public static CalibCoordValidCalibrationSummary TryParse(JToken token)
        {
            var obj = token as JObject;
            if (obj == null)
            {
                return null;
            }

            var matrix = new double[6];
            var array = obj["matrix"] as JArray;
            if (array != null)
            {
                for (int i = 0; i < 6 && i < array.Count; i++)
                {
                    double value;
                    if (TryParseFiniteToken(array[i], out value))
                    {
                        matrix[i] = value;
                    }
                }
            }

            double rms;
            double scaleX;
            double scaleY;
            double rotationDeg;
            double tiltDeg;
            double rotationCenterX;
            double rotationCenterY;
            int pointCount;
            TryParseFiniteToken(obj["rms"], out rms);
            TryParseFiniteToken(obj["scaleX"], out scaleX);
            TryParseFiniteToken(obj["scaleY"], out scaleY);
            TryParseFiniteToken(obj["rotationDeg"], out rotationDeg);
            TryParseFiniteToken(obj["tiltDeg"], out tiltDeg);
            TryParseFiniteToken(obj["rotationCenterX"], out rotationCenterX);
            TryParseFiniteToken(obj["rotationCenterY"], out rotationCenterY);
            if (!TryParseIntToken(obj["pointCount"], out pointCount))
            {
                pointCount = 0;
            }

            string updatedUtc = obj["updatedUtc"] == null || obj["updatedUtc"].Type == JTokenType.Null
                ? string.Empty
                : (obj["updatedUtc"].Type == JTokenType.String
                    ? ((string)obj["updatedUtc"] ?? string.Empty)
                    : obj["updatedUtc"].ToString());

            return new CalibCoordValidCalibrationSummary(
                matrix,
                rms,
                scaleX,
                scaleY,
                rotationDeg,
                tiltDeg,
                rotationCenterX,
                rotationCenterY,
                pointCount,
                updatedUtc);
        }

        private static bool TryParseFiniteToken(JToken token, out double value)
        {
            value = 0.0;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return false;
            }

            var jValue = token as JValue;
            if (jValue == null || jValue.Value == null)
            {
                return false;
            }

            if (jValue.Type == JTokenType.String)
            {
                return TryParseFiniteText((string)jValue.Value, out value);
            }

            try
            {
                double parsed = Convert.ToDouble(jValue.Value, CultureInfo.InvariantCulture);
                if (!IsFinite(parsed))
                {
                    return false;
                }

                value = parsed;
                return true;
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
        }

        private static bool TryParseIntToken(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return false;
            }

            var jValue = token as JValue;
            if (jValue == null || jValue.Value == null)
            {
                return false;
            }

            if (jValue.Type == JTokenType.String)
            {
                return int.TryParse(((string)jValue.Value ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            }

            try
            {
                value = Convert.ToInt32(jValue.Value, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException)
            {
                return false;
            }
        }

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        internal static bool TryParseFiniteText(string text, out double value)
        {
            value = 0.0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            double parsed;
            if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            if (!IsFinite(parsed))
            {
                return false;
            }

            value = parsed;
            return true;
        }

        internal static string FormatDouble(double value)
        {
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// 九点 / 坐标标定的独立标定草稿（硬不变量载体）：
    /// 1. <see cref="Points"/>（mCalibPoints）与 <see cref="RotationPoints"/>（mRotationPoints）仅存放在本内存草稿中，
    ///    编辑点表绝不立即覆写 <c>mValidCalibSummary</c>、<c>mRotateCenterX/Y</c> 或 <c>CalibrationRef</c>；
    /// 2. <see cref="PendingSummary"/> 仅在计算成功（<see cref="AcceptPendingResult"/>）后产生，并且只有二级编辑器点击「确定」
    ///    触发 <see cref="WritePendingResultToParameters"/> 时才写入待提交参数；计算失败/取消/X/Esc 时既有有效标定 100% 保持原值；
    /// 3. <see cref="EffectiveSummary"/> 是打开编辑器时节点已有 <c>mValidCalibSummary</c> 的只读保护区快照，不受草稿编辑影响。
    /// </summary>
    public sealed class CalibCoordCalibrationDraft
    {
        private const string PointsKey = "mCalibPoints";
        private const string RotationPointsKey = "mRotationPoints";
        private const string ValidSummaryKey = "mValidCalibSummary";

        private readonly ObservableCollection<CalibCoordCalibrationPointRow> _points = new ObservableCollection<CalibCoordCalibrationPointRow>();
        private readonly ObservableCollection<CalibCoordCalibrationRotationPointRow> _rotationPoints = new ObservableCollection<CalibCoordCalibrationRotationPointRow>();
        private bool _hadPointsKey;
        private bool _hadRotationPointsKey;

        /// <summary>像素↔机械对应点草稿行（mCalibPoints）。</summary>
        public ObservableCollection<CalibCoordCalibrationPointRow> Points
        {
            get { return _points; }
        }

        /// <summary>可选旋转点草稿行（mRotationPoints）。</summary>
        public ObservableCollection<CalibCoordCalibrationRotationPointRow> RotationPoints
        {
            get { return _rotationPoints; }
        }

        /// <summary>打开编辑器时节点已有有效标定结果的只读快照（无则为 null）。</summary>
        public CalibCoordValidCalibrationSummary EffectiveSummary { get; private set; }

        /// <summary>最近一次成功计算得到的待提交有效标定结果（未计算或已失效时为 null）。</summary>
        public CalibCoordValidCalibrationSummary PendingSummary { get; private set; }

        /// <summary>是否存在待提交的有效标定结果。</summary>
        public bool HasPendingSummary
        {
            get { return PendingSummary != null; }
        }

        /// <summary>是否存在打开时已生效的有效标定结果。</summary>
        public bool HasEffectiveSummary
        {
            get { return EffectiveSummary != null; }
        }

        /// <summary>从参数对象加载点表、旋转点表与既有有效标定快照（清空待提交结果）。</summary>
        public void LoadFromParameters(JObject parameters)
        {
            _points.Clear();
            _rotationPoints.Clear();
            PendingSummary = null;
            EffectiveSummary = null;
            _hadPointsKey = false;
            _hadRotationPointsKey = false;
            if (parameters == null)
            {
                return;
            }

            JToken pointsToken;
            if (parameters.TryGetValue(PointsKey, out pointsToken))
            {
                _hadPointsKey = true;
                var array = pointsToken as JArray;
                if (array != null)
                {
                    for (int i = 0; i < array.Count; i++)
                    {
                        var row = array[i] as JObject;
                        if (row == null)
                        {
                            continue;
                        }

                        _points.Add(new CalibCoordCalibrationPointRow
                        {
                            PixelX = ReadNumberText(GetTokenIgnoreCase(row, "pixelX")),
                            PixelY = ReadNumberText(GetTokenIgnoreCase(row, "pixelY")),
                            RobotX = ReadNumberText(GetTokenIgnoreCase(row, "robotX")),
                            RobotY = ReadNumberText(GetTokenIgnoreCase(row, "robotY"))
                        });
                    }
                }
            }

            JToken rotationToken;
            if (parameters.TryGetValue(RotationPointsKey, out rotationToken))
            {
                _hadRotationPointsKey = true;
                var array = rotationToken as JArray;
                if (array != null)
                {
                    for (int i = 0; i < array.Count; i++)
                    {
                        var row = array[i] as JObject;
                        if (row == null)
                        {
                            continue;
                        }

                        _rotationPoints.Add(new CalibCoordCalibrationRotationPointRow
                        {
                            PixelX = ReadNumberText(GetTokenIgnoreCase(row, "pixelX")),
                            PixelY = ReadNumberText(GetTokenIgnoreCase(row, "pixelY"))
                        });
                    }
                }
            }

            JToken summaryToken;
            if (parameters.TryGetValue(ValidSummaryKey, out summaryToken))
            {
                EffectiveSummary = CalibCoordValidCalibrationSummary.TryParse(summaryToken);
            }
        }

        /// <summary>清空待提交有效标定结果（点表或基准参数被修改、或计算失败时调用；绝不影响既有有效标定快照）。</summary>
        public void ClearPendingSummary()
        {
            PendingSummary = null;
        }

        /// <summary>
        /// 将标定服务成功返回的结果写入待提交有效标定结果；结果矩阵或任一数值非有限时拒绝并返回 false。
        /// </summary>
        public bool AcceptPendingResult(NinePointCalibResult result, int pointCount, DateTime utcNow)
        {
            if (result == null)
            {
                return false;
            }

            AffineMatrix2D matrix = result.PixelToRobotMat;
            var elements = new[] { matrix.M00, matrix.M01, matrix.M02, matrix.M10, matrix.M11, matrix.M12 };
            for (int i = 0; i < elements.Length; i++)
            {
                if (!CalibCoordValidCalibrationSummary.IsFinite(elements[i]))
                {
                    return false;
                }
            }

            if (!CalibCoordValidCalibrationSummary.IsFinite(result.Rms)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.ScaleX)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.ScaleY)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.RotationDeg)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.TiltDeg)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.RotationCenterX)
                || !CalibCoordValidCalibrationSummary.IsFinite(result.RotationCenterY))
            {
                return false;
            }

            PendingSummary = new CalibCoordValidCalibrationSummary(
                elements,
                result.Rms,
                result.ScaleX,
                result.ScaleY,
                result.RotationDeg,
                result.TiltDeg,
                result.RotationCenterX,
                result.RotationCenterY,
                pointCount < 0 ? 0 : pointCount,
                utcNow.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
            return true;
        }

        /// <summary>
        /// 构造调用九点标定服务的请求：对应点至少 3 对、所有非空行必须为有限数；旋转点要么全空，要么至少 3 个且有限。
        /// </summary>
        public bool TryBuildCalibrationRequest(
            double baseAngleDeg,
            double markX,
            double markY,
            out NinePointCalibRequest request,
            out string error)
        {
            request = null;
            error = null;
            if (!CalibCoordValidCalibrationSummary.IsFinite(baseAngleDeg)
                || !CalibCoordValidCalibrationSummary.IsFinite(markX)
                || !CalibCoordValidCalibrationSummary.IsFinite(markY))
            {
                error = "基准角度 mBaseAngle 与标记点 mMarkX/mMarkY 必须为有限数值。";
                return false;
            }

            var pixels = new List<ImageCoordinate>();
            var robot = new List<Point2D>();
            for (int i = 0; i < _points.Count; i++)
            {
                CalibCoordCalibrationPointRow row = _points[i];
                if (row.IsBlank)
                {
                    continue;
                }

                double pixelX;
                double pixelY;
                double robotX;
                double robotY;
                if (!CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelX, out pixelX)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelY, out pixelY)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.RobotX, out robotX)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.RobotY, out robotY))
                {
                    error = "对应点表第 " + (i + 1) + " 行存在无效或非有限数值，请填写完整的像素 X/Y 与机械 X/Y 数值。";
                    return false;
                }

                pixels.Add(new ImageCoordinate(pixelY, pixelX));
                robot.Add(new Point2D(robotX, robotY));
            }

            if (pixels.Count < 3)
            {
                error = "对应点不足：至少需要 3 对有效的像素↔机械对应点（当前 " + pixels.Count + " 对）。";
                return false;
            }

            var rotationPoints = new List<ImageCoordinate>();
            for (int i = 0; i < _rotationPoints.Count; i++)
            {
                CalibCoordCalibrationRotationPointRow row = _rotationPoints[i];
                if (row.IsBlank)
                {
                    continue;
                }

                double pixelX;
                double pixelY;
                if (!CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelX, out pixelX)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelY, out pixelY))
                {
                    error = "旋转点表第 " + (i + 1) + " 行存在无效或非有限数值，请填写完整的像素 X/Y 数值。";
                    return false;
                }

                rotationPoints.Add(new ImageCoordinate(pixelY, pixelX));
            }

            if (rotationPoints.Count > 0 && rotationPoints.Count < 3)
            {
                error = "旋转点不足：至少需要 3 个旋转点（当前 " + rotationPoints.Count + " 个）；全部留空表示不启用旋转中心。";
                return false;
            }

            request = new NinePointCalibRequest(
                pixels,
                robot,
                rotationPoints,
                GeometryMath.DegToRad(baseAngleDeg),
                new ImageCoordinate(markY, markX));
            return true;
        }

        /// <summary>校验对应点表：空白行忽略，其余非空行必须四坐标完整且为有限数值（0 行允许）。</summary>
        public bool ValidatePointsTable(out string error)
        {
            error = null;
            for (int i = 0; i < _points.Count; i++)
            {
                CalibCoordCalibrationPointRow row = _points[i];
                if (row.IsBlank)
                {
                    continue;
                }

                double ignored;
                if (!CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelX, out ignored)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelY, out ignored)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.RobotX, out ignored)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.RobotY, out ignored))
                {
                    error = "对应点表第 " + (i + 1) + " 行存在无效或非有限数值，请填写完整的像素 X/Y 与机械 X/Y 数值。";
                    return false;
                }
            }

            return true;
        }

        /// <summary>校验旋转点表：空白行忽略，其余非空行必须两坐标完整且为有限数值（0 行允许）。</summary>
        public bool ValidateRotationPointsTable(out string error)
        {
            error = null;
            for (int i = 0; i < _rotationPoints.Count; i++)
            {
                CalibCoordCalibrationRotationPointRow row = _rotationPoints[i];
                if (row.IsBlank)
                {
                    continue;
                }

                double ignored;
                if (!CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelX, out ignored)
                    || !CalibCoordValidCalibrationSummary.TryParseFiniteText(row.PixelY, out ignored))
                {
                    error = "旋转点表第 " + (i + 1) + " 行存在无效或非有限数值，请填写完整的像素 X/Y 数值。";
                    return false;
                }
            }

            return true;
        }

        /// <summary>同时校验对应点表与旋转点表（空白行忽略）。</summary>
        public bool ValidatePointRows(out string error)
        {
            return ValidatePointsTable(out error) && ValidateRotationPointsTable(out error);
        }

        /// <summary>
        /// 仅把点表与旋转点表写入参数对象（mCalibPoints / mRotationPoints），绝不触碰 mValidCalibSummary、
        /// mRotateCenterX/Y 与 CalibrationRef。
        /// </summary>
        public void WritePointTablesToParameters(JObject parameters)
        {
            if (parameters == null)
            {
                return;
            }

            var pointArray = new JArray();
            for (int i = 0; i < _points.Count; i++)
            {
                CalibCoordCalibrationPointRow row = _points[i];
                if (row.IsBlank)
                {
                    continue;
                }

                pointArray.Add(new JObject
                {
                    ["pixelX"] = ToJsonValue(row.PixelX),
                    ["pixelY"] = ToJsonValue(row.PixelY),
                    ["robotX"] = ToJsonValue(row.RobotX),
                    ["robotY"] = ToJsonValue(row.RobotY)
                });
            }

            if (pointArray.Count > 0)
            {
                parameters[PointsKey] = pointArray;
            }
            else if (_hadPointsKey)
            {
                parameters[PointsKey] = new JArray();
            }
            else
            {
                parameters.Remove(PointsKey);
            }

            var rotationArray = new JArray();
            for (int i = 0; i < _rotationPoints.Count; i++)
            {
                CalibCoordCalibrationRotationPointRow row = _rotationPoints[i];
                if (row.IsBlank)
                {
                    continue;
                }

                rotationArray.Add(new JObject
                {
                    ["pixelX"] = ToJsonValue(row.PixelX),
                    ["pixelY"] = ToJsonValue(row.PixelY)
                });
            }

            if (rotationArray.Count > 0)
            {
                parameters[RotationPointsKey] = rotationArray;
            }
            else if (_hadRotationPointsKey)
            {
                parameters[RotationPointsKey] = new JArray();
            }
            else
            {
                parameters.Remove(RotationPointsKey);
            }
        }

        /// <summary>
        /// 仅当存在待提交有效标定结果（计算成功）时，才把它写入 <c>mValidCalibSummary</c>；
        /// 不存在待提交结果时保持既有 <c>mValidCalibSummary</c> 原值不被覆盖或清空。
        /// </summary>
        public void WritePendingResultToParameters(JObject parameters)
        {
            if (parameters == null || PendingSummary == null)
            {
                return;
            }

            parameters[ValidSummaryKey] = PendingSummary.ToJson();
        }

        private static JToken GetTokenIgnoreCase(JObject obj, string key)
        {
            if (obj == null)
            {
                return null;
            }

            JToken token;
            if (obj.TryGetValue(key, out token))
            {
                return token;
            }

            foreach (JProperty property in obj.Properties())
            {
                if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value;
                }
            }

            return null;
        }

        private static string ReadNumberText(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return string.Empty;
            }

            var jValue = token as JValue;
            if (jValue == null || jValue.Value == null)
            {
                return string.Empty;
            }

            if (jValue.Type == JTokenType.String)
            {
                return ((string)jValue.Value ?? string.Empty).Trim();
            }

            if (jValue.Value is double)
            {
                return CalibCoordValidCalibrationSummary.FormatDouble((double)jValue.Value);
            }

            if (jValue.Value is float)
            {
                return CalibCoordValidCalibrationSummary.FormatDouble((float)jValue.Value);
            }

            return Convert.ToString(jValue.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static JToken ToJsonValue(string text)
        {
            double value;
            if (CalibCoordValidCalibrationSummary.TryParseFiniteText(text, out value))
            {
                return new JValue(value);
            }

            return new JValue((text ?? string.Empty).Trim());
        }
    }
}
