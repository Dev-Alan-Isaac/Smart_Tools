using System.IO;
using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class KeptCopiesTests
    {
        private static FileInfo Make(TempDir d, string name)
        {
            File.WriteAllText(d.File(name), "same text");
            var info = new FileInfo(d.File(name));
            _ = info.Length;   // reads size and date now, like a scan does
            return info;
        }

        private static Func<FileInfo, bool> Guard(FileInfo[] group, params FileInfo[] going) =>
            KeptCopies.Guard(new[] { group }, going, f => (f.FullName, f.Length, f.LastWriteTime));

        [Fact]
        public void A_copy_may_go_while_the_kept_one_is_there()
        {
            using var d = new TempDir();
            var keep = Make(d, "a"); var copy = Make(d, "b");
            Assert.True(Guard(new[] { keep, copy }, copy)(copy));
        }

        [Fact]
        public void The_last_copy_stays_when_the_kept_one_was_deleted_after_the_check_was_made()
        {
            using var d = new TempDir();
            var keep = Make(d, "a"); var copy = Make(d, "b");
            var guard = Guard(new[] { keep, copy }, copy);
            File.Delete(d.File("a"));
            Assert.False(guard(copy));
        }

        [Fact]
        public void The_copy_stays_when_the_kept_one_was_changed()
        {
            using var d = new TempDir();
            var keep = Make(d, "a"); var copy = Make(d, "b");
            File.WriteAllText(d.File("a"), "");
            Assert.False(Guard(new[] { keep, copy }, copy)(copy));
        }

        [Fact]
        public void One_unselected_file_left_is_enough()
        {
            using var d = new TempDir();
            var gone = Make(d, "a"); var other = Make(d, "b"); var copy = Make(d, "c");
            File.Delete(d.File("a"));
            Assert.True(Guard(new[] { gone, other, copy }, copy)(copy));
        }

        [Fact]
        public void A_whole_group_the_user_chose_to_delete_may_go()
        {
            using var d = new TempDir();
            var a = Make(d, "a"); var b = Make(d, "b");
            Assert.True(Guard(new[] { a, b }, a, b)(a));
        }

        [Fact]
        public async Task ThenAlways_cleans_up_after_success_and_after_an_error()
        {
            int cleaned = 0;
            Assert.Equal(5, await Task.FromResult(5).ThenAlways(() => cleaned++));
            await Assert.ThrowsAsync<IOException>(() => Task.FromException<int>(new IOException()).ThenAlways(() => cleaned++));
            Assert.Equal(2, cleaned);
        }
    }
}
