using System;
using System.Collections.Generic;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Studio.Wpf.Media;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.StudioB1b.Media
{
    /// <summary>
    /// 端口值格式化（<see cref="StudioPortValueFormatter"/>）与节点输出结果投影（<see cref="StudioPortResultProjector"/>）回归：
    /// 覆盖数值精度/去尾零/NaN 安全、几何与图像摘要、集合/null、未执行/跳过/失败节点恒定空态“—”且绝不残留上轮数值。
    /// </summary>
    [TestClass]
    public sealed class StudioPortResultProjectorTests
    {
        private readonly StudioPortResultProjector _projector = new StudioPortResultProjector();

        [TestMethod]
        public void Format_NumericAndPrimitiveTypes_RoundToFourDecimalsAndStayInvariant()
        {
            Assert.AreEqual("12.3457", StudioPortValueFormatter.Format(12.345678));
            Assert.AreEqual("12", StudioPortValueFormatter.Format(12.0));
            Assert.AreEqual("2.5", StudioPortValueFormatter.Format(2.5000));
            Assert.AreEqual("0", StudioPortValueFormatter.Format(-0.00004));
            Assert.AreEqual("0.0001", StudioPortValueFormatter.Format(0.00006));
            Assert.AreEqual("-1234.5679", StudioPortValueFormatter.Format(-1234.56789));
            Assert.AreEqual("0.1", StudioPortValueFormatter.Format(0.1f));
            Assert.AreEqual("3.1416", StudioPortValueFormatter.Format(3.14159f));
            Assert.AreEqual("NaN", StudioPortValueFormatter.Format(double.NaN));
            Assert.AreEqual("+∞", StudioPortValueFormatter.Format(double.PositiveInfinity));
            Assert.AreEqual("-∞", StudioPortValueFormatter.Format(double.NegativeInfinity));
            Assert.AreEqual("NaN", StudioPortValueFormatter.Format(float.NaN));
            Assert.AreEqual("12.3457", StudioPortValueFormatter.Format(12.34567m));
            Assert.AreEqual("0", StudioPortValueFormatter.Format(0.00001m));
            Assert.AreEqual("42", StudioPortValueFormatter.Format(42));
            Assert.AreEqual("9007199254740991", StudioPortValueFormatter.Format(9007199254740991L));
            Assert.AreEqual("true", StudioPortValueFormatter.Format(true));
            Assert.AreEqual("false", StudioPortValueFormatter.Format(false));
            Assert.AreEqual("7", StudioPortValueFormatter.Format((short)7));
            Assert.AreEqual("8", StudioPortValueFormatter.Format((byte)8));
        }

        [TestMethod]
        public void Format_GeometryAndRoiTypes_UseReadableInvariantSummaries()
        {
            Assert.AreEqual("行 12.5, 列 34.25 px", StudioPortValueFormatter.Format(new ImageCoordinate(12.5, 34.25)));
            Assert.AreEqual("X 1.5, Y 2.25 mm", StudioPortValueFormatter.Format(new Point2D(1.5, 2.25)));
            Assert.AreEqual("行 10, 列 20, 角度 90°", StudioPortValueFormatter.Format(new ImagePosePx(10, 20, Math.PI / 2)));
            Assert.AreEqual("圆心(行 100, 列 200), 半径 50 px", StudioPortValueFormatter.Format(new ImageCirclePx(100, 200, 50)));
            Assert.AreEqual("(行 1, 列 2) → (行 3, 列 4) px", StudioPortValueFormatter.Format(new ImageLinePx(1, 2, 3, 4)));
            Assert.AreEqual(
                "中心(行 10, 列 20), 角度 90°, 半长 30×40 px",
                StudioPortValueFormatter.Format(new ImageRotatedRectPx(10, 20, Math.PI / 2, 30, 40)));
            Assert.AreEqual("行 1..11, 列 2..22 px", StudioPortValueFormatter.Format(new ImageRectanglePx(1, 2, 11, 22)));
            Assert.AreEqual("[1, 0, 0; 0, 1, 0]", StudioPortValueFormatter.Format(AffineMatrix2D.Identity));
            Assert.AreEqual("圆 ROI(行 10, 列 20, 半径 5 px)", StudioPortValueFormatter.Format(new CircleRoiShape("c", 10, 20, 5)));
            Assert.AreEqual("点 ROI(行 3.5, 列 4.5 px)", StudioPortValueFormatter.Format(new PointRoiShape("p", 3.5, 4.5)));
            Assert.AreEqual(
                "相机 cam0, 帧 #12, 640×480",
                StudioPortValueFormatter.Format(new CapturedFrameInfo("cam0", 12, 640, 480, DateTimeOffset.UtcNow)));
            Assert.AreEqual(
                "像素(行 1, 列 2) → X 3, Y 4 mm",
                StudioPortValueFormatter.Format(new BoardPoint(new ImageCoordinate(1, 2), new Point2D(3, 4))));

            // 可空几何装箱后为底层值类型，同样可被统一格式化。
            AffineMatrix2D? nullableMatrix = new AffineMatrix2D(1, 0, 5, 0, 1, -2.5);
            Assert.AreEqual("[1, 0, 5; 0, 1, -2.5]", StudioPortValueFormatter.Format(nullableMatrix));
        }

        [TestMethod]
        public void Format_VisionFrameSnapshot_ReturnsImageSummary()
        {
            VisionFrameSnapshot frame = CreateFrame("图像采集0", 640, 480);
            try
            {
                Assert.AreEqual("640×480 (1ch)", StudioPortValueFormatter.Format(frame));
                Assert.AreEqual("640×480 (1ch)", StudioPortValueFormatter.FormatImageSummary(640, 480, 1));
                Assert.AreEqual("12×34 (3ch)", StudioPortValueFormatter.FormatImageSummary(12, 34, 3));
            }
            finally
            {
                frame.Dispose();
            }
        }

        [TestMethod]
        public void Format_CollectionsAndNulls_AreBoundedAndReadable()
        {
            Assert.AreEqual("—", StudioPortValueFormatter.Format(null));
            Assert.AreEqual("—", StudioPortValueFormatter.Format(DBNull.Value));
            Assert.AreEqual("—", StudioPortValueFormatter.Format(string.Empty));
            Assert.AreEqual("—", StudioPortValueFormatter.Format("   "));
            Assert.AreEqual("abc", StudioPortValueFormatter.Format("abc"));
            Assert.AreEqual("[]", StudioPortValueFormatter.Format(Array.Empty<double>()));
            Assert.AreEqual("[1.2346, 2, 3.5]", StudioPortValueFormatter.Format(new double[] { 1.23456, 2, 3.5 }));
            Assert.AreEqual("[—]", StudioPortValueFormatter.Format(new object[] { null }));
            Assert.AreEqual("[1, 2, 3, 4, …]", StudioPortValueFormatter.Format(Enumerable.Range(1, 6)));
            Assert.AreEqual("[[1, 2], x]", StudioPortValueFormatter.Format(new object[] { new[] { 1, 2 }, "x" }));
            Assert.AreEqual("[[…]]", StudioPortValueFormatter.Format(new object[] { new object[] { new object[] { 1 } } }));
        }

        [TestMethod]
        public void Project_ExecutedNode_FillsRealFormattedValuesInPortOrder()
        {
            var ports = new[]
            {
                new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number),
                new PortDescriptor("Radius", "半径", ToolPortValueKind.Number),
                new PortDescriptor("Circle", "圆", ToolPortValueKind.Circle),
                new PortDescriptor("IsNoFit", "未拟合", ToolPortValueKind.Boolean),
                new PortDescriptor("EdgePointCount", "边缘点数", ToolPortValueKind.Integer)
            };

            using (StudioRunMediaSnapshot snapshot = CreateMediaSnapshot(1))
            {
                IReadOnlyList<PortRowViewModel> rows = _projector.Project(ports, "n_measure", true, snapshot);

                Assert.AreEqual(5, rows.Count);
                Assert.AreEqual("CenterX", rows[0].Name);
                Assert.AreEqual("圆心 X", rows[0].DisplayName);
                Assert.AreEqual("数值", rows[0].KindText);
                Assert.AreEqual("123.4568", rows[0].ValueText);
                Assert.IsTrue(rows[0].HasValue);

                Assert.AreEqual("50", rows[1].ValueText);
                Assert.IsTrue(rows[1].HasValue);

                Assert.AreEqual("圆心(行 100, 列 200), 半径 50 px", rows[2].ValueText);
                Assert.IsTrue(rows[2].HasValue);

                Assert.AreEqual("false", rows[3].ValueText);
                Assert.IsTrue(rows[3].HasValue);

                Assert.AreEqual("—", rows[4].ValueText);
                Assert.IsFalse(rows[4].HasValue);
            }
        }

        [TestMethod]
        public void Project_ExecutedCameraNode_ImagePortUsesFrameSummary()
        {
            var ports = new[]
            {
                new PortDescriptor("Image", "图像", ToolPortValueKind.Image),
                new PortDescriptor("Width", "宽", ToolPortValueKind.Integer),
                new PortDescriptor("Height", "高", ToolPortValueKind.Integer),
                new PortDescriptor("SourcePath", "来源路径", ToolPortValueKind.Text)
            };

            using (StudioRunMediaSnapshot snapshot = CreateMediaSnapshot(1))
            {
                IReadOnlyList<PortRowViewModel> rows = _projector.Project(ports, "n_cam", true, snapshot);

                Assert.AreEqual(4, rows.Count);
                Assert.AreEqual("64×48 (1ch)", rows[0].ValueText);
                Assert.IsTrue(rows[0].HasValue);
                Assert.AreEqual("64", rows[1].ValueText);
                Assert.AreEqual("48", rows[2].ValueText);
                Assert.AreEqual("—", rows[3].ValueText);
                Assert.IsFalse(rows[3].HasValue);
            }
        }

        [TestMethod]
        public void Project_NotExecutedNode_AllPortsStayEmpty_NoStaleValuesFromPreviousRun()
        {
            var ports = new[]
            {
                new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number),
                new PortDescriptor("Radius", "半径", ToolPortValueKind.Number),
                new PortDescriptor("Image", "图像", ToolPortValueKind.Image)
            };

            using (StudioRunMediaSnapshot snapshot = CreateMediaSnapshot(11))
            {
                IReadOnlyList<PortRowViewModel> executedRows = _projector.Project(ports, "n_measure", true, snapshot);
                Assert.AreEqual("123.4568", executedRows[0].ValueText);

                // 同一快照即便含真实值，只要节点本轮未执行（跳过/失败未产出/禁用），全部端口必须回到“—”。
                IReadOnlyList<PortRowViewModel> skippedRows = _projector.Project(ports, "n_measure", false, snapshot);
                AssertAllEmpty(skippedRows, 3);
                Assert.AreNotSame(executedRows[0], skippedRows[0]);

                // 首次投影结果不受第二次投影影响（每次均为新的不可变行对象）。
                Assert.AreEqual("123.4568", executedRows[0].ValueText);
                Assert.AreEqual("50", executedRows[1].ValueText);
                Assert.AreEqual("—", executedRows[2].ValueText);
            }
        }

        [TestMethod]
        public void Project_NullOrDisposedSnapshotOrUnknownNode_ReturnsAllEmpty()
        {
            var ports = new[]
            {
                new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number),
                new PortDescriptor("Radius", "半径", ToolPortValueKind.Number)
            };

            AssertAllEmpty(_projector.Project(ports, "n_measure", true, null), 2);

            StudioRunMediaSnapshot snapshot = CreateMediaSnapshot(1);
            IReadOnlyList<PortRowViewModel> unknownNode = _projector.Project(ports, "n_unknown", true, snapshot);
            IReadOnlyList<PortRowViewModel> nullNodeKey = _projector.Project(ports, null, true, snapshot);
            IReadOnlyList<PortRowViewModel> whitespaceNodeKey = _projector.Project(ports, "   ", true, snapshot);
            snapshot.Dispose();
            IReadOnlyList<PortRowViewModel> disposedSnapshot = _projector.Project(ports, "n_measure", true, snapshot);

            AssertAllEmpty(unknownNode, 2);
            AssertAllEmpty(nullNodeKey, 2);
            AssertAllEmpty(whitespaceNodeKey, 2);
            AssertAllEmpty(disposedSnapshot, 2);
        }

        [TestMethod]
        public void Project_NullOrEmptyPorts_ReturnsEmptyList_AndSkipsNullDescriptors()
        {
            using (StudioRunMediaSnapshot snapshot = CreateMediaSnapshot(1))
            {
                Assert.AreEqual(0, _projector.Project(null, "n_measure", true, snapshot).Count);
                Assert.AreEqual(0, _projector.Project(Array.Empty<PortDescriptor>(), "n_measure", true, snapshot).Count);

                var withNullPort = new PortDescriptor[]
                {
                    null,
                    new PortDescriptor("CenterX", "圆心 X", ToolPortValueKind.Number)
                };
                IReadOnlyList<PortRowViewModel> rows = _projector.Project(withNullPort, "n_measure", true, snapshot);
                Assert.AreEqual(1, rows.Count);
                Assert.AreEqual("123.4568", rows[0].ValueText);
            }
        }

        [TestMethod]
        public void PortValueSnapshot_Create_UsesFormatterAndMarksMissingValues()
        {
            StudioPortValueSnapshot number = StudioPortValueSnapshot.Create("n_measure", "CenterX", 123.45678);
            Assert.IsTrue(number.HasValue);
            Assert.AreEqual("123.4568", number.FormattedValue);

            StudioPortValueSnapshot image = StudioPortValueSnapshot.Create(
                "n_cam", "Image", StudioPortValueFormatter.FormatImageSummary(640, 480, 1));
            Assert.IsTrue(image.HasValue);
            Assert.AreEqual("640×480 (1ch)", image.FormattedValue);

            StudioPortValueSnapshot missing = StudioPortValueSnapshot.Create("n_measure", "Nope", null);
            Assert.IsFalse(missing.HasValue);
            Assert.AreEqual("—", missing.FormattedValue);
        }

        private static StudioRunMediaSnapshot CreateMediaSnapshot(long generationId)
        {
            VisionFrameSnapshot frame = CreateFrame("图像采集0", 64, 48);
            var sources = new[]
            {
                new StudioImageSourceEntry("n_cam", "图像采集0", "Image", "图像", frame)
            };
            var values = new List<StudioPortValueSnapshot>
            {
                StudioPortValueSnapshot.Create("n_cam", "Width", 64),
                StudioPortValueSnapshot.Create("n_cam", "Height", 48),
                StudioPortValueSnapshot.Create("n_measure", "CenterX", 123.45678),
                StudioPortValueSnapshot.Create("n_measure", "Radius", 50.0),
                StudioPortValueSnapshot.Create("n_measure", "Circle", new ImageCirclePx(100, 200, 50)),
                StudioPortValueSnapshot.Create("n_measure", "IsNoFit", false),
                StudioPortValueSnapshot.Create("n_measure", "EmptyText", null)
            };
            return new StudioRunMediaSnapshot(generationId, sources, values);
        }

        private static VisionFrameSnapshot CreateFrame(string sourceNodeName, int widthPx, int heightPx)
        {
            return MediaTestFrames.CreateFrame(sourceNodeName, widthPx, heightPx);
        }

        private static void AssertAllEmpty(IReadOnlyList<PortRowViewModel> rows, int expectedCount)
        {
            Assert.IsNotNull(rows);
            Assert.AreEqual(expectedCount, rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                Assert.AreEqual("—", rows[i].ValueText, "第 " + i + " 行应保持空态“—”。");
                Assert.IsFalse(rows[i].HasValue, "第 " + i + " 行不应标记为有真实值。");
            }
        }
    }
}
