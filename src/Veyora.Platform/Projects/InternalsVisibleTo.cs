using System.Runtime.CompilerServices;

// 仅供离线测试注入文件操作故障，覆盖工程包原子写入的替换失败与清理异常诊断分支。
[assembly: InternalsVisibleTo("Veyora.Tests")]
