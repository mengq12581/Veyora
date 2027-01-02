using System.Threading;
using System.Threading.Tasks;

namespace Veyora.Studio.Wpf.Services
{
    /// <summary>
    /// 可取消异步工程访问网关（派生自 <see cref="IStudioProjectGateway"/>，保持全部既有同步调用与测试替身兼容）。
    /// 实现须把工程包校验、解压、升级、压缩与哈希计算移出 UI 线程，并在取消或失败时保持当前会话与原件零污染；
    /// 同步与异步入口共用同一串行门锁，严禁并发重叠打开/保存。
    /// </summary>
    public interface IStudioAsyncProjectGateway : IStudioProjectGateway
    {
        /// <summary>异步新建内存中的空工程（schemaVersion 3、一个空流程）。</summary>
        Task<StudioProjectSessionData> CreateNewAsync(CancellationToken cancellationToken);

        /// <summary>异步打开工程文件：<c>.VY</c> 单文件包或旧 <c>*.rvproj.json</c>（旧工程只读导入）。</summary>
        Task<StudioProjectSessionData> OpenAsync(string path, CancellationToken cancellationToken);

        /// <summary>异步只读导入旧 <c>*.rvproj.json</c> 工程并在内存中处理，原文件字节不变。</summary>
        Task<StudioProjectSessionData> ImportLegacyJsonAsync(string path, CancellationToken cancellationToken);

        /// <summary>异步将当前会话保存到指定的原生 <c>.VY</c> 路径；取消或失败不得破坏既有目标原件与内存现场。</summary>
        Task<StudioProjectSessionData> SaveAsync(StudioProjectSessionData session, string nativePath, CancellationToken cancellationToken);
    }
}
