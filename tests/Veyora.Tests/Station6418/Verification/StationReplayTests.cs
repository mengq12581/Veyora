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
    // 测试端独立生成事件，回放状态与检测由产线会话处理。
    [TestClass, DoNotParallelize]
    public sealed class StationEventReplayTests : StationFixture
    {
        [TestMethod]
        public void RejectTamperingAndReplayThenInspectInterleavedFrames() => Run(async () =>
        {
            await PrepareAsync("6418-products", "shift");
            Confirm = true;
            await Live.SwitchAsync(Live.Recipes[1]);
            var rows = File.ReadAllLines(Samples + "good.tsv").Skip(1).Select(x => x.Split('\t')).ToArray();
            var replay = Live.OpenReplay(Samples + "good.tsv");
            string round = null;
            bool Begin(string id, string scan = "SIM-001")
            {
                round = id;
                return replay.Begin(id, scan);
            }
            string[] Packet(int index, int stage)
            {
                var row = rows[index];
                return new[] { round, Live.PendingSelectedRecipe.Version, "SIM-A", row[0], row[1], row[2] + "/" + row[3],
                    row[4], stage.ToString(), Path.GetFullPath(Path.Combine(Samples, row[5 + stage])) };
            }
            Assert.IsFalse(Begin("scan", "wrong"));
            for (int field = 1; field <= 8; field++)
            {
                Assert.IsTrue(Begin("bad" + field));
                var packet = Packet(0, 0);
                Assert.IsTrue(replay.Receive(packet, false));
                packet[field] += "!";
                Assert.IsFalse(replay.Receive(packet, true));
                Assert.IsFalse(await Live.RunReplayAsync(replay));
            }
            for (int duplicate = 0; duplicate <= 1; duplicate++)
            {
                Assert.IsTrue(Begin("duplicate" + duplicate));
                var packet = Packet(0, 0);
                Assert.IsTrue(replay.Receive(packet, false));
                if (duplicate == 1)
                    Assert.IsTrue(replay.Receive(packet, true));
                Assert.IsFalse(replay.Receive(packet, duplicate == 1));
            }
            Assert.IsTrue(Begin("missing"));
            Assert.IsFalse(replay.Receive(Packet(0, 0), true));
            Assert.IsTrue(Begin("order"));
            Assert.IsFalse(replay.Receive(Packet(0, 1), false));
            Assert.IsTrue(Begin("offline"));
            var late = Packet(0, 0);
            Assert.IsTrue(replay.Receive(late, false));
            replay.Disconnect();
            Assert.IsFalse(replay.Receive(late, true));
            replay = Live.OpenReplay(Samples + "good.tsv");
            Assert.IsFalse(await Live.RunReplayAsync(replay));
            Assert.IsFalse(Begin("offline"));
            Assert.IsTrue(Begin("final"));
            Assert.IsFalse(replay.Receive(late, true));
            for (int step = 0; step < 4; step++)
                for (int index = 0; index < 6; index++)
                    Assert.IsTrue(replay.Receive(Packet(index, step / 2), step % 2 == 1));
            Assert.AreEqual(0, Directory.GetFiles(Root, "result.json", SearchOption.AllDirectories).Length);
            Assert.IsTrue(await Live.RunReplayAsync(replay), Live.Message);
            Assert.AreEqual(VerdictBannerState.Pass, Live.Verdict);
            Assert.AreEqual(6, Live.Session.Left.CompletedHoleCount);
            Assert.AreEqual(1, Directory.GetFiles(Root, "result.json", SearchOption.AllDirectories).Length);
            Assert.IsFalse(Live.OpenReplay(Samples + "good.tsv").Begin("final", "SIM-001"));
        });
    }

    [TestClass, DoNotParallelize]
    public sealed class StationMesOutboxTests : StationFixture
    {
        private sealed class Entry
        {
            public string State { get; set; } = "pending";
            public int Attempts { get; set; }
            public string Ticket { get; set; }
        }

        private sealed class Ledger
        {
            public Dictionary<string, Entry> Queue { get; set; } = new Dictionary<string, Entry>();
            public HashSet<string> Applied { get; set; } = new HashSet<string>();
            public List<string> Accepted { get; set; } = new List<string>();
            public List<string> Done { get; set; } = new List<string>();

            public string Send(string id, bool accept)
            {
                var item = Queue[id];
                if (item.State == "done" || item.State == "sending")
                    return null;
                item.Ticket = id + "/" + ++item.Attempts;
                item.State = "sending";
                if (accept)
                {
                    Accepted.Add(id);
                    Applied.Add(id);
                }
                return item.Ticket;
            }

            public bool Reply(string id, string ticket, bool ok)
            {
                if (!Queue.TryGetValue(id, out var item) || item.Ticket != ticket ||
                    (item.State != "sending" && item.State != "uncertain"))
                    return false;
                item.State = ok ? "done" : "failed";
                if (ok)
                    Done.Add(id);
                return true;
            }

            public void Timeout(string id)
            {
                Assert.AreEqual("sending", Queue[id].State);
                Queue[id].State = "uncertain";
            }
        }

        private Ledger Restart(Ledger ledger, string phase)
        {
            string path = Path.Combine(Root, phase + ".json");
            File.WriteAllText(path, JsonConvert.SerializeObject(ledger));
            return JsonConvert.DeserializeObject<Ledger>(File.ReadAllText(path));
        }

        [TestMethod]
        public void EnqueueSendRecoverAudit() => Run(async () =>
        {
            await PrepareAsync("6418-products", "shift");
            for (int i = 0; i < 4; i++)
                await InspectAsync(true);
            var ledger = new Ledger();
            for (int scan = 0; scan < 2; scan++)
            {
                await Model.History.SearchAsync();
                foreach (var run in Model.History.Runs)
                {
                    var detail = await new TraceArchiveService(Root).LoadRunDetailAsync(run.Summary, default);
                    Assert.AreEqual(run.Summary.Id, detail.Value.Id);
                    Assert.IsTrue(detail.Value.Rows.All(h => h.Serial == "SIM-003"));
                    if (!ledger.Queue.ContainsKey(run.Summary.Id))
                        ledger.Queue.Add(run.Summary.Id, new Entry());
                }
            }
            Assert.AreEqual(4, ledger.Queue.Count);
            ledger = Restart(ledger, "enqueue");
            var ids = ledger.Queue.Keys.ToArray();
            string a = ids[0], b = ids[1], c = ids[2], d = ids[3];
            Assert.IsFalse(ledger.Reply(a, "unknown", true));
            string ok = ledger.Send(a, true);
            Assert.IsTrue(ledger.Reply(a, ok, true));
            Assert.IsFalse(ledger.Reply(a, ok, true));
            Assert.IsTrue(ledger.Reply(b, ledger.Send(b, false), false));
            string held = ledger.Send(c, true);
            Assert.IsNull(ledger.Send(c, true));
            ledger.Timeout(c);
            string lost = ledger.Send(d, true);
            Assert.IsFalse(ledger.Reply(c, lost, true));
            Assert.IsFalse(ledger.Reply(d, held, true));
            ledger = Restart(ledger, "send");
            Assert.AreEqual("failed", ledger.Queue[b].State);
            Assert.AreEqual("uncertain", ledger.Queue[c].State);
            ledger.Timeout(d);
            Assert.IsTrue(ledger.Reply(c, held, true));
            string obsolete = ledger.Send(b, false);
            ledger.Timeout(b);
            string current = ledger.Send(b, true);
            Assert.IsFalse(ledger.Reply(b, obsolete, true));
            Assert.IsTrue(ledger.Reply(b, current, true));
            string retry = ledger.Send(d, true);
            Assert.IsFalse(ledger.Reply(d, lost, true));
            Assert.IsTrue(ledger.Reply(d, retry, true));
            ledger = Restart(ledger, "recover");
            foreach (string id in ids)
                Assert.IsNull(ledger.Send(id, true));
            ledger = Restart(ledger, "audit");
            Assert.AreEqual(7, ledger.Queue.Values.Sum(x => x.Attempts));
            Assert.AreEqual(5, ledger.Accepted.Count);
            Assert.AreEqual(4, ledger.Applied.Count);
            CollectionAssert.AreEquivalent(ids, ledger.Done);
        });
    }
}
