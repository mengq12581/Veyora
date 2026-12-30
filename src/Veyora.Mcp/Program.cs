using System;
using System.Threading;
using System.Threading.Tasks;

namespace Veyora.Mcp
{
    /// <summary>
    /// Veyora MCP 控制台入口骨架（后续阶段接入只读诊断、配方与离线回归工具）。
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (sender, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    cts.Cancel();
                };

                Console.WriteLine($"Veyora.Mcp 2.0 骨架已就绪（x64={Environment.Is64BitProcess}）。");

                await Task.CompletedTask.ConfigureAwait(false);
                return 0;
            }
        }
    }
}
