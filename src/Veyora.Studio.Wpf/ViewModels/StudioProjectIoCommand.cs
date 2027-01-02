using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

using CommunityToolkit.Mvvm.Input;

namespace Veyora.Studio.Wpf.ViewModels
{
    /// <summary>
    /// Studio 工程 I/O 命令：同时提供同步兼容执行（CaptureSynchronizationContext 不存在时的离屏/无消息循环测试进程）
    /// 与可取消异步执行（真实 WPF UI 线程，已安装 <see cref="DispatcherSynchronizationContext"/>）。
    /// <see cref="Execute"/> 在真实界面按可取消异步启动（不阻塞 UI 线程）；<see cref="ExecuteAsync"/> 供集成测试显式 await。
    /// </summary>
    public sealed class StudioProjectIoCommand : IRelayCommand
    {
        private readonly Action _executeSync;
        private readonly Func<Task> _executeAsync;
        private readonly Func<bool> _canExecute;

        /// <summary>创建工程 I/O 命令。</summary>
        /// <param name="executeSync">同步兼容执行（可为 null，此时始终异步）。</param>
        /// <param name="executeAsync">可取消异步执行。</param>
        /// <param name="canExecute">可用性判定。</param>
        public StudioProjectIoCommand(Action executeSync, Func<Task> executeAsync, Func<bool> canExecute)
        {
            if (executeAsync == null)
            {
                throw new ArgumentNullException(nameof(executeAsync));
            }

            _executeSync = executeSync;
            _executeAsync = executeAsync;
            _canExecute = canExecute;
        }

        /// <inheritdoc />
        public event EventHandler CanExecuteChanged;

        /// <inheritdoc />
        public bool CanExecute(object parameter)
        {
            return _canExecute == null || _canExecute();
        }

        /// <inheritdoc />
        public void Execute(object parameter)
        {
            // 仅真实 WPF 应用（Application 构造时安装 DispatcherSynchronizationContext）走异步；
            // 离屏 STA 视觉测试与 MSTest 无线程同步上下文，走同步兼容路径以保持确定性断言。
            if (_executeSync != null && !(SynchronizationContext.Current is System.Windows.Threading.DispatcherSynchronizationContext))
            {
                _executeSync();
                return;
            }

            _ = ExecuteAsync(parameter);
        }

        /// <summary>显式异步执行并返回可等待任务（供集成测试验证忙碌态、取消与有界收敛）。</summary>
        public Task ExecuteAsync(object parameter)
        {
            return _executeAsync();
        }

        /// <inheritdoc />
        public void NotifyCanExecuteChanged()
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
