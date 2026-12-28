using DeskNotifier.Release;

namespace DeskNotifier.Core.Tests;

public class CommandOptionsTests
{
    [Fact]
    public void ValuesAndFlags_AreRead_InAnyOrder()
    {
        var options = Parse("--publish", "--output", "out folder", "--key", "signing.pem");

        Assert.NotNull(options);
        Assert.Equal("signing.pem", options.Value("--key"));
        Assert.Equal("out folder", options.Value("--output"));
        Assert.True(options.Has("--publish"));
        Assert.Null(options.Value("--drop"));
        Assert.Empty(options.Values("--drop"));
        Assert.False(options.Has("--first"));
    }

    [Fact]
    public void SameOptionTwice_KeepsBoth_AndTheLastOneWins()
    {
        var options = Parse("--drop", "mail", "--drop", "chat");

        Assert.NotNull(options);
        Assert.Equal(["mail", "chat"], options.Values("--drop"));
        Assert.Equal("chat", options.Value("--drop"));
    }

    // 值可以長得像另一個參數，例如資料夾就叫 --first
    [Fact]
    public void WhateverFollowsAnOption_IsItsValue()
    {
        var options = Parse("--output", "--first");

        Assert.NotNull(options);
        Assert.Equal("--first", options.Value("--output"));
        Assert.False(options.Has("--first"));
    }

    [Theory]
    [InlineData("--key")]
    [InlineData("--key", "signing.pem", "--output")]
    [InlineData("--unknown")]
    [InlineData("signing.pem")]
    [InlineData("--KEY", "signing.pem")]
    public void MissingValueOrUnknownOption_IsNotReadable(params string[] args) => Assert.Null(Parse(args));

    private static CommandOptions? Parse(params string[] args) => CommandOptions.Parse(args, ["--key", "--output", "--drop"], ["--first", "--publish"]);
}
