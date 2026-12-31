using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Veyora.Station6418.Domain.Archive;
using Veyora.Station6418.Domain.Statistics;
using Veyora.Station6418.Wpf;
using Veyora.Station6418.Wpf.Runtime;
using Veyora.Station6418.Wpf.Services;
using Veyora.Station6418.Wpf.ViewModels;
using Veyora.Station6418.Wpf.ViewModels.LiveRun;
using Veyora.Station6418.Wpf.ViewModels.Dialogs;
using Veyora.Station6418.Wpf.Views.Dialogs;
using Veyora.Tests.Station6418.SubPages;
using Veyora.Tests.Wpf.CommonUi;
using Veyora.Wpf.Common.Controls;
using Veyora.Wpf.Common.Themes;

namespace Veyora.Tests.Station6418.Verification
{
    [TestClass, DoNotParallelize]
    public sealed class StationPairTests : StationFixture
    {
        private static byte[] Pixels(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var rgb = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
                var bytes = new byte[rgb.PixelWidth * 3 * rgb.PixelHeight];
                rgb.CopyPixels(bytes, rgb.PixelWidth * 3, 0);
                return bytes;
            }
        }

        [TestMethod]
        public void InterleavedIdentityAndImmutableImages() => Run(async () =>
        {
            await PrepareAsync();
            Live.SetManifest(Samples + "other.tsv");
            await Live.StartAsync();
            Assert.AreEqual(VerdictBannerState.Fault, Live.Verdict);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(Root).Length);
            var frozen = new Dictionary<string, byte[]>();
            var annotated = new Dictionary<string, byte[]>();
            var identities = new HashSet<string>();
            for (int i = 0; i < 4; i++)
            {
                bool good = i % 2 == 0;
                string manifest = Samples + (good ? "good.tsv" : "mixed.tsv");
                var source = File.ReadAllLines(manifest).Skip(1).Select(line => line.Split('\t')).ToDictionary(f => f[4]);
                Live.SetManifest(manifest);
                await InspectAsync(good);
                Assert.IsTrue(identities.Add(Live.Session.Left.RunId));
                foreach (var row in Live.Holes)
                {
                    var p = row.Point;
                    var expected = source[p.RequestId];
                    Assert.AreEqual(expected[0], p.CarrierId);
                    Assert.AreEqual(expected[1], p.PartSerial);
                    Assert.AreEqual(expected[2] + "/" + expected[3], p.HoleKey);
                    for (int stage = 0; stage < 2; stage++)
                    {
                        string raw = stage == 0 ? p.PreRawFile : p.PostRawFile;
                        string jpg = stage == 0 ? p.PreAnnotatedFile : p.PostAnnotatedFile;
                        if (stage == 1 && p.AfterStatus == "SKIP")
                        {
                            Assert.IsNull(raw);
                            Assert.IsNull(jpg);
                            continue;
                        }
                        string folder = Path.Combine(Root, p.RunFolder);
                        string pngPath = Path.Combine(folder, raw);
                        string jpgPath = Path.Combine(folder, jpg);
                        CollectionAssert.AreEqual(Pixels(Path.Combine(Samples, expected[5 + stage])), Pixels(pngPath));
                        string key = p.PartSerial + p.HoleKey + stage;
                        byte[] overlay = File.ReadAllBytes(jpgPath);
                        if (annotated.TryGetValue(key, out byte[] prior))
                            CollectionAssert.AreEqual(prior, overlay);
                        annotated[key] = overlay;
                        frozen.Add(pngPath, File.ReadAllBytes(pngPath));
                        frozen.Add(jpgPath, overlay);
                    }
                }
            }
            Live.SetManifest(Samples + "incomplete.tsv");
            await InspectAsync(false);
            Live.Locate(Live.Holes[0]);
            await Live.ImagesReady;
            Assert.AreEqual("SKIP", Live.Selected.Point.BeforeStatus);
            Assert.IsNull(Live.Pre);
            Assert.IsNull(Live.Post);
            foreach (var file in frozen)
                CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
        });
    }

    [TestClass, DoNotParallelize]
    public sealed class StationBoundaryAndAuditTests
    {
        [TestMethod]
        public void RuntimeAssemblyAndWorkspace()
        {
            var assembly = typeof(MainWindow).Assembly;
            var metadata = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(assembly.Location));
            foreach (string forbidden in new[] { "System.Windows.Forms", "WindowsFormsHost", "WindowsFormsIntegration",
                "HandyControl", "BinaryFormatter", "LegacyRvMigrator" })
            {
                Assert.IsFalse(assembly.GetReferencedAssemblies().Any(a => a.Name.Contains(forbidden)), forbidden);
                Assert.IsFalse(metadata.Contains(forbidden), forbidden);
            }
            // PerMonitorV2 声明必须真正嵌入可执行文件清单，而不是只存在于未被引用的 app.manifest 文本。
            Assert.IsTrue(metadata.Contains("PerMonitorV2"), "可执行文件缺少 PerMonitorV2 DPI 感知清单");
            using (var audit = Process.Start(new ProcessStartInfo("git", @"--no-optional-locks -C E:\jst\6418 status --porcelain")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            }))
            {
                string status = audit.StandardOutput.ReadToEnd().Trim();
                Assert.IsTrue(audit.WaitForExit(10000));
                Assert.AreEqual(0, audit.ExitCode);
                Assert.IsTrue(status == "" || status == "?? src/RexVision.rar", status);
            }
            using (var scan = Process.Start(new ProcessStartInfo(@"E:\HermesWorkMemory\tools\TsafeWriter.exe", @"scan E:\jst\6418new")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            }))
            {
                string result = scan.StandardOutput.ReadToEnd();
                Assert.IsTrue(scan.WaitForExit(30000));
                Assert.AreEqual(0, scan.ExitCode, result);
            }
        }
    }
}
