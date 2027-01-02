using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.B1b.Tests;

namespace Veyora.StudioB1b.Verification
{
    /// <summary>
    /// 单次进程与 HALCON 资源采样点：覆盖工作集、私有内存、托管堆、进程句柄、GDI/USER 对象与活跃 HALCON 守卫数。
    /// </summary>
    internal sealed class StudioResourceSample
    {
        /// <summary>轮次编号：0 为初始基线，1..N 为逐轮采样，N+1 为收尾释放采样。</summary>
        public int Cycle { get; set; }

        /// <summary>采样阶段（如 baseline / post-cycle / post-close）。</summary>
        public string Phase { get; set; }

        /// <summary>采样时间戳。</summary>
        public DateTimeOffset Timestamp { get; set; }

        /// <summary>进程工作集字节数。</summary>
        public long WorkingSetBytes { get; set; }

        /// <summary>进程私有内存字节数。</summary>
        public long PrivateMemoryBytes { get; set; }

        /// <summary>GC 托管堆字节数（GC.GetTotalMemory(false)）。</summary>
        public long ManagedHeapBytes { get; set; }

        /// <summary>进程句柄数（Process.HandleCount）。</summary>
        public int HandleCount { get; set; }

        /// <summary>进程 GDI 对象数（GetGuiResources(hProc, 0)）。</summary>
        public int GdiObjectCount { get; set; }

        /// <summary>进程 USER 对象数（GetGuiResources(hProc, 1)）。</summary>
        public int UserObjectCount { get; set; }

        /// <summary>采样时仍持有有效非托管对象的 HALCON 守卫数量。</summary>
        public int ActiveGuards { get; set; }

        /// <summary>本轮耗时（毫秒，基线/收尾点为 0）。</summary>
        public double CycleElapsedMs { get; set; }
    }

    /// <summary>遥测报告落盘结果（CSV / JSON 绝对路径与样本数）。</summary>
    internal sealed class StudioTelemetryArtifacts
    {
        /// <summary>CSV 证据文件路径。</summary>
        public string CsvPath { get; set; }

        /// <summary>JSON 证据文件路径。</summary>
        public string JsonPath { get; set; }

        /// <summary>写入的采样点总数。</summary>
        public int SampleCount { get; set; }
    }

    /// <summary>重载压测资源门禁评估结果（纯数据，便于测试断言与 JSON 证据输出）。</summary>
    internal sealed class StudioTelemetryGateResult
    {
        /// <summary>期望被测轮次数（默认 12）。</summary>
        public int ExpectedCycleCount { get; set; }

        /// <summary>尾部句柄稳定窗口轮数（默认 6）。</summary>
        public int TailWindowRounds { get; set; }

        /// <summary>尾部窗口起始轮次（ExpectedCycleCount - TailWindowRounds）。</summary>
        public int TailStartCycle { get; set; }

        /// <summary>全部采样点（含基线/收尾）的活跃 HALCON 守卫是否为 0。</summary>
        public bool ActiveGuardsAllZero { get; set; }

        /// <summary>GDI 增量基线轮次（第 1 轮预热后采样）。</summary>
        public int GdiBaselineCycle { get; set; }

        /// <summary>GDI 基线值。</summary>
        public int GdiBaseline { get; set; }

        /// <summary>末轮 GDI 值。</summary>
        public int GdiFinal { get; set; }

        /// <summary>GDI 增量（末轮 - 基线，允许为负）。</summary>
        public int GdiDelta { get; set; }

        /// <summary>GDI 增量允许上限（5）。</summary>
        public int GdiMaxAllowed { get; set; }

        /// <summary>USER 基线值。</summary>
        public int UserBaseline { get; set; }

        /// <summary>末轮 USER 值。</summary>
        public int UserFinal { get; set; }

        /// <summary>USER 增量（末轮 - 基线，允许为负）。</summary>
        public int UserDelta { get; set; }

        /// <summary>USER 增量允许上限（5）。</summary>
        public int UserMaxAllowed { get; set; }

