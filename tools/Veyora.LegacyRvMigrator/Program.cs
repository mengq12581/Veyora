using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using Veyora.Flow;

namespace Veyora.LegacyRvMigrator
{
    /// <summary>仅在独立进程中加载可信沙箱。清单只用于验证输入，不用作转换数据源。</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length != 6 || args[0] != "--input" || args[2] != "--output" || args[4] != "--baseline")
            {
                Console.Error.WriteLine("--input file.RV|folder --output file.rvproj.json|folder --baseline trusted-golden-baseline");
                return 2;
            }
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                string input = Path.GetFullPath(args[1]);
                string output = Path.GetFullPath(args[3]);
                string baseline = Path.GetFullPath(args[5]);
                string sandbox = Path.Combine(baseline, "sandbox");
                var inventory = JArray.Parse(File.ReadAllText(Path.Combine(baseline, "rv-inventory.json")));
                Directory.SetCurrentDirectory(sandbox);
                Environment.SetEnvironmentVariable("PATH", sandbox + ";" + Environment.GetEnvironmentVariable("PATH"));
                AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
                {
                    string dll = Path.Combine(sandbox, new AssemblyName(e.Name).Name + ".dll");
                    return File.Exists(dll) ? Assembly.LoadFrom(dll) : null;
                };
                var reader = new LegacyReader(Assembly.LoadFrom(Path.Combine(sandbox, "VisionCore.dll")));
                bool batch = Directory.Exists(input);
                string[] paths = batch ? Directory.GetFiles(input, "*.RV") : new[] { input };
                if (paths.Length == 0)
                {
                    throw new InvalidDataException("目录内没有 RV");
                }
                foreach (string path in paths)
                {
                    string target = batch ? Path.Combine(output, Path.GetFileNameWithoutExtension(path) + ".rvproj.json") : output;
                    if (!target.EndsWith(".rvproj.json", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException(target);
                    }
                    byte[] bytes = File.ReadAllBytes(path);
                    using (var hash = SHA256.Create())
                    {
                        string digest = BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
                        if (!inventory.Any(entry => (string)entry["file"]["sha256"] == digest))
                        {
                            throw new InvalidDataException($"拒绝未验证的工程 {path} {digest}");
                        }
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var copy = new MemoryStream(bytes, false))
                    {
                        var project = reader.Load(copy, target);
                        File.WriteAllText(target, ProjectJson.Write(project), new UTF8Encoding(false));
                    }
                    Console.WriteLine(target);
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
