using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Studio.Wpf.Editing.Drop;

namespace Veyora.Studio.B1c.DropTests
{
    /// <summary>
    /// 拖入坐标换算纯逻辑测试：宿主网格 → 流程画布世界坐标（world = (host - offset) / zoom）、
    /// 画布内外判定（含边界与非有限值）与以指针为中心放置节点的左上角计算（不小于 0）。
    /// </summary>
    [TestClass]
    public sealed class DropCoordinateMapperTests
    {
        [TestMethod]
        public void TryMapToWorld_AppliesViewportOffsetAndZoom_WithKnownLiterals()
        {
            // 宿主 (330,210)，平移 (50,-20)，缩放 1.5：world = ((330-50)/1.5, (210-(-20))/1.5) = (186.666…, 153.333…)。
            DropSurface surface = DropTestEnv.SurfaceWithViewport(330.0, 210.0, 50.0, -20.0, 1.5);

            double worldX;
            double worldY;
            Assert.IsTrue(DropPointMapper.TryMapToWorld(surface, out worldX, out worldY));
            Assert.AreEqual(280.0 / 1.5, worldX, 1e-9);
            Assert.AreEqual(230.0 / 1.5, worldY, 1e-9);
        }

        [TestMethod]
        public void TryMapToNodeOrigin_CentersNodeUnderPointer_AtZoomOneAndZoomTwo()
        {
            // 节点卡片 194×46：左上角 = 指针世界坐标 - (97, 23)。
            double nodeX;
            double nodeY;
            Assert.IsTrue(DropPointMapper.TryMapToNodeOrigin(DropTestEnv.SurfaceAt(400.0, 300.0), out nodeX, out nodeY));
            Assert.AreEqual(303.0, nodeX, 1e-9);
            Assert.AreEqual(277.0, nodeY, 1e-9);

            DropSurface zoomed = DropTestEnv.SurfaceWithViewport(500.0, 240.0, 100.0, 40.0, 2.0);
            Assert.IsTrue(DropPointMapper.TryMapToNodeOrigin(zoomed, out nodeX, out nodeY));
            // world = ((500-100)/2, (240-40)/2) = (200,100) → 左上角 (103,77)。
            Assert.AreEqual(103.0, nodeX, 1e-9);
            Assert.AreEqual(77.0, nodeY, 1e-9);
        }

        [TestMethod]
        public void TryMapToNodeOrigin_ClampsTopLeftToNonNegative_NearCanvasOrigin()
        {
            double nodeX;
            double nodeY;
            Assert.IsTrue(DropPointMapper.TryMapToNodeOrigin(DropTestEnv.SurfaceAt(10.0, 5.0), out nodeX, out nodeY));
            Assert.AreEqual(0.0, nodeX, 0.0);
            Assert.AreEqual(0.0, nodeY, 0.0);

            // 只有单轴越过原点时另一轴仍按居中计算。
            Assert.IsTrue(DropPointMapper.TryMapToNodeOrigin(DropTestEnv.SurfaceAt(10.0, 200.0), out nodeX, out nodeY));
            Assert.AreEqual(0.0, nodeX, 0.0);
            Assert.AreEqual(177.0, nodeY, 1e-9);
        }

        [TestMethod]
        public void TryMapToWorld_IsInverseOfCanvasViewportTransform_ForSeveralSamples()
        {
            double[][] samples =
            {
                new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0 },
                new[] { 120.0, 60.0, 30.0, -18.0, 1.25, 72.0, 62.4 },
                new[] { 512.5, 318.75, -40.0, 16.0, 0.4, 1381.25, 756.875 }
            };
            foreach (double[] sample in samples)
            {
                double hostX = sample[0];
                double hostY = sample[1];
                double offsetX = sample[2];
                double offsetY = sample[3];
                double zoom = sample[4];
                DropSurface surface = DropTestEnv.SurfaceWithViewport(hostX, hostY, offsetX, offsetY, zoom);
                double worldX;
                double worldY;
                Assert.IsTrue(DropPointMapper.TryMapToWorld(surface, out worldX, out worldY));
                Assert.AreEqual(hostX, worldX * zoom + offsetX, 1e-9);
                Assert.AreEqual(hostY, worldY * zoom + offsetY, 1e-9);
                Assert.AreEqual(sample[5], worldX, 1e-9);
                Assert.AreEqual(sample[6], worldY, 1e-9);
            }
        }

        [TestMethod]
        public void IsInsideHost_BoundariesAreInclusive_AndOutsideIsFalse()
        {
            Assert.IsTrue(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(0.0, 0.0)), "左/上边界视为画布内");
            Assert.IsTrue(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(800.0, 600.0)), "右/下边界视为画布内");
            Assert.IsTrue(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(400.0, 300.0)));

            Assert.IsFalse(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(-0.01, 300.0)), "画布左侧外释放必须取消");
            Assert.IsFalse(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(800.01, 300.0)), "画布右侧外释放必须取消");
            Assert.IsFalse(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(400.0, -1.0)), "画布上方外释放必须取消");
            Assert.IsFalse(DropPointMapper.IsInsideHost(DropTestEnv.SurfaceAt(400.0, 600.5)), "画布下方外释放必须取消");
        }

        [TestMethod]
        public void InvalidSurface_NonFiniteZeroSizeOrNonPositiveZoom_RejectedEverywhere()
        {
            DropSurface[] invalidSurfaces =
            {
                new DropSurface(double.NaN, 100.0, 800.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, double.PositiveInfinity, 800.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 0.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 800.0, 0.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, -1.0, 600.0, 0.0, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 800.0, 600.0, double.NaN, 0.0, 1.0),
                new DropSurface(100.0, 100.0, 800.0, 600.0, 0.0, 0.0, 0.0),
                new DropSurface(100.0, 100.0, 800.0, 600.0, 0.0, 0.0, -2.0),
                new DropSurface(100.0, 100.0, 800.0, 600.0, 0.0, 0.0, double.PositiveInfinity)
            };
            foreach (DropSurface surface in invalidSurfaces)
            {
                double x;
                double y;
                Assert.IsFalse(DropPointMapper.IsSurfaceValid(surface));
                Assert.IsFalse(DropPointMapper.IsInsideHost(surface), "几何无效时不得判定为画布内");
                Assert.IsFalse(DropPointMapper.TryMapToWorld(surface, out x, out y));
                Assert.IsFalse(DropPointMapper.TryMapToNodeOrigin(surface, out x, out y));
            }
        }
    }
}
