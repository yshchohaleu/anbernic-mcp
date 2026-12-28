using AnbernicMcp.Files;

namespace AnbernicMcp.Tests;

public class TextEditTests
{
    [Fact]
    public void Keeps_crlf_when_find_uses_lf() =>
        Assert.Equal("a = 1\r\nb = 3\r\n",
            TextEdit.Apply("a = 1\r\nb = 2\r\n", [new("a = 1\nb = 2", "a = 1\nb = 3")]));

    [Fact]
    public void Keeps_lf_when_find_uses_crlf() =>
        Assert.Equal("a = 1\nb = 3\n", TextEdit.Apply("a = 1\nb = 2\n", [new("b = 2\r\n", "b = 3\r\n")]));

    [Fact]
    public void Lines_that_are_not_edited_keep_their_endings() =>
        Assert.Equal("a\r\nB\nc\r\n", TextEdit.Apply("a\r\nb\nc\r\n", [new("b", "B")]));

    [Fact]
    public void Replacements_apply_in_order() =>
        Assert.Equal("x = 3", TextEdit.Apply("x = 1", [new("1", "2"), new("2", "3")]));

    [Theory]
    [InlineData("nothing")]
    [InlineData("a")]
    public void Find_must_match_exactly_once(string find) =>
        Assert.Equal(ErrorKind.Invalid,
            Assert.Throws<AnbernicException>(() => TextEdit.Apply("a = a", [new(find, "b")])).Kind);

    [Fact]
    public void Overlapping_matches_count_as_two() =>
        Assert.Throws<AnbernicException>(() => TextEdit.Apply("aaa", [new("aa", "b")]));

    [Fact]
    public void Empty_find_only_creates()
    {
        Assert.Equal("new = 1\n", TextEdit.Apply("", [new("", "new = 1\n")]));
        Assert.Equal(ErrorKind.Invalid,
            Assert.Throws<AnbernicException>(() => TextEdit.Apply("old", [new("", "new")])).Kind);
    }

    [Fact]
    public void Diff_shows_changed_lines_with_their_surroundings()
    {
        var before = string.Join("\n", Enumerable.Range(1, 9).Select(n => $"line {n}")) + "\n";

        var diff = TextDiff.Unified(before, before.Replace("line 5", "line five"));

        Assert.Equal(
            ["@@ line 3 @@", " line 3", " line 4", "-line 5", "+line five", " line 6", " line 7"],
            diff);
    }

    [Fact]
    public void Diff_of_a_new_file_lists_its_lines() =>
        Assert.Equal(["@@ line 1 @@", "+a", "+b"], TextDiff.Unified("", "a\nb\n"));
}
