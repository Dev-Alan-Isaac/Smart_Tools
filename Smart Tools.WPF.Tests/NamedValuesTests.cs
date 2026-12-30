using Smart_Tools.WPF.Controllers;
using Xunit;

namespace Smart_Tools.WPF.Tests;

public class NamedValuesTests
{
    private static readonly string[] Abc = ["a", "b", "c"];

    [Theory]
    [InlineData(1, "x", "a x c")]
    [InlineData(1, "", "a b c")]          // nothing typed: unchanged
    [InlineData(1, "x y", "a x y c")]
    [InlineData(1, "A", "a b c")]         // already elsewhere: unchanged
    [InlineData(1, "B", "a B c")]         // only its capitals changed
    [InlineData(9, "x", "a b c")]
    public void Replacing_one_value(int index, string typed, string expected) =>
        Assert.Equal(expected, string.Join(' ', NamedValues.Replace(Abc, index, typed.Split(' ', StringSplitOptions.RemoveEmptyEntries))));

    [Fact]
    public void Adding_skips_repeats()
    {
        var (values, added) = NamedValues.Add(["red", "green"], ["Red", "blue", "blue", "black"]);
        Assert.Equal(["red", "green", "blue", "black"], values);
        Assert.Equal(2, added);
    }
}
