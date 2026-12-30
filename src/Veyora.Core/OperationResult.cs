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
        internal const string CanceledErrorCode = "USER_CANCELED";

        internal const string DefaultCanceledMessage = "操作已取消";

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

        /// <summary>
        /// 创建用户取消结果。
        /// </summary>
        public static OperationResult Canceled(string message = DefaultCanceledMessage)
        {
            return new OperationResult(
                false,
                OperationFailureKind.UserCanceled,
                CanceledErrorCode,
                string.IsNullOrWhiteSpace(message) ? DefaultCanceledMessage : message);
        }

        /// <summary>
        /// 将异常映射为失败结果：<see cref="OperationCanceledException"/> 自动归为用户取消，
        /// 其余异常使用调用方指定分类并保留上下文与异常类型信息。
        /// </summary>
        public static OperationResult FromException(
            Exception ex,
            string context,
            OperationFailureKind defaultKind = OperationFailureKind.AlgorithmFailed)
        {
            OperationFailureKind failureKind;
            string errorCode;
            string message;
            DescribeException(ex, context, defaultKind, out failureKind, out errorCode, out message);
            return new OperationResult(false, failureKind, errorCode, message);
        }

        /// <summary>
        /// 统一异常描述规则，供泛型与非泛型结果复用，避免两处映射口径漂移。
        /// </summary>
        internal static void DescribeException(
            Exception ex,
            string context,
            OperationFailureKind defaultKind,
            out OperationFailureKind failureKind,
            out string errorCode,
            out string message)
        {
            if (ex == null)
            {
                throw new ArgumentNullException(nameof(ex));
            }

            string trimmedContext = context == null ? string.Empty : context.Trim();
            if (ex is OperationCanceledException)
            {
                failureKind = OperationFailureKind.UserCanceled;
                errorCode = CanceledErrorCode;
                message = JoinContextAndDetail(trimmedContext, ex.Message);
                return;
            }

            if (defaultKind == OperationFailureKind.None)
            {
                throw new ArgumentException("异常映射必须指定非 None 的默认失败分类。", nameof(defaultKind));
            }

            failureKind = defaultKind;
            errorCode = "EX_" + ex.GetType().Name;
            string detail = ex.GetType().Name;
            if (!string.IsNullOrWhiteSpace(ex.Message))
            {
                detail += ": " + ex.Message;
            }

            if (ex.InnerException != null)
            {
                detail += " | 内部异常 " + ex.InnerException.GetType().Name;
                if (!string.IsNullOrWhiteSpace(ex.InnerException.Message))
                {
                    detail += ": " + ex.InnerException.Message;
                }
            }

            message = JoinContextAndDetail(trimmedContext, detail);
        }

        private static string JoinContextAndDetail(string context, string detail)
        {
            string safeDetail = detail ?? string.Empty;
            if (string.IsNullOrEmpty(context))
            {
                return safeDetail;
            }

            return string.IsNullOrEmpty(safeDetail) ? context : context + ": " + safeDetail;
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
        /// 数据载荷；普通失败时为类型默认值，业务 NG 可经 <see cref="FailWithValue"/> 携带完整实测载荷。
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

        /// <summary>
        /// 创建失败但携带完整实测载荷的结果（用于业务 NG 分支保留偏距、灰度等数据）。
        /// </summary>
        public static OperationResult<T> FailWithValue(
            T value,
            OperationFailureKind failureKind,
            string errorCode,
            string message)
        {
            if (failureKind == OperationFailureKind.None)
            {
                throw new ArgumentException("失败结果必须指定非 None 的失败分类。", nameof(failureKind));
            }

            return new OperationResult<T>(false, value, failureKind, errorCode, message);
        }

        /// <summary>
        /// 创建携带默认载荷的用户取消结果。
        /// </summary>
        public new static OperationResult<T> Canceled(string message = DefaultCanceledMessage)
        {
            return new OperationResult<T>(
                false,
                default(T),
                OperationFailureKind.UserCanceled,
                CanceledErrorCode,
                string.IsNullOrWhiteSpace(message) ? DefaultCanceledMessage : message);
        }

        /// <summary>
        /// 将异常映射为携带默认载荷的失败结果；取消类异常自动归为用户取消。
        /// </summary>
        public new static OperationResult<T> FromException(
            Exception ex,
            string context,
            OperationFailureKind defaultKind = OperationFailureKind.AlgorithmFailed)
        {
            OperationFailureKind failureKind;
            string errorCode;
            string message;
            DescribeException(ex, context, defaultKind, out failureKind, out errorCode, out message);
            return new OperationResult<T>(false, default(T), failureKind, errorCode, message);
        }
    }
}
