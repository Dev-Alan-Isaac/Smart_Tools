using ImageMagick;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using System.IO;
using System.Text;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    /// <summary>A "clean" copy must not hold the location or the camera anywhere in the file, not even as text.</summary>
    public sealed class MetadataCleanerTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("cleaner-test").FullName;
        public void Dispose() => Directory.Delete(_folder, true);

        private static MagickImage Photo(bool exif = true, ushort rotation = 1)
        {
            var image = new MagickImage("plasma:red-blue", new MagickReadSettings { Width = 64, Height = 48 });
            if (!exif) return image;
            var profile = new ExifProfile();
            profile.SetValue(ExifTag.Model, "SECRETCAM");
            profile.SetValue(ExifTag.Orientation, rotation);
            image.Orientation = (Orientation)rotation;   // Magick writes this one over the profile's
            profile.SetValue(ExifTag.GPSLatitudeRef, "N");
            profile.SetValue(ExifTag.GPSLatitude, new[] { new Rational(19u), new Rational(2u), new Rational(3u) });
            image.SetProfile(profile);
            return image;
        }

        private string Save(string name, byte[] bytes)
        {
            string path = Path.Combine(_folder, name);
            File.WriteAllBytes(path, bytes);
            return path;
        }

        private static async Task<byte[]> CleanAsync(string path, CleanMode mode)
        {
            var item = new MetaItem { Path = path, Name = Path.GetFileName(path) };
            await new MetadataCleanerManager().RunAsync(new[] { item }, mode, "_clean", null, true, null, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(item.NewPath), item.Message);
            return File.ReadAllBytes(item.NewPath);
        }

        private static bool Holds(byte[] file, string text) => Encoding.Latin1.GetString(file).Contains(text);

        [Theory]
        [InlineData("a.png", MagickFormat.Png, 1)]
        [InlineData("a.webp", MagickFormat.WebP, 1)]
        [InlineData("a.tif", MagickFormat.Tif, 1)]
        [InlineData("a.jpg", MagickFormat.Jpeg, 1)]
        [InlineData("a.png", MagickFormat.Png, 6)]
        [InlineData("a.jpg", MagickFormat.Jpeg, 6)]   // rotated: saved again instead of copied
        public async Task Everything_leaves_no_detail_behind(string name, MagickFormat format, int rotation)
        {
            using var photo = Photo(rotation: (ushort)rotation);
            photo.Comment = "SECRETNOTE";
            photo.SetAttribute("parameters", "SECRETPROMPT");
            string path = Save(name, photo.ToByteArray(format));
            using (var saved = new MagickImage(path)) Assert.Equal((Orientation)rotation, saved.Orientation);

            byte[] clean = await CleanAsync(path, CleanMode.Everything);
            Assert.False(Holds(clean, "SECRET"));
            Assert.False(Holds(clean, "GPS"));
            using var result = new MagickImage(clean);
            Assert.Equal(rotation == 6 ? 48u : 64u, result.Width);
        }

        [Theory]
        [InlineData("a.png", MagickFormat.Png)]
        [InlineData("a.webp", MagickFormat.WebP)]
        [InlineData("a.jpg", MagickFormat.Jpeg)]
        public async Task Location_only_removes_the_location_and_keeps_the_camera(string name, MagickFormat format)
        {
            using var photo = Photo();
            byte[] clean = await CleanAsync(Save(name, photo.ToByteArray(format)), CleanMode.LocationOnly);
            Assert.False(Holds(clean, "GPSLatitude"));
            using var result = new MagickImage(clean);
            Assert.Null(result.GetExifProfile()!.GetValue(ExifTag.GPSLatitude));
            Assert.Equal("SECRETCAM", result.GetExifProfile()!.GetValue(ExifTag.Model)!.Value);
        }

        [Theory]
        [InlineData(Interlace.NoInterlace)]
        [InlineData(Interlace.Plane)]   // progressive: the picture comes in several scans
        public void A_second_picture_after_the_first_is_dropped_and_the_first_is_untouched(Interlace interlace)
        {
            using var photo = Photo();
            photo.Settings.Interlace = interlace;
            byte[] one = photo.ToByteArray(MagickFormat.Jpeg);

            byte[] clean = JpegStripper.Strip(one.Concat(one).ToArray());
            Assert.False(Holds(clean, "SECRETCAM"));
            Assert.Equal(JpegStripper.Strip(one), clean);
            using var before = new MagickImage(one);
            using var after = new MagickImage(clean);
            Assert.Equal(0, before.Compare(after, ErrorMetric.Absolute));
        }

        [Fact]
        public void A_picture_cut_off_half_way_is_still_cleaned()
        {
            using var photo = Photo();
            byte[] one = photo.ToByteArray(MagickFormat.Jpeg);
            byte[] clean = JpegStripper.Strip(one[..^40]);
            Assert.False(Holds(clean, "SECRETCAM"));
            Assert.Equal(JpegStripper.Strip(one).Length - 40, clean.Length);
        }

        [Theory]
        [InlineData("a.png", MagickFormat.Png, true)]
        [InlineData("a.jpg", MagickFormat.Jpeg, true)]
        [InlineData("a.tif", MagickFormat.Tif, true)]
        [InlineData("a.png", MagickFormat.Png, false)]
        [InlineData("a.jpg", MagickFormat.Jpeg, false)]
        [InlineData("a.tif", MagickFormat.Tif, false)]
        public void A_note_alone_counts_as_a_hidden_detail(string name, MagickFormat format, bool note)
        {
            using var photo = Photo(exif: false);
            if (note) photo.Comment = "SECRETNOTE";
            Assert.Equal(note, MetadataCleanerManager.ReadFound(Save(name, photo.ToByteArray(format)))!.HasOther);
        }
    }
}
