using System;
using System.Collections.Generic;
using System.Threading;
using ColorCode;
using ColorCode.Common;
using ColorCode.Compilation;
using ColorCode.Parsing;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

public sealed class CodeHighlightingService : ICodeHighlightingService
{
    private readonly ILanguageParser _languageParser = new LanguageParser(
        new LanguageCompiler(new Dictionary<string, CompiledLanguage>(StringComparer.OrdinalIgnoreCase), new ReaderWriterLockSlim()),
        new LanguageRepositoryAdapter());

    public IReadOnlyList<HighlightedToken> Tokenize(string code, string language)
    {
        if (string.IsNullOrEmpty(code))
        {
            return Array.Empty<HighlightedToken>();
        }

        var lang = ResolveLanguage(language);
        if (lang == null)
        {
            return new[] { new HighlightedToken(code, ScopeName.PlainText) };
        }

        var tokens = new List<HighlightedToken>();

        try
        {
            _languageParser.Parse(code, lang, (text, scopes) =>
            {
                var scopeName = scopes.Count > 0 ? scopes[^1].Name : ScopeName.PlainText;
                tokens.Add(new HighlightedToken(text, scopeName));
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[CodeHighlightingService] Failed to tokenize language '{Language}'. Falling back to plain text.", language);
            return new[] { new HighlightedToken(code, ScopeName.PlainText) };
        }

        return tokens;
    }

    private static ILanguage? ResolveLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Languages.CSharp;
        }

        var normalized = language.Trim().ToLowerInvariant();
        return normalized switch
        {
            "cs" or "csharp" or "c#" => Languages.CSharp,
            "ts" or "typescript" or "js" or "javascript" or "json" => Languages.JavaScript,
            "xml" or "xaml" or "svg" or "config" => Languages.Xml,
            "html" or "htm" => Languages.Html,
            "sql" => Languages.Sql,
            "css" or "scss" or "less" => Languages.Css,
            "cpp" or "c++" or "c" => Languages.Cpp,
            "java" => Languages.Java,
            "php" => Languages.Php,
            _ => Languages.FindById(normalized)
        };
    }

    private sealed class LanguageRepositoryAdapter : ILanguageRepository
    {
        public IEnumerable<ILanguage> All => new[]
        {
            Languages.CSharp,
            Languages.JavaScript,
            Languages.Xml,
            Languages.Html,
            Languages.Sql,
            Languages.Css,
            Languages.Cpp,
            Languages.Java,
            Languages.Php
        };

        public ILanguage FindById(string languageId) => Languages.FindById(languageId);

        public void Load(ILanguage language) { }
    }
}