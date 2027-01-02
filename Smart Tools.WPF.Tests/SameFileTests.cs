using Smart_Tools.WPF.Controllers;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    /// <summary>One file reached by two paths must never look like two copies: deleting one would delete the only one.</summary>
    public sealed class SameFileTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("samefile-test").FullName;
        private string Real => Path.Combine(_root, "real");
        private string Link => Path.Combine(_root, "link");

        public SameFileTests()
        {
            Directory.CreateDirectory(Real);
            File.WriteAllText(Path.Combine(Real, "photo.jpg"), "only one");
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Link}\" \"{Real}\"") { CreateNoWindow = true })!.WaitForExit();
            Assert.True(File.Exists(Path.Combine(Link, "photo.jpg")));
        }

        public void Dispose()
        {
            if (Directory.Exists(Link)) Directory.Delete(Link);   // the link itself, not what it leads to
            Directory.Delete(_root, true);
        }

        private static List<FileInfo> Filter(params string[] paths) =>
            SameFile.OnePathEach(paths.Select(p => new FileInfo(p)).ToList(), TestContext.Current.CancellationToken);

        [Fact]
        public void A_file_reached_through_a_linked_folder_is_listed_once()
        {
            string first = Path.Combine(Real, "photo.jpg");
            Assert.Equal(first, Assert.Single(Filter(first, Path.Combine(Link, "photo.jpg"))).FullName);
        }

        [Fact]
        public void A_real_copy_with_the_same_date_stays_in_the_list()
        {
            string first = Path.Combine(Real, "photo.jpg"), other = Path.Combine(_root, "other");
            Directory.CreateDirectory(other);
            string copy = Path.Combine(other, "photo.jpg");
            File.Copy(first, copy);
            Assert.Equal(File.GetLastWriteTimeUtc(first), File.GetLastWriteTimeUtc(copy));
            Assert.Equal(2, Filter(first, copy).Count);
        }

        [Fact]
        public void When_Windows_cannot_tell_the_second_path_is_left_out()
        {
            string first = Path.Combine(Real, "photo.jpg"), second = Path.Combine(Link, "photo.jpg");
            using var busy = new FileStream(first, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Null(SameFile.Id(first));
            Assert.Single(Filter(first, second));
        }
    }
}