        /// <summary>尾部窗口起始轮（第 6 轮）进程句柄数。</summary>
        public int TailStartHandleCount { get; set; }

        /// <summary>末轮（第 12 轮）进程句柄数。</summary>
        public int TailEndHandleCount { get; set; }

        /// <summary>后 6 轮进程句柄净增（末轮 - 第 6 轮）。</summary>
        public int TailHandleNetIncrease { get; set; }

        /// <summary>后 6 轮进程句柄净增允许上限（10）。</summary>
        public int TailHandleMaxAllowed { get; set; }

        /// <summary>是否全部量化门禁均通过。</summary>
        public bool Passed { get; set; }

        /// <summary>逐项未通过原因（通过时为空）。</summary>
        public IReadOnlyList<string> Failures { get; set; }

        /// <summary>转为 JSON 证据对象。</summary>
        public JObject ToJson()
        {
            var failures = new JArray();
            if (Failures != null)
            {
                foreach (string failure in Failures)
                {
                    failures.Add(failure);
                }
            }

            return new JObject
            {
                ["expectedCycleCount"] = ExpectedCycleCount,
                ["tailWindowRounds"] = TailWindowRounds,
                ["tailStartCycle"] = TailStartCycle,
                ["activeGuardsAllZero"] = ActiveGuardsAllZero,
                ["gdiBaselineCycle"] = GdiBaselineCycle,
                ["gdiBaseline"] = GdiBaseline,
                ["gdiFinal"] = GdiFinal,
                ["gdiDelta"] = GdiDelta,
                ["gdiMaxAllowed"] = GdiMaxAllowed,
                ["userBaseline"] = UserBaseline,
                ["userFinal"] = UserFinal,
                ["userDelta"] = UserDelta,
                ["userMaxAllowed"] = UserMaxAllowed,
                ["tailStartHandleCount"] = TailStartHandleCount,
                ["tailEndHandleCount"] = TailEndHandleCount,
                ["tailHandleNetIncrease"] = TailHandleNetIncrease,
                ["tailHandleMaxAllowed"] = TailHandleMaxAllowed,
                ["passed"] = Passed,
                ["failures"] = failures
            };
        }
    }

    /// <summary>
    /// Studio 重载压测资源遥测采样器与门禁断言工具：
    /// 逐轮采集 WorkingSet/PrivateMemory/句柄/GDI/USER/活跃 HALCON 守卫并输出 CSV 与 JSON 到本次 RunRoot；
    /// 门禁口径严格对齐 plan.md G-08：ActiveGuards == 0、GDI 增量 &lt;= 5、USER 增量 &lt;= 5、后 6 轮进程句柄净增 &lt;= 10。
    /// </summary>
    internal static class StudioResourceTelemetry
    {
        /// <summary>12 次连续工程重载压测轮次数。</summary>
        public const int ReloadCycleCount = 12;

        /// <summary>尾部句柄稳定窗口轮数（后 6 轮）。</summary>
        public const int TailWindowRounds = 6;

        /// <summary>GDI 对象增量允许上限。</summary>
        public const int MaxGdiDelta = 5;

        /// <summary>USER 对象增量允许上限。</summary>
        public const int MaxUserDelta = 5;

        /// <summary>后 6 轮进程句柄净增允许上限。</summary>
        public const int MaxTailHandleNetIncrease = 10;

        private const uint GdiObjectsFlag = 0;
        private const uint UserObjectsFlag = 1;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

