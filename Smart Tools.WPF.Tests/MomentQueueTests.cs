using System.IO;
using Smart_Tools.WPF.Controllers;

namespace Smart_Tools.WPF.Tests
{
    public sealed class MomentQueueTests : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("moments").FullName;
        private readonly List<MomentPair> _started = new();
        private TaskCompletionSource<MomentResult> _running = new();

        public void Dispose() => Directory.Delete(_dir, true);

        private string Video(string name)
        {
            string path = Path.Combine(_dir, name);
            if (!File.Exists(path)) File.WriteAllText(path, name);
            return path;
        }

        private MomentPair Pair(string a, string b) => new(Video(a), Video(b), 10, 20);

        private MomentStore Store() => new(Path.Combine(_dir, "moments.json"));

        private MomentQueue Queue() => new(Store(), (pair, _, token) =>
        {
            _started.Add(pair);
            var done = _running = new TaskCompletionSource<MomentResult>();
            token.Register(() => done.TrySetCanceled(token));
            return done.Task;
        });

        private void Finish(double left, double right) => _running.SetResult(new MomentResult(true, new SharedMoment(left, right)));

        [Fact]
        public void StoredMomentsSurviveARestartAndAreNotComputedAgain()
        {
            var pair = Pair("a", "b");
            Queue().SetPairs(new[] { pair });
            Finish(1, 5);

            Queue().SetPairs(new[] { pair });
            Assert.Single(_started);
            Assert.True(Store().TryGet(pair, out var moment));
            Assert.Equal(new SharedMoment(1, 5), moment);
            Assert.True(Store().TryGet(new MomentPair(pair.Right, pair.Left, 20, 10), out var swapped));
            Assert.Equal(new SharedMoment(5, 1), swapped);
        }

        [Fact]
        public void AChangedFileIsComputedAgain()
        {
            var pair = Pair("a", "b");
            Queue().SetPairs(new[] { pair });
            Finish(1, 5);

            File.AppendAllText(pair.Right, "more");
            Assert.False(Store().TryGet(pair, out _));
        }

        [Fact]
        public async Task TheRequestedPairGoesFirstAndTheInterruptedOneFollows()
        {
            var first = Pair("a", "b");
            var second = Pair("a", "c");
            var asked = Pair("a", "d");
            var queue = Queue();
            queue.SetPairs(new[] { first, second });

            var answer = queue.RequestAsync(asked, CancellationToken.None);
            await WaitFor(() => _started.Count == 2);
            Assert.Equal(asked, _started[1]);
            Finish(2, 3);
            Assert.Equal(new SharedMoment(2, 3), await answer);
            await WaitFor(() => _started.Count == 3);
            Assert.Equal(first, _started[2]);
        }

        [Fact]
        public async Task PauseStopsTheReadingAndResumeStartsItAgain()
        {
            var pair = Pair("a", "b");
            var queue = Queue();
            queue.SetPairs(new[] { pair });

            await queue.PauseAsync();
            Assert.Single(_started);
            Assert.Equal(1, queue.Left);
            queue.Resume();
            Assert.Equal(2, _started.Count);
        }

        [Fact]
        public void AnUnreadablePairIsNotRetriedInTheBackground()
        {
            var pair = Pair("a", "b");
            var queue = Queue();
            queue.SetPairs(new[] { pair });
            _running.SetResult(default);

            queue.SetPairs(new[] { pair });
            Assert.Single(_started);
            Assert.False(Store().TryGet(pair, out _));
        }

        [Fact]
        public async Task WhileHeldOnlyTheRequestedPairIsRead()
        {
            var background = Pair("a", "b");
            var asked = Pair("a", "c");
            var queue = Queue();
            queue.SetPairs(new[] { background });
            var answer = queue.RequestAsync(asked, CancellationToken.None);
            await WaitFor(() => _started.Count == 2);

            queue.HoldBackground = true;
            Finish(2, 3);
            await answer;
            await Task.Delay(100);
            Assert.Equal(2, _started.Count);

            queue.HoldBackground = false;
            await WaitFor(() => _started.Count == 3);
            Assert.Equal(background, _started[2]);
        }

        private static async Task WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
            Assert.True(condition());
        }
    }
}
