using WonderBuild.Core.Prompts;

namespace WonderBuild.Core.Tests.Prompts;

public sealed class PromptFileParserTests
{
    [Fact]
    public void Splits_at_separator_lines_and_keeps_the_header_apart()
    {
        var file = PromptFileParser.Parse("Header line\n\nMore header\n[----- a.b -----]\nfirst\n[--- c1 ---]\nsecond");

        Assert.Equal("Header line\n\nMore header", file.Header);
        Assert.Equal(new[] { "a.b", "c1" }, file.Prompts.Select(p => p.Id));
        Assert.Equal(new[] { "first", "second" }, file.Prompts.Select(p => p.Text));
        Assert.Equal(new[] { 4, 6 }, file.Prompts.Select(p => p.Line));
        Assert.Empty(file.MalformedSeparators);
    }

    [Fact]
    public void Normalizes_bom_line_ends_and_outer_blank_lines_only()
    {
        var file = PromptFileParser.Parse("﻿[----- a -----]\r\n\r\n   \r\n  indented\r\n\r\ntrailing spaces  \r\n\r\n\r\n");

        Assert.Equal(string.Empty, file.Header);
        Assert.Equal("  indented\n\ntrailing spaces  ", Assert.Single(file.Prompts).Text);
    }

    [Fact]
    public void A_separator_must_be_the_whole_line()
    {
        var file = PromptFileParser.Parse("[----- a -----]\nsee [----- b -----] inline\n [----- c -----]");

        var prompt = Assert.Single(file.Prompts);
        Assert.Equal("see [----- b -----] inline\n [----- c -----]", prompt.Text);
        Assert.Single(file.MalformedSeparators); // the indented one looks like a separator but is not
    }

    [Fact]
    public void Reports_a_line_that_looks_like_a_separator_but_is_not_one()
    {
        var file = PromptFileParser.Parse("[----- a -----]\ntext\n[----- Plan.Rules -----]\nmore");

        Assert.Equal("text\n[----- Plan.Rules -----]\nmore", Assert.Single(file.Prompts).Text);
        Assert.Equal(3, Assert.Single(file.MalformedSeparators).Line);
    }

    [Fact]
    public void Braces_stay_literal_in_the_parsed_text()
    {
        var file = PromptFileParser.Parse("[----- a -----]\nif (x) { return {name}; }");

        Assert.Equal("if (x) { return {name}; }", Assert.Single(file.Prompts).Text);
    }

    [Fact]
    public void A_file_without_separators_is_all_header()
    {
        var file = PromptFileParser.Parse("\n\nonly a header\n\n");

        Assert.Equal("only a header", file.Header);
        Assert.Empty(file.Prompts);
    }
}
