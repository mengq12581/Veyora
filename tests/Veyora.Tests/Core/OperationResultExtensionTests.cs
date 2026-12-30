using System;
using System.IO;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;

namespace Veyora.Tests.Core
{
    /// <summary>
    /// 验证 Slice 1A 对 <see cref="OperationResult"/> 的失败载荷、取消与异常映射增强。
    /// </summary>
    [TestClass]
    public sealed class OperationResultExtensionTests
    {
        [TestMethod]
        public void FailWithValue_PreservesMeasuredPayloadAndFailureMetadata()
        {
            double[] payload = { 12.5, 0.375, 201.0 };

            OperationResult<double[]> result = OperationResult<double[]>.FailWithValue(
                payload, OperationFailureKind.BusinessNg, "NG_OFFSET", "孔偏移超差");

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.BusinessNg, result.FailureKind);
            Assert.AreEqual("NG_OFFSET", result.ErrorCode);
            Assert.AreEqual("孔偏移超差", result.Message);
            Assert.AreSame(payload, result.Value);
        }

        [TestMethod]
        public void FailWithValue_WithNoneFailureKind_ThrowsArgumentException()
        {
            Assert.ThrowsException<ArgumentException>(
                () => OperationResult<int>.FailWithValue(1, OperationFailureKind.None, "INVALID", "不允许成功分类"));
        }

        [TestMethod]
        public void NonGeneric_Canceled_UsesUserCanceledAndDefaultMessage()
        {
            OperationResult result = OperationResult.Canceled();

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            Assert.AreEqual("USER_CANCELED", result.ErrorCode);
            Assert.AreEqual("操作已取消", result.Message);
        }

        [TestMethod]
        public void NonGeneric_Canceled_UsesCustomMessageAndNullFallback()
        {
            OperationResult custom = OperationResult.Canceled("用户点击停止");
            OperationResult nullMessage = OperationResult.Canceled(null);

            Assert.AreEqual("用户点击停止", custom.Message);
            Assert.AreEqual(OperationFailureKind.UserCanceled, custom.FailureKind);
            Assert.AreEqual("操作已取消", nullMessage.Message);
        }

        [TestMethod]
        public void Generic_Canceled_UsesUserCanceledAndDefaultPayload()
        {
            OperationResult<string> canceled = OperationResult<string>.Canceled("流程已中断");

            Assert.IsFalse(canceled.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, canceled.FailureKind);
            Assert.AreEqual("USER_CANCELED", canceled.ErrorCode);
            Assert.AreEqual("流程已中断", canceled.Message);
            Assert.IsNull(canceled.Value);
        }

        [TestMethod]
        public void FromException_MapsOperationCanceledExceptionToUserCanceled()
        {
            OperationResult result = OperationResult.FromException(
                new OperationCanceledException("用户取消"), "采集节点", OperationFailureKind.DeviceFault);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            Assert.AreEqual("USER_CANCELED", result.ErrorCode);
            StringAssert.Contains(result.Message, "采集节点");
            StringAssert.Contains(result.Message, "用户取消");
        }

        [TestMethod]
        public void FromException_MapsTaskCanceledExceptionToUserCanceled()
        {
            OperationResult result = OperationResult.FromException(
                new TaskCanceledException("等待超时取消"), "延时节点");

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            Assert.AreEqual("USER_CANCELED", result.ErrorCode);
        }

        [TestMethod]
        public void FromException_MapsOtherExceptionToDefaultKindWithContext()
        {
            OperationResult result = OperationResult.FromException(
                new InvalidOperationException("图像句柄为空"), "测圆节点");

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
            Assert.AreEqual("EX_InvalidOperationException", result.ErrorCode);
            StringAssert.Contains(result.Message, "测圆节点");
            StringAssert.Contains(result.Message, "InvalidOperationException");
            StringAssert.Contains(result.Message, "图像句柄为空");
        }

        [TestMethod]
        public void FromException_UsesExplicitDefaultKind()
        {
            OperationResult result = OperationResult.FromException(
                new IOException("串口已断开"), "通信通道", OperationFailureKind.DeviceFault);

            Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
            Assert.AreEqual("EX_IOException", result.ErrorCode);
            StringAssert.Contains(result.Message, "通信通道");
            StringAssert.Contains(result.Message, "串口已断开");
        }

        [TestMethod]
        public void FromException_PreservesInnerExceptionContext()
        {
            InvalidOperationException error = new InvalidOperationException(
                "包装失败", new TimeoutException("底层超时"));

            OperationResult result = OperationResult.FromException(error, "流程节点");

            StringAssert.Contains(result.Message, "包装失败");
            StringAssert.Contains(result.Message, "TimeoutException");
            StringAssert.Contains(result.Message, "底层超时");
        }

        [TestMethod]
        public void FromException_WithNullException_ThrowsArgumentNullException()
        {
            Assert.ThrowsException<ArgumentNullException>(() => OperationResult.FromException(null, "上下文"));
            Assert.ThrowsException<ArgumentNullException>(() => OperationResult<int>.FromException(null, "上下文"));
        }

        [TestMethod]
        public void FromException_WithNoneDefaultKindForNonCancellation_ThrowsArgumentException()
        {
            Assert.ThrowsException<ArgumentException>(() => OperationResult.FromException(
                new InvalidOperationException("错误"), "节点", OperationFailureKind.None));
        }

        [TestMethod]
        public void Generic_FromException_ReturnsFailedResultWithDefaultValue()
        {
            OperationResult<int> result = OperationResult<int>.FromException(
                new InvalidOperationException("算子异常"), "测量节点");

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.AlgorithmFailed, result.FailureKind);
            Assert.AreEqual("EX_InvalidOperationException", result.ErrorCode);
            Assert.AreEqual(0, result.Value);
            StringAssert.Contains(result.Message, "测量节点");
        }

        [TestMethod]
        public void Generic_FromException_MapsCancellationToUserCanceled()
        {
            OperationResult<int> result = OperationResult<int>.FromException(
                new OperationCanceledException("已取消"), "流程执行", OperationFailureKind.DeviceFault);

            Assert.IsFalse(result.IsSuccess);
            Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            Assert.AreEqual("USER_CANCELED", result.ErrorCode);
            Assert.AreEqual(0, result.Value);
        }

        [TestMethod]
        public void Existing_FailAndFailGeneric_KeepDefaultPayloadAndNoneGuard()
        {
            OperationResult<int> generic = OperationResult<int>.Fail(OperationFailureKind.BusinessNg, "NG", "判定 NG");

            Assert.IsFalse(generic.IsSuccess);
            Assert.AreEqual(0, generic.Value);
            Assert.ThrowsException<ArgumentException>(
                () => OperationResult<int>.Fail(OperationFailureKind.None, "INVALID", "不允许"));
        }
    }
}
