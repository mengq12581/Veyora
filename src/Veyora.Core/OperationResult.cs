using System;

namespace Veyora.Core
{
    /// <summary>
    /// 操作失败分类。明确区分产品 NG、算法失败、用户取消与设备/系统故障。
    /// </summary>
    public enum OperationFailureKind
    {
        /// <summary>
        /// 无失败（操作成功）。
        /// </summary>
        None = 0,

        /// <summary>
        /// 业务判定失败（如产品 NG），属于正常检测结果而非系统异常。
        /// </summary>
        BusinessNg = 1,

        /// <summary>
        /// 算法执行失败（算子报错、图像无效或检测超时）。
        /// </summary>
        AlgorithmFailed = 2,

        /// <summary>
        /// 用户主动取消操作。
        /// </summary>
        UserCanceled = 3,

        /// <summary>
        /// 设备通信、硬件或系统故障。
        /// </summary>
        DeviceFault = 4,

        /// <summary>
        /// 参数或配置校验失败。
        /// </summary>
        ValidationError = 5
    }

    /// <summary>
    /// 无返回值的统一操作结果契约。
    /// </summary>
    public class OperationResult
    {
        /// <summary>
        /// 初始化操作结果。
        /// </summary>
        protected OperationResult(
            bool isSuccess,
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            IsSuccess = isSuccess;
            FailureKind = failureKind;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>
        /// 指示操作是否成功。
        /// </summary>
        public bool IsSuccess { get; }

        /// <summary>
        /// 失败分类；成功时恒为 <see cref="OperationFailureKind.None"/>。
        /// </summary>
        public OperationFailureKind FailureKind { get; }

        /// <summary>
        /// 结构化错误码（便于日志检索与上位机联动）。
        /// </summary>
        public string ErrorCode { get; }

        /// <summary>
        /// 面向诊断与界面的说明文本。
        /// </summary>
        public string Message { get; }

        /// <summary>
        /// 创建成功结果。
        /// </summary>
        public static OperationResult Ok(string message = "")
        {
            return new OperationResult(true, OperationFailureKind.None, string.Empty, message);
        }

        /// <summary>
        /// 创建失败结果。
        /// </summary>
        public static OperationResult Fail(
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            if (failureKind == OperationFailureKind.None)
            {
                throw new ArgumentException("失败结果必须指定非 None 的失败分类。", nameof(failureKind));
            }

            return new OperationResult(false, failureKind, errorCode, message);
        }
    }

    /// <summary>
    /// 带返回值的统一操作结果契约。
    /// </summary>
    /// <typeparam name="T">成功时携带的数据类型。</typeparam>
    public sealed class OperationResult<T> : OperationResult
    {
        private OperationResult(
            bool isSuccess,
            T value,
            OperationFailureKind failureKind,
            string errorCode,
            string message)
            : base(isSuccess, failureKind, errorCode, message)
        {
            Value = value;
        }

        /// <summary>
        /// 成功时的数据载荷；失败时为类型默认值。
        /// </summary>
        public T Value { get; }

        /// <summary>
        /// 创建携带数据载荷的成功结果。
        /// </summary>
        public static OperationResult<T> Ok(T value, string message = "")
        {
            return new OperationResult<T>(true, value, OperationFailureKind.None, string.Empty, message);
        }

        /// <summary>
        /// 创建失败结果。
        /// </summary>
        public new static OperationResult<T> Fail(
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            if (failureKind == OperationFailureKind.None)
            {
                throw new ArgumentException("失败结果必须指定非 None 的失败分类。", nameof(failureKind));
            }

            return new OperationResult<T>(false, default(T), failureKind, errorCode, message);
        }
    }
}
