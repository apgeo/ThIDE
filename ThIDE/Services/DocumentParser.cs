// Shared parse+bind pipeline for a single file. Extracted so both the
// multi-document FileDocumentViewModel and the workspace path produce a model
// the same way (extension dispatch mirrors the old DocumentService.OpenFileAsync).

using System.Collections.Immutable;
using System.IO;
using System.Threading;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Syntax;

namespace ThIDE.Services;

/// <summary>Result of parsing + binding one source file.</summary>
public sealed record ParsedDocument(
    TherionFile? Ast,
    SemanticModel? Semantics,
    ISymbolNavigationService? Navigation,
    ImmutableArray<Diagnostic> Diagnostics)
{
    /// <summary>The parse behind <see cref="Ast"/>, and the options it was made with — what the workspace
    /// overlay takes instead of parsing the same text again. Null for a document built by hand.</summary>
    public ParseResult<TherionFile>? Parse { get; init; }
    public ParserOptions? Options { get; init; }
}

/// <summary>How a file is interpreted by the editor (#5): drives parsing + the footer label.</summary>
public enum SourceFileType { Thconfig, Th, Th2, PlainText }

public static class DocumentParser
{
    /// <summary>
    /// Classifies a file by extension (and, for extensionless files, a cheap content sniff)
    /// into an interpreted type and whether the editor should parse/syntax-check it. Only
    /// Therion source files are parsed; .log/.txt/etc. are treated as plain text (#5).
    /// </summary>
    public static (SourceFileType Type, bool Parseable) Classify(string filePath, string text)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        switch (ext)
        {
            case ".thconfig":
            case ".thc": return (SourceFileType.Thconfig, true);
            case ".th2": return (SourceFileType.Th2, true);
            case ".th":  return (SourceFileType.Th, true);
            case "":
                // Extensionless files are Therion config only when their content looks like one
                // (the common "thconfig" entry has no extension); otherwise leave them unparsed.
                return LooksLikeThconfig(text)
                    ? (SourceFileType.Thconfig, true)
                    : (SourceFileType.PlainText, false);
            default: return (SourceFileType.PlainText, false);
        }
    }

    /// <summary>Human-readable label for the status bar, e.g. "Therion survey (.th)" (#5).</summary>
    public static string DescribeType(string filePath, SourceFileType type)
    {
        var ext = Path.GetExtension(filePath);
        var extLabel = string.IsNullOrEmpty(ext) ? ThIDE.Resources.Tr.Get("File_Type_NoExtension") : ext;
        var name = ThIDE.Resources.Tr.Get(type switch
        {
            SourceFileType.Thconfig => "File_Type_Thconfig",
            SourceFileType.Th       => "File_Type_Th",
            SourceFileType.Th2      => "File_Type_Th2",
            _                       => "File_Type_PlainText",
        });
        return $"{name} ({extLabel})";
    }

    // Cheap heuristic for extensionless files: a top-level thconfig directive near the top.
    private static readonly string[] ThconfigMarkers =
        { "source", "layout", "endlayout", "export", "select", "system-charset", "encoding" };

    private static bool LooksLikeThconfig(string text)
    {
        int scanned = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var first = line.Split(new[] { ' ', '\t' }, 2)[0].ToLowerInvariant();
            foreach (var m in ThconfigMarkers)
                if (first == m) return true;
            if (++scanned >= 40) break; // only probe the head of the file
        }
        return false;
    }

    /// <summary>Parses a file's text into an AST, dispatching on its interpreted type. Without
    /// <paramref name="options"/> the app-wide <see cref="ParserOptionsHost.Current"/> applies, so
    /// View ▸ Strict parser mode reaches every document parse.</summary>
    public static ParseResult<TherionFile> ParseByExtension(
        string filePath, string text, ICommandRegistry? commands = null, ParserOptions? options = null)
    {
        options ??= ParserOptionsHost.Current;
        var (type, _) = Classify(filePath, text);
        return type switch
        {
            SourceFileType.Th2      => new Th2Parser().Parse(filePath, text, options),
            SourceFileType.Thconfig => new ThconfigParser().Parse(filePath, text, options),
            _                       => new ThParser(commands).Parse(filePath, text, options),
        };
    }

    /// <summary>Parses and binds <paramref name="text"/>. <paramref name="cancel"/> is checked between the
    /// phases (parse, bind, directive scan): a superseded parse of a big file stops at the next one with
    /// <see cref="OperationCanceledException"/>.</summary>
    public static ParsedDocument Parse(
        string filePath, string text, ICommandRegistry? commands = null, ParserOptions? options = null,
        CancellationToken cancel = default)
    {
        options ??= ParserOptionsHost.Current;
        var parsed = ParseByExtension(filePath, text, commands, options);
        cancel.ThrowIfCancellationRequested();
        return FromParse(filePath, text, parsed, options, cancel);
    }

    /// <summary>
    /// Binds a parse already made of <paramref name="text"/> with <paramref name="options"/> (the
    /// workspace's, for a file it has loaded) and collects its diagnostics, as <see cref="Parse"/> does.
    /// </summary>
    public static ParsedDocument FromParse(
        string filePath, string text, ParseResult<TherionFile> parsed, ParserOptions options,
        CancellationToken cancel = default)
    {
        // Through the workspace build's per-parse cache: the parse is bound once, whichever binds it first.
        var semantics = parsed.Value is null ? null : WorkspaceSemanticModel.Bind(parsed);
        cancel.ThrowIfCancellationRequested();
        var navigation = semantics is null ? null : new SymbolNavigationService(semantics);

        var diags = ImmutableArray.CreateBuilder<Diagnostic>();
        diags.AddRange(parsed.Diagnostics);
        if (semantics is not null) diags.AddRange(semantics.Diagnostics);
        // Application directives (`#@region`…) live in comments — scan for their warnings.
        diags.AddRange(Therion.Syntax.Directives.DirectiveScanner.Scan(text, filePath).Diagnostics);

        return new ParsedDocument(parsed.Value, semantics, navigation, diags.ToImmutable())
        {
            Parse = parsed,
            Options = options,
        };
    }

    /// <summary>
    /// True when a parse made with <paramref name="commands"/> is the parse the workspace makes of the
    /// same text (no plugin command handler is registered), so the two may stand in for each other.
    /// </summary>
    public static bool ParsesLikeWorkspace(ICommandRegistry? commands) =>
        commands is null or CommandRegistry { IsEmpty: true };
}
