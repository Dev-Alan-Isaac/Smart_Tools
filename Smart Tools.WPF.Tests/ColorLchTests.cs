using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class ColorLchTests
    {
        private static RgbColor Hex(string h) => new(System.Convert.ToByte(h.Substring(1, 2), 16), System.Convert.ToByte(h.Substring(3, 2), 16), System.Convert.ToByte(h.Substring(5, 2), 16));

        [Fact]
        public void Matches_the_ColorSpace_gradient_of_the_same_two_colours()
        {
            // mycolor.space, #051937 -> #A8EB12, 5 colours
            var expected = new[] { "#051937", "#004D7A", "#008793", "#00BF72", "#A8EB12" };
            var got = ColorLch.Gradient(Hex("#051937"), Hex("#A8EB12"), 5).Select(c => c.Hex);
            Assert.Equal(expected, got);
        }

        [Theory]
        [InlineData("#FF0000")]
        [InlineData("#00FF00")]
        [InlineData("#0000FF")]
        [InlineData("#808080")]
        [InlineData("#051937")]
        [InlineData("#A8EB12")]
        [InlineData("#FFFFFF")]
        [InlineData("#000000")]
        public void A_colour_survives_the_round_trip(string hex) =>
            Assert.Equal(hex, ColorLch.ToRgb(ColorLch.FromRgb(Hex(hex))).Hex);

        [Fact]
        public void The_ends_are_exact_and_the_count_is_kept()
        {
            var g = ColorLch.Gradient(Hex("#123456"), Hex("#FEDCBA"), 8);
            Assert.Equal(8, g.Count);
            Assert.Equal("#123456", g[0].Hex);
            Assert.Equal("#FEDCBA", g[^1].Hex);
            Assert.Equal(2, ColorLch.Gradient(Hex("#000000"), Hex("#FFFFFF"), 1).Count);
        }

        [Fact]
        public void A_grey_end_does_not_swing_through_other_hues()
        {
            // white to blue: every middle colour stays bluish (blue channel is the largest), never pink or green
            foreach (var c in ColorLch.Gradient(Hex("#FFFFFF"), Hex("#0000FF"), 7).Skip(1).SkipLast(1))
                Assert.True(c.B >= c.R && c.B >= c.G, c.Hex);
        }
    }
}
