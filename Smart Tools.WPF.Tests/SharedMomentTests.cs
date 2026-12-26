using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public sealed class SharedMomentTests
    {
        /// <summary>Unrelated frames: random hashes differ in about 32 bits.</summary>
        private static ulong[] Frames(int count, int seed)
        {
            var random = new Random(seed);
            return Enumerable.Range(0, count).Select(_ => (ulong)random.NextInt64()).ToArray();
        }

        private static ulong[] Blank(ulong[] like) => Enumerable.Repeat(ulong.MaxValue, like.Length).ToArray();

        [Fact]
        public void ClipCutFromALongerVideoStartsWhereItWasCut()
        {
            var full = Frames(200, 1);
            var clip = full.Skip(120).Take(40).Select(h => h ^ 0b101UL).ToArray();   // re-encoded: a few bits off

            var moment = SharedMoment.Find(clip, full, Blank(full), 4);

            Assert.Equal(new SharedMoment(0, 30), moment);
            Assert.Equal(new SharedMoment(30, 0), SharedMoment.Find(full, clip, Blank(clip), 4));
        }

        [Fact]
        public void PartialOverlapStartsAtTheSharedStretch()
        {
            var all = Frames(100, 2);
            var left = all.Take(60).ToArray();
            var right = all.Skip(40).ToArray();

            Assert.Equal(new SharedMoment(10, 0), SharedMoment.Find(left, right, Blank(right), 4));
        }

        [Fact]
        public void MirroredCopyIsFoundThroughTheMirroredFrames()
        {
            var full = Frames(80, 3);
            var clip = full.Skip(20).Take(30).ToArray();

            Assert.Equal(new SharedMoment(0, 5), SharedMoment.Find(clip, Frames(80, 4), full, 4));
        }

        [Fact]
        public void UnrelatedOrBlankVideosShareNothing()
        {
            var other = Frames(80, 6);
            Assert.Null(SharedMoment.Find(Frames(80, 5), other, Blank(other), 4));
            Assert.Null(SharedMoment.Find(Blank(other), Blank(other), Blank(other), 4));
        }

        [Fact]
        public void StillPictureDoesNotShift()
        {
            var still = Enumerable.Repeat(0x0F0F0F0F0F0F0F0FUL, 40).ToArray();

            Assert.Equal(new SharedMoment(0, 0), SharedMoment.Find(still, still, Blank(still), 4));
        }

        [Fact]
        public void CopyWithALogoIsFoundThroughItsQuarters()
        {
            var full = Frames(60, 7);
            var quarters = Frames(240, 8).Select(h => (h & 0x00FFFF00FFFF0000UL) | 0x5500005500005555UL).ToArray();
            var logo = Frames(20, 9);   // whole frames no longer agree
            var logoQuarters = quarters.Skip(30 * 4).Take(20 * 4).Select((h, i) => i % 4 == 0 ? ~h : h).ToArray();

            Assert.Null(SharedMoment.Find(logo, full, Blank(full), 4));
            Assert.Equal(new SharedMoment(0, 7.5), SharedMoment.Find(new[] { new MomentRow(logo, full, logoQuarters, quarters) }, 4));
        }
    }
}
