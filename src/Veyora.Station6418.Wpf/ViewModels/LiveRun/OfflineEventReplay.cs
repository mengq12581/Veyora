using System;
using System.IO;
using System.Linq;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Inspection;
using Veyora.Station6418.Wpf.Runtime;

namespace Veyora.Station6418.Wpf.ViewModels.LiveRun
{
    /// <summary>离线触发与帧序列。只接受当前配方点表中已核验的样图，不接入现场通道。</summary>
    public sealed class OfflineEventReplay
    {
        private readonly string _directory;
        private readonly LoadedPartManifest _manifest;
        private readonly StationRecipeCatalogItem _recipe;
        private readonly int[] _steps;
        private string _round;
        private bool _online = true;

        internal OfflineEventReplay(string root, StationRecipeCatalogItem recipe, string path)
        {
            _recipe = recipe;
            var points = recipe.Holes.Select(h => new HolePoint
            {
                Face = h.Face, Hole = h.HoleLabel, Color = h.TargetColor
            }).ToList();
            var result = PartManifestLoader.Load(new PartRecipe { Points = points }, path, default);
            if (!result.IsSuccess)
                throw new InvalidDataException(result.Message);
            _manifest = result.Value;
            _steps = new int[_manifest.Entries.Count];
            _directory = Directory.CreateDirectory(Path.Combine(root, "offline-events")).FullName;
        }

        public bool Begin(string id, string scan)
        {
            if (!_online || _round != null || string.IsNullOrWhiteSpace(id) || id.Length > 80 ||
                !id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
            // 先占用轮次。即使断线、扫码错误或进程重启，旧轮也不能重新进入。
            string path = Path.Combine(_directory, id + ".used");
            try
            {
                using (File.Open(path, FileMode.CreateNew)) { }
            }
            catch (IOException) when (File.Exists(path))
            {
                return false;
            }
            if (scan != _manifest.PartSerial)
                return false;
            Array.Clear(_steps, 0, _steps.Length);
            _round = id;
            return true;
        }

        public void Disconnect()
        {
            _online = false;
            _round = null;
        }

        // 同孔依次为锁前触发、锁前帧、锁后触发、锁后帧。不同孔允许交错，迟到旧帧不污染新轮。
        public bool Receive(string[] packet, bool frame)
        {
            if (!_online || _round == null || packet == null || packet.Length == 0 || packet[0] != _round)
                return false;
            var entry = packet.Length == 9 ? _manifest.Entries.FirstOrDefault(x => x.RequestId == packet[6]) : null;
            if (entry != null)
            {
                int index = _manifest.Entries.TakeWhile(x => x != entry).Count();
                int step = _steps[index];
                string image = step < 2 ? entry.PreImagePath : entry.PostImagePath;
                if (step < 4 && frame == (step % 2 == 1) && packet[1] == _recipe.Version &&
                    packet[2] == _recipe.ProductName && packet[3] == _manifest.CarrierId &&
                    packet[4] == _manifest.PartSerial && packet[5] == entry.HoleKey &&
                    packet[7] == (step / 2).ToString() && packet[8] == image)
                {
                    _steps[index]++;
                    return true;
                }
            }
            _round = null;
            return false;
        }

        internal string Seal(StationRecipeCatalogItem current)
        {
            if (current != _recipe || _round == null || _steps.Any(step => step != 4))
                return null;
            string path = Path.Combine(_directory, _round + ".tsv");
            _round = null;
            using (var output = new StreamWriter(File.Open(path, FileMode.CreateNew)))
            {
                output.WriteLine("carrier\tserial\tface\thole\trequest\tbefore\tafter");
                foreach (var entry in _manifest.Entries)
                    output.WriteLine(string.Join("\t", _manifest.CarrierId, _manifest.PartSerial, entry.Point.Face,
                        entry.Point.Hole, entry.RequestId, entry.PreImagePath, entry.PostImagePath));
            }
            return path;
        }
    }
}