        /// <summary>读取当前进程 GDI 对象数量。</summary>
        public static int ReadGdiObjectCount()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                process.Refresh();
                return (int)GetGuiResources(process.Handle, GdiObjectsFlag);
            }
        }

        /// <summary>读取当前进程 USER 对象数量。</summary>
        public static int ReadUserObjectCount()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                process.Refresh();
                return (int)GetGuiResources(process.Handle, UserObjectsFlag);
            }
        }

        /// <summary>创建单个资源采样点（读取进程与 GUI 资源计数并写入调用方提供的活跃守卫数）。</summary>
        public static StudioResourceSample Sample(int cycle, string phase, int activeGuards, double cycleElapsedMs = 0.0)
        {
            using (Process process = Process.GetCurrentProcess())
            {
                process.Refresh();
                return new StudioResourceSample
                {
                    Cycle = cycle,
                    Phase = phase ?? string.Empty,
                    Timestamp = DateTimeOffset.Now,
                    WorkingSetBytes = process.WorkingSet64,
                    PrivateMemoryBytes = process.PrivateMemorySize64,
                    ManagedHeapBytes = GC.GetTotalMemory(false),
                    HandleCount = process.HandleCount,
                    GdiObjectCount = (int)GetGuiResources(process.Handle, GdiObjectsFlag),
                    UserObjectCount = (int)GetGuiResources(process.Handle, UserObjectsFlag),
                    ActiveGuards = activeGuards,
                    CycleElapsedMs = cycleElapsedMs
                };
            }
        }

        /// <summary>解析本次运行根下的遥测证据输出路径（防止目录穿越，仅允许字母/数字/点/下划线/连字符）。</summary>
        public static string ResolveOutputPath(string reportBaseName, string extension)
        {
            string safeName = SanitizeBaseName(reportBaseName);
            return Path.Combine(StudioTestEnv.RunRoot, safeName + (extension ?? string.Empty));
        }

        /// <summary>
        /// 把逐轮采样点与门禁评估结果写入本次 <see cref="StudioTestEnv.RunRoot"/> 下的 CSV 与 JSON 文件，
        /// 返回证据路径；不触碰 C 盘与其他运行目录。
        /// </summary>
        public static StudioTelemetryArtifacts WriteReport(
            string reportBaseName,
            IReadOnlyList<StudioResourceSample> samples,
            StudioTelemetryGateResult gateResult)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            if (gateResult == null)
            {
                throw new ArgumentNullException(nameof(gateResult));
            }

            string safeName = SanitizeBaseName(reportBaseName);
            string outputDirectory = StudioTestEnv.RunRoot;
            Directory.CreateDirectory(outputDirectory);
            string csvPath = Path.Combine(outputDirectory, safeName + ".csv");
            string jsonPath = Path.Combine(outputDirectory, safeName + ".json");

            var encoding = new UTF8Encoding(false);
            var csv = new StringBuilder();
            csv.Append("cycle,phase,timestamp,workingSetBytes,privateMemoryBytes,managedHeapBytes,handleCount,gdiObjectCount,userObjectCount,activeGuards,cycleElapsedMs");
            csv.Append("\r\n");
            foreach (StudioResourceSample sample in samples)
            {
                if (sample == null)
                {
                    continue;
                }

                csv.Append(sample.Cycle.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(EscapeCsv(sample.Phase)).Append(',');
                csv.Append(EscapeCsv(sample.Timestamp.ToString("o", CultureInfo.InvariantCulture))).Append(',');
                csv.Append(sample.WorkingSetBytes.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.PrivateMemoryBytes.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.ManagedHeapBytes.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.HandleCount.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.GdiObjectCount.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.UserObjectCount.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.ActiveGuards.ToString(CultureInfo.InvariantCulture)).Append(',');
                csv.Append(sample.CycleElapsedMs.ToString("F3", CultureInfo.InvariantCulture));
                csv.Append("\r\n");
            }

            File.WriteAllText(csvPath, csv.ToString(), encoding);

            var samplesJson = new JArray();
            int count = 0;
            foreach (StudioResourceSample sample in samples)
            {
                if (sample == null)
                {
                    continue;
                }

                count++;
                samplesJson.Add(ToJson(sample));
            }

            var root = new JObject
            {
                ["schemaVersion"] = 1,
                ["report"] = safeName,
                ["generatedAt"] = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                ["processId"] = Process.GetCurrentProcess().Id,
                ["runRoot"] = StudioTestEnv.RunRoot,
                ["cycleCount"] = gateResult.ExpectedCycleCount,
                ["tailWindowRounds"] = gateResult.TailWindowRounds,
                ["gateResult"] = gateResult.ToJson(),
                ["samples"] = samplesJson
            };
            File.WriteAllText(jsonPath, root.ToString(Formatting.Indented), encoding);

            return new StudioTelemetryArtifacts
            {
                CsvPath = csvPath,
                JsonPath = jsonPath,
                SampleCount = count
            };
        }

        /// <summary>
        /// 按 G-08 量化口径评估采样点：
        /// - 所有采样点 ActiveGuards == 0；
        /// - GDI/USER 增量以第 1 轮预热后采样为基线（Cycle 1），末轮（Cycle N）相对基线增量 &lt;= 5；
        /// - 后 6 轮进程句柄净增 = Cycle N 句柄 - Cycle (N - 6) 句柄 &lt;= 10。
        /// </summary>
        public static StudioTelemetryGateResult EvaluateGates(
            IReadOnlyList<StudioResourceSample> samples,
            int expectedCycleCount = ReloadCycleCount)
        {
            if (samples == null)
            {
                throw new ArgumentNullException(nameof(samples));
            }

            if (expectedCycleCount <= TailWindowRounds)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(expectedCycleCount),
                    "压测轮次数必须大于尾部窗口轮数 " + TailWindowRounds + "，才能区分预热轮与尾部稳定窗口。");
            }

            int tailStartCycle = expectedCycleCount - TailWindowRounds;
            var failures = new List<string>();
            var byCycle = new Dictionary<int, StudioResourceSample>();
            bool activeGuardsAllZero = true;
            foreach (StudioResourceSample sample in samples)
            {
                if (sample == null)
                {
                    continue;
                }

                if (sample.ActiveGuards != 0)
                {
                    activeGuardsAllZero = false;
                    failures.Add("第 " + sample.Cycle + " 轮（" + sample.Phase + "）活跃 HALCON 守卫未归零：" + sample.ActiveGuards);
                }

                if (sample.Cycle >= 1 && sample.Cycle <= expectedCycleCount)
                {
                    byCycle[sample.Cycle] = sample;
                }
            }

            for (int cycle = 1; cycle <= expectedCycleCount; cycle++)
            {
                if (!byCycle.ContainsKey(cycle))
                {
                    failures.Add("缺少第 " + cycle + " 轮采样点");
                }
            }

            var result = new StudioTelemetryGateResult
            {
                ExpectedCycleCount = expectedCycleCount,
                TailWindowRounds = TailWindowRounds,
                TailStartCycle = tailStartCycle,
                ActiveGuardsAllZero = activeGuardsAllZero,
                GdiBaselineCycle = 1,
                GdiMaxAllowed = MaxGdiDelta,
                UserMaxAllowed = MaxUserDelta,
                TailHandleMaxAllowed = MaxTailHandleNetIncrease
            };

            StudioResourceSample baseline;
            StudioResourceSample finalSample;
            StudioResourceSample tailStart;
            if (byCycle.TryGetValue(1, out baseline)
                && byCycle.TryGetValue(expectedCycleCount, out finalSample)
                && byCycle.TryGetValue(tailStartCycle, out tailStart))
            {
                result.GdiBaseline = baseline.GdiObjectCount;
                result.GdiFinal = finalSample.GdiObjectCount;
                result.GdiDelta = result.GdiFinal - result.GdiBaseline;
                result.UserBaseline = baseline.UserObjectCount;
                result.UserFinal = finalSample.UserObjectCount;
                result.UserDelta = result.UserFinal - result.UserBaseline;
                result.TailStartHandleCount = tailStart.HandleCount;
                result.TailEndHandleCount = finalSample.HandleCount;
                result.TailHandleNetIncrease = result.TailEndHandleCount - result.TailStartHandleCount;

                if (result.GdiDelta > MaxGdiDelta)
                {
                    failures.Add("GDI 对象增量 " + result.GdiDelta + " 超过上限 " + MaxGdiDelta
                        + "（第 1 轮 " + result.GdiBaseline + " → 第 " + expectedCycleCount + " 轮 " + result.GdiFinal + "）");
                }

                if (result.UserDelta > MaxUserDelta)
                {
                    failures.Add("USER 对象增量 " + result.UserDelta + " 超过上限 " + MaxUserDelta
                        + "（第 1 轮 " + result.UserBaseline + " → 第 " + expectedCycleCount + " 轮 " + result.UserFinal + "）");
                }

                if (result.TailHandleNetIncrease > MaxTailHandleNetIncrease)
                {
                    failures.Add("后 " + TailWindowRounds + " 轮进程句柄净增 " + result.TailHandleNetIncrease + " 超过上限 " + MaxTailHandleNetIncrease
                        + "（第 " + tailStartCycle + " 轮 " + result.TailStartHandleCount + " → 第 " + expectedCycleCount + " 轮 " + result.TailEndHandleCount + "）");
                }
            }
            else
            {
                failures.Add("缺少第 1 轮、第 " + tailStartCycle + " 轮或第 " + expectedCycleCount + " 轮采样点，无法计算门禁增量");
            }

            result.Passed = failures.Count == 0;
            result.Failures = failures.AsReadOnly();
            return result;
        }

        /// <summary>执行全部门禁断言（失败时直接抛出 MSTest 断言异常并附逐项原因），返回门禁评估结果。</summary>
        public static StudioTelemetryGateResult AssertGates(
            IReadOnlyList<StudioResourceSample> samples,
            int expectedCycleCount = ReloadCycleCount)
        {
            StudioTelemetryGateResult result = EvaluateGates(samples, expectedCycleCount);
            string details = result.Failures.Count == 0 ? "门禁全部通过" : string.Join("；", result.Failures);
            Assert.IsTrue(result.ActiveGuardsAllZero, "重载压测活跃 HALCON 守卫必须全部为 0：" + details);
            Assert.IsTrue(result.GdiDelta <= MaxGdiDelta,
                "GDI 对象增量 " + result.GdiDelta + " 超过上限 " + MaxGdiDelta + "：" + details);
            Assert.IsTrue(result.UserDelta <= MaxUserDelta,
                "USER 对象增量 " + result.UserDelta + " 超过上限 " + MaxUserDelta + "：" + details);
            Assert.IsTrue(result.TailHandleNetIncrease <= MaxTailHandleNetIncrease,
                "后 " + TailWindowRounds + " 轮进程句柄净增 " + result.TailHandleNetIncrease + " 超过上限 " + MaxTailHandleNetIncrease + "：" + details);
            Assert.IsTrue(result.Passed, "重载压测资源门禁未通过：" + details);
            return result;
        }

        private static JObject ToJson(StudioResourceSample sample)
        {
            return new JObject
            {
                ["cycle"] = sample.Cycle,
                ["phase"] = sample.Phase ?? string.Empty,
                ["timestamp"] = sample.Timestamp.ToString("o", CultureInfo.InvariantCulture),
                ["workingSetBytes"] = sample.WorkingSetBytes,
                ["privateMemoryBytes"] = sample.PrivateMemoryBytes,
                ["managedHeapBytes"] = sample.ManagedHeapBytes,
                ["handleCount"] = sample.HandleCount,
                ["gdiObjectCount"] = sample.GdiObjectCount,
                ["userObjectCount"] = sample.UserObjectCount,
                ["activeGuards"] = sample.ActiveGuards,
                ["cycleElapsedMs"] = sample.CycleElapsedMs
            };
        }

        private static string EscapeCsv(string value)
        {
            string text = value ?? string.Empty;
            if (text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
            {
                return text;
            }

            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        private static string SanitizeBaseName(string reportBaseName)
        {
            string source = string.IsNullOrWhiteSpace(reportBaseName) ? "reload-telemetry" : reportBaseName.Trim();
            var builder = new StringBuilder(source.Length);
            foreach (char ch in source)
            {
                bool allowed = (ch >= 'a' && ch <= 'z')
                    || (ch >= 'A' && ch <= 'Z')
                    || (ch >= '0' && ch <= '9')
                    || ch == '-'
                    || ch == '_'
                    || ch == '.';
                if (allowed)
                {
                    builder.Append(ch);
                }
            }

            string result = builder.ToString().Trim('.', '-', '_');
            if (result.Length == 0)
            {
                return "reload-telemetry";
            }

            return result.Length > 64 ? result.Substring(0, 64) : result;
        }
    }

    /// <summary>
    /// HALCON 活跃守卫跟踪器：核对 Ownership.cs 与 HalconObjectGuard.cs 后确认仓库内
    /// HalconObjectGuard&lt;TObject&gt; 没有全局静态活跃计数，因此本类从数据总线抓取真实
    /// HalconObjectGuard 实例，并通过反射读取其公共 bool HasValue 属性统计仍持有有效非托管对象的活跃守卫数。
    /// （StudioB1b.Tests 工程不直接引用 visiondotnet 程序集，故不能以编译期类型实现 IHalconImageService，
    /// 改用对象实例反射判定，语义与既有 6418 压测中的 ActiveGuards 口径一致。）
    /// </summary>
    internal sealed class HalconGuardTracker
    {
        private readonly List<object> _guards = new List<object>();

        /// <summary>累计跟踪到的守卫实例总数（含已释放）。</summary>
        public int TotalTracked
        {
            get
            {
                lock (_guards)
                {
                    return _guards.Count;
                }
            }
        }

        /// <summary>当前仍持有有效非托管对象的活跃守卫数（全部释放后自动归零）。</summary>
        public int ActiveGuards
        {
            get
            {
                lock (_guards)
                {
                    int active = 0;
                    for (int i = 0; i < _guards.Count; i++)
                    {
                        if (IsGuardActive(_guards[i]))
                        {
                            active++;
                        }
                    }

                    return active;
                }
            }
        }

        /// <summary>从数据总线指定节点端口抓取 HalconObjectGuard 实例并纳入跟踪；端口不存在或非守卫对象时忽略。</summary>
        public void TrackFromDataBus(TypedDataBus bus, string nodeKey, string portName)
        {
            if (bus == null || string.IsNullOrEmpty(nodeKey) || string.IsNullOrEmpty(portName))
            {
                return;
            }

            object value;
            if (!bus.TryGet<object>(nodeKey, portName, out value) || value == null)
            {
                return;
            }

            TrackGuard(value);
        }

        /// <summary>跟踪单个守卫实例（幂等去重）；非守卫对象显式抛错，避免门禁假绿。</summary>
        public void TrackGuard(object guard)
        {
            if (guard == null)
            {
                return;
            }

            // 提前校验对象确实具备公共 bool HasValue 属性。
            IsGuardActive(guard);
            lock (_guards)
            {
                for (int i = 0; i < _guards.Count; i++)
                {
                    if (ReferenceEquals(_guards[i], guard))
                    {
                        return;
                    }
                }

                _guards.Add(guard);
            }
        }

        /// <summary>读取守卫实例的公共 bool HasValue 属性：true 表示仍持有有效 HALCON 对象。</summary>
        public static bool IsGuardActive(object guard)
        {
            if (guard == null)
            {
                return false;
            }

            PropertyInfo property = guard.GetType().GetProperty("HasValue", BindingFlags.Public | BindingFlags.Instance);
            if (property == null || property.PropertyType != typeof(bool) || property.GetIndexParameters().Length != 0)
            {
                throw new InvalidOperationException(
                    "对象不是预期的 HALCON 守卫（缺少公共 bool HasValue 属性）：" + guard.GetType().FullName);
            }

            return (bool)property.GetValue(guard, null);
        }
    }
}
