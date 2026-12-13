using Smart_Tools.WPF.Controllers;
using System.IO;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public sealed class ScanSessionTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("st-scan").FullName;

        public void Dispose() => Directory.Delete(_dir, true);

        private SavedScanFile Make(string name, bool selected = false, bool keep = false)
        {
            string path = Path.Combine(_dir, name);
            File.WriteAllText(path, name);
            var info = new FileInfo(path);
            return new SavedScanFile { Path = path, Size = info.Length, Modified = info.LastWriteTime, Selected = selected, Keep = keep };
        }

        private static SavedScan Scan(params SavedScanFile[] files) =>
            new() { SavedAt = DateTime.Now, Groups = { new SavedScanGroup { Files = files.ToList() } } };

        [Fact]
        public void SaveAndLoadRoundTrips_AndAnEmptyListRemovesTheFile()
        {
            string file = Path.Combine(_dir, "r.json");
            ScanSession.Save(file, Scan(Make("a #1 %.mp4", keep: true), Make("b.mov", selected: true)));
            var loaded = ScanSession.Load(file)!;
            Assert.True(loaded.Groups[0].Files[1].Selected);
            Assert.Equal(0, ScanSession.Check(loaded).LeftOut);
            ScanSession.Save(file, new SavedScan());
            Assert.False(File.Exists(file));
            Assert.Null(ScanSession.Load(file));
        }

        [Fact]
        public void DeletedAndChangedFilesAreLeftOut_AndLonelyGroupsDropped()
        {
            var scan = Scan(Make("a", keep: true), Make("b", selected: true), Make("c", selected: true));
            File.Delete(scan.Groups[0].Files[1].Path);
            File.AppendAllText(scan.Groups[0].Files[2].Path, "more");
            var check = ScanSession.Check(scan);
            Assert.Equal(2, check.LeftOut);
            Assert.Empty(scan.Groups);
        }

        [Fact]
        public void LosingTheKeptCopyUnticksTheGroup()
        {
            var scan = Scan(Make("a", keep: true), Make("b", selected: true), Make("c"));
            File.Delete(scan.Groups[0].Files[0].Path);
            ScanSession.Check(scan);
            Assert.All(scan.Groups[0].Files, f => Assert.False(f.Selected));
        }

        [Fact]
        public void AMissingDriveLeavesEverythingAlone()
        {
            var scan = Scan(new SavedScanFile { Path = @"\\no-such-server-xyz\share\a.mp4" }, Make("b"));
            var check = ScanSession.Check(scan);
            Assert.Single(check.MissingDrives);
            Assert.Equal(2, scan.Groups[0].Files.Count);
        }
    }
}
