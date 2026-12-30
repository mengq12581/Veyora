using System;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Core.Geometry;

namespace Veyora.Tests
{
    /// <summary>
    /// 验证 <see cref="OperationResult"/> 失败分类契约与几何坐标系类型边界。
    /// </summary>
    [TestClass]
    public sealed class OperationResultTests
    {
        [TestMethod]
        public void Ok_Result_HasSuccessAndNoneFailureKind()
        {
            OperationResult<int> result = OperationResult<int>.Ok(42, "ok");

            Assert.IsTrue(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.None, result.FailureKind);
            Assert.AreEqual(42, result.Value);
            Assert.AreEqual(string.Empty, result.ErrorCode);
            Assert.AreEqual("ok", result.Message);
        }

        [TestMethod]
        public void Fail_DistinguishesBusinessNgAlgorithmCancelAndDeviceFault()
        {
            OperationResult ng = OperationResult.Fail(OperationFailureKind.BusinessNg, "NG_OFFSET", "偏移超差");
            OperationResult algo = OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "ALGO_EMPTY", "图像无效");
            OperationResult canceled = OperationResult.Fail(OperationFailureKind.UserCanceled, "USER_STOP", "用户取消");
            OperationResult fault = OperationResult.Fail(OperationFailureKind.DeviceFault, "CAM_TIMEOUT", "相机采图超时");

            Assert.IsFalse(ng.IsSuccess);
            Assert.AreEqual(OperationFailureKind.BusinessNg, ng.FailureKind);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, algo.FailureKind);
            Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
            Assert.AreEqual(OperationFailureKind.DeviceFault, fault.FailureKind);
        }

        [TestMethod]
        [ExpectedException(typeof(ArgumentException))]
        public void Fail_WithNoneFailureKind_ThrowsArgumentException()
        {
            OperationResult.Fail(OperationFailureKind.None, "INVALID", "不允许以 None 作为失败分类");
        }

        [TestMethod]
        public void GeometryPrimitives_ComputeDimensionsAndFormatWithUnits()
        {
            ImageCoordinate pixel = new ImageCoordinate(120.5, 240.25);
            Point2D physical = new Point2D(12.345, -6.789);
            ImageRectanglePx rect = new ImageRectanglePx(10.0, 20.0, 50.0, 100.0);

            Assert.AreEqual(120.5, pixel.RowPx, 1e-9);
            Assert.AreEqual(240.25, pixel.ColumnPx, 1e-9);
            Assert.AreEqual(12.345, physical.XMm, 1e-9);
            Assert.AreEqual(-6.789, physical.YMm, 1e-9);
            Assert.AreEqual(80.0, rect.WidthPx, 1e-9);
            Assert.AreEqual(40.0, rect.HeightPx, 1e-9);
            StringAssert.Contains(pixel.ToString(), "px");
            StringAssert.Contains(physical.ToString(), "mm");
        }
    }
}
