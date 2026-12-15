// A commit message suggested from what changed in the survey data ("Add survey Lower passage (2 shots,
// 9.4 m), team Ana Pop, 2026-02-14"), as data: a template key per line and its arguments, numbers
// written invariantly. The templates, English and Romanian, live here with the keys and arguments they
// are a contract with (CommitMessageKeys), and are checked by the tests; the app may override any of
// them (from its string resources). CommitMessageRenderer fills a template in for a culture.
//
// Template syntax: {arg} is an argument; {arg|one|other} (two forms, English-style) or
// {arg|one|few|other} (three forms, Romanian-style: 1 / 0 and 2–19 after the hundreds / 20 and up) is
// the plural form for the argument's number; [ … ] is a part written only when every argument in it is
// given.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Therion.Workspace.History;

public enum MessageArgumentKind
{
    /// <summary>Text as it is (a survey or station name, a coordinate system, a file).</summary>
    Text,
    /// <summary>A whole number, invariant (<c>12</c>).</summary>
    Count,
    /// <summary>Metres, invariant, one decimal (<c>9.4</c>).</summary>
    Metres,
    /// <summary>An ISO date (<c>2026-02-14</c>, <c>2026-02</c>) or range (<c>2026-02-14/2026-02-16</c>).</summary>
    Date,
    /// <summary>Names, separated by <c>\n</c>.</summary>
    Names,
}

public sealed record MessageArgument(string Name, MessageArgumentKind Kind, string Value);

/// <summary>One line of a message: the template key and its arguments.</summary>
public sealed record MessageLine(string Key, ImmutableArray<MessageArgument> Arguments)
{
    public string? this[string name] => Arguments.FirstOrDefault(a => a.Name == name)?.Value;
}

/// <summary>A suggested commit message: the subject and the lines of the body.</summary>
public sealed record CommitMessageData(MessageLine Subject, ImmutableArray<MessageLine> Body);

/// <summary>The template keys (string resource names in the app) and the arguments each one is given.</summary>
public static class CommitMessageKeys
{
    public const string AddSurvey = "Git_Msg_AddSurvey";
    public const string ExtendSurvey = "Git_Msg_ExtendSurvey";
    public const string EditSurvey = "Git_Msg_EditSurvey";
    public const string RemoveSurvey = "Git_Msg_RemoveSurvey";
    public const string AddSurveys = "Git_Msg_AddSurveys";
    public const string UpdateSurveys = "Git_Msg_UpdateSurveys";
    public const string UpdateFixedPoints = "Git_Msg_UpdateFixedPoints";
    public const string UpdateEquates = "Git_Msg_UpdateEquates";

    public const string LineSurveyAdded = "Git_Msg_Line_SurveyAdded";
    public const string LineSurveyRemoved = "Git_Msg_Line_SurveyRemoved";
    public const string LineShotsAdded = "Git_Msg_Line_ShotsAdded";
    public const string LineShotsRemoved = "Git_Msg_Line_ShotsRemoved";
    public const string LineShotsChanged = "Git_Msg_Line_ShotsChanged";
    public const string LineSplays = "Git_Msg_Line_Splays";
    public const string LineStationsMoved = "Git_Msg_Line_StationsMoved";
    public const string LineTitleChanged = "Git_Msg_Line_TitleChanged";
    public const string LineDateChanged = "Git_Msg_Line_DateChanged";
    public const string LineTeamChanged = "Git_Msg_Line_TeamChanged";
    public const string LineInstrumentsChanged = "Git_Msg_Line_InstrumentsChanged";
    public const string LineFixAdded = "Git_Msg_Line_FixAdded";
    public const string LineFixChanged = "Git_Msg_Line_FixChanged";
    public const string LineFixRemoved = "Git_Msg_Line_FixRemoved";
    public const string LineEquates = "Git_Msg_Line_Equates";
    public const string LineUnreadable = "Git_Msg_Line_Unreadable";
    public const string LineMore = "Git_Msg_Line_More";

    /// <summary>A received file committed as it arrived, before an import edits the survey files.</summary>
    public const string RawImport = "Git_Msg_RawImport";

    /// <summary>Every key with the argument names its templates may use.</summary>
    public static IReadOnlyDictionary<string, ImmutableArray<string>> Arguments { get; } = new Dictionary<string, ImmutableArray<string>>
    {
        [AddSurvey] = ["survey", "shots", "length", "team", "date"],
        [ExtendSurvey] = ["survey", "shots", "length", "team", "date"],
        [EditSurvey] = ["survey"],
        [RemoveSurvey] = ["survey", "shots", "length"],
        [AddSurveys] = ["count", "shots", "length"],
        [UpdateSurveys] = ["count", "shots", "length"],
        [UpdateFixedPoints] = ["count"],
        [UpdateEquates] = ["count"],
        [LineSurveyAdded] = ["survey", "shots", "length", "splays", "team", "date"],
        [LineSurveyRemoved] = ["survey", "shots", "length"],
        [LineShotsAdded] = ["survey", "shots", "length", "splays", "team", "date"],
        [LineShotsRemoved] = ["survey", "shots", "length"],
        [LineShotsChanged] = ["survey", "shots"],
        [LineSplays] = ["survey", "added", "removed"],
        [LineStationsMoved] = ["survey", "count"],
        [LineTitleChanged] = ["survey", "title"],
        [LineDateChanged] = ["survey", "date"],
        [LineTeamChanged] = ["survey", "team"],
        [LineInstrumentsChanged] = ["survey"],
        [LineFixAdded] = ["station", "cs"],
        [LineFixChanged] = ["station", "cs"],
        [LineFixRemoved] = ["station"],
        [LineEquates] = ["added", "removed"],
        [LineUnreadable] = ["file"],
        [LineMore] = ["count"],
        [RawImport] = ["file", "tool"],
    };
}

/// <summary>The English templates: the fallback when the app has no text for a key.</summary>
public static class CommitMessageTemplates
{
    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>
    {
        [CommitMessageKeys.AddSurvey] = "Add survey {survey} ({shots} {shots|shot|shots}, {length} m)[, team {team}][, {date}]",
        [CommitMessageKeys.ExtendSurvey] = "Extend survey {survey} (+{shots} {shots|shot|shots}, +{length} m)[, team {team}][, {date}]",
        [CommitMessageKeys.EditSurvey] = "Edit survey {survey}",
        [CommitMessageKeys.RemoveSurvey] = "Remove survey {survey} ({shots} {shots|shot|shots}, {length} m)",
        [CommitMessageKeys.AddSurveys] = "Add {count} {count|survey|surveys} ({shots} {shots|shot|shots}, {length} m)",
        [CommitMessageKeys.UpdateSurveys] = "Update {count} {count|survey|surveys}[ (+{shots} {shots|shot|shots}, +{length} m)]",
        [CommitMessageKeys.UpdateFixedPoints] = "Update {count} fixed {count|point|points}",
        [CommitMessageKeys.UpdateEquates] = "Update {count} {count|equate|equates}",
        [CommitMessageKeys.LineSurveyAdded] = "{survey}: new, {shots} {shots|shot|shots}, {length} m[, {splays} {splays|splay|splays}][, team {team}][, {date}]",
        [CommitMessageKeys.LineSurveyRemoved] = "{survey}: removed, {shots} {shots|shot|shots}, {length} m",
        [CommitMessageKeys.LineShotsAdded] = "{survey}: +{shots} {shots|shot|shots}, +{length} m[, {splays} {splays|splay|splays}][, team {team}][, {date}]",
        [CommitMessageKeys.LineShotsRemoved] = "{survey}: −{shots} {shots|shot|shots}, −{length} m",
        [CommitMessageKeys.LineShotsChanged] = "{survey}: {shots} {shots|shot|shots} corrected",
        [CommitMessageKeys.LineSplays] = "{survey}: splays +{added} / −{removed}",
        [CommitMessageKeys.LineStationsMoved] = "{survey}: {count} {count|station|stations} moved",
        [CommitMessageKeys.LineTitleChanged] = "{survey}: title {title}",
        [CommitMessageKeys.LineDateChanged] = "{survey}: date {date}",
        [CommitMessageKeys.LineTeamChanged] = "{survey}: team {team}",
        [CommitMessageKeys.LineInstrumentsChanged] = "{survey}: instruments changed",
        [CommitMessageKeys.LineFixAdded] = "Fixed point {station} added[ ({cs})]",
        [CommitMessageKeys.LineFixChanged] = "Fixed point {station} changed[ ({cs})]",
        [CommitMessageKeys.LineFixRemoved] = "Fixed point {station} removed",
        [CommitMessageKeys.LineEquates] = "Equates +{added} / −{removed}",
        [CommitMessageKeys.LineUnreadable] = "Could not read {file}",
        [CommitMessageKeys.LineMore] = "… and {count} more",
        [CommitMessageKeys.RawImport] = "Raw import: {file}[ ({tool})]",
    };

    /// <summary>The Romanian templates (terms as in the app: topografie, viză, radiere, stație, punct fix, echivalare).</summary>
    public static IReadOnlyDictionary<string, string> Romanian { get; } = new Dictionary<string, string>
    {
        [CommitMessageKeys.AddSurvey] = "Adaugă topografia {survey} ({shots} {shots|viză|vize|de vize}, {length} m)[, echipa {team}][, {date}]",
        [CommitMessageKeys.ExtendSurvey] = "Extinde topografia {survey} (+{shots} {shots|viză|vize|de vize}, +{length} m)[, echipa {team}][, {date}]",
        [CommitMessageKeys.EditSurvey] = "Modifică topografia {survey}",
        [CommitMessageKeys.RemoveSurvey] = "Șterge topografia {survey} ({shots} {shots|viză|vize|de vize}, {length} m)",
        [CommitMessageKeys.AddSurveys] = "Adaugă {count} {count|topografie|topografii|de topografii} ({shots} {shots|viză|vize|de vize}, {length} m)",
        [CommitMessageKeys.UpdateSurveys] = "Actualizează {count} {count|topografie|topografii|de topografii}[ (+{shots} {shots|viză|vize|de vize}, +{length} m)]",
        [CommitMessageKeys.UpdateFixedPoints] = "Actualizează {count} {count|punct fix|puncte fixe|de puncte fixe}",
        [CommitMessageKeys.UpdateEquates] = "Actualizează {count} {count|echivalare|echivalări|de echivalări}",
        [CommitMessageKeys.LineSurveyAdded] = "{survey}: nouă, {shots} {shots|viză|vize|de vize}, {length} m[, {splays} {splays|radiere|radieri|de radieri}][, echipa {team}][, {date}]",
        [CommitMessageKeys.LineSurveyRemoved] = "{survey}: ștearsă, {shots} {shots|viză|vize|de vize}, {length} m",
        [CommitMessageKeys.LineShotsAdded] = "{survey}: +{shots} {shots|viză|vize|de vize}, +{length} m[, {splays} {splays|radiere|radieri|de radieri}][, echipa {team}][, {date}]",
        [CommitMessageKeys.LineShotsRemoved] = "{survey}: −{shots} {shots|viză|vize|de vize}, −{length} m",
        [CommitMessageKeys.LineShotsChanged] = "{survey}: {shots} {shots|viză corectată|vize corectate|de vize corectate}",
        [CommitMessageKeys.LineSplays] = "{survey}: radieri +{added} / −{removed}",
        [CommitMessageKeys.LineStationsMoved] = "{survey}: {count} {count|stație mutată|stații mutate|de stații mutate}",
        [CommitMessageKeys.LineTitleChanged] = "{survey}: titlul {title}",
        [CommitMessageKeys.LineDateChanged] = "{survey}: data {date}",
        [CommitMessageKeys.LineTeamChanged] = "{survey}: echipa {team}",
        [CommitMessageKeys.LineInstrumentsChanged] = "{survey}: instrumente modificate",
        [CommitMessageKeys.LineFixAdded] = "Punctul fix {station} adăugat[ ({cs})]",
        [CommitMessageKeys.LineFixChanged] = "Punctul fix {station} modificat[ ({cs})]",
        [CommitMessageKeys.LineFixRemoved] = "Punctul fix {station} șters",
        [CommitMessageKeys.LineEquates] = "Echivalări +{added} / −{removed}",
        [CommitMessageKeys.LineUnreadable] = "Nu s-a putut citi {file}",
        [CommitMessageKeys.LineMore] = "… și încă {count}",
        [CommitMessageKeys.RawImport] = "Import brut: {file}[ ({tool})]",
    };

    /// <summary>The templates for <paramref name="culture"/>'s language: Romanian for <c>ro</c>, else English.</summary>
    public static IReadOnlyDictionary<string, string> For(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName == "ro" ? Romanian : English;

    /// <summary>
    /// What is wrong with <paramref name="template"/> for <paramref name="key"/>: an unknown key or
    /// argument, a plural with other than two or three forms, an unbalanced brace or bracket. Empty when
    /// it is usable. For the app's tests over its translations.
    /// </summary>
    public static IReadOnlyList<string> Validate(string key, string template)
    {
        var problems = new List<string>();
        if (!CommitMessageKeys.Arguments.TryGetValue(key, out var allowed)) { problems.Add($"unknown key '{key}'"); return problems; }
        int depth = 0;
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c == '[') { if (++depth > 1) problems.Add("nested [ ]"); }
            else if (c == ']') { if (--depth < 0) { problems.Add("']' without '['"); depth = 0; } }
            else if (c == '{')
            {
                int end = template.IndexOf('}', i);
                if (end < 0) { problems.Add("'{' without '}'"); break; }
                var parts = template[(i + 1)..end].Split('|');
                if (!allowed.Contains(parts[0])) problems.Add($"unknown argument '{parts[0]}'");
                if (parts.Length is 2 or > 4) problems.Add($"'{{{parts[0]}|…}}' needs two or three forms");
                i = end;
            }
            else if (c == '}') problems.Add("'}' without '{'");
        }
        if (depth != 0) problems.Add("'[' without ']'");
        return problems;
    }
}

public static class SurveyCommitMessage
{
    /// <summary>The message of a raw import commit: the received files (names joined with ", ") and the tool that made them.</summary>
    public static CommitMessageData RawImport(IReadOnlyList<string> fileNames, string? tool) =>
        new(Line(CommitMessageKeys.RawImport, Text("file", string.Join(", ", fileNames)), string.IsNullOrWhiteSpace(tool) ? null : Text("tool", tool)), []);

    /// <summary>Body lines before "… and N more".</summary>
    public const int MaxBodyLines = 12;

    /// <summary>
    /// The message for <paramref name="changes"/>, or null when nothing in the survey data changed
    /// (only drawings, layout or other files): the caller then names the files, as before.
    /// </summary>
    public static CommitMessageData? Build(SurveyChangeSet changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (!changes.HasSurveyChanges) return null;
        var surveys = changes.Surveys
            .OrderByDescending(s => s.LengthAdded).ThenByDescending(s => s.ShotsAdded + s.ShotsRemoved + s.ShotsChanged)
            .ThenBy(s => s.Survey, StringComparer.Ordinal)
            .ToList();

        var subject = Subject(surveys, changes);
        var body = new List<MessageLine>();
        foreach (var s in surveys)
        {
            // With one survey, the subject already says what its main line would.
            bool single = surveys.Count == 1;
            switch (s.Kind)
            {
                case ChangeKind.Added:
                    if (!single || s.SplaysAdded > 0) body.Add(Counts(CommitMessageKeys.LineSurveyAdded, s, s.ShotsAdded, s.LengthAdded, s.SplaysAdded, withWho: true));
                    break;
                case ChangeKind.Removed:
                    if (!single) body.Add(Counts(CommitMessageKeys.LineSurveyRemoved, s, s.ShotsRemoved, s.LengthRemoved, 0, withWho: false));
                    break;
                default:
                    if (s.ShotsAdded > 0 && (!single || s.SplaysAdded > 0))
                        body.Add(Counts(CommitMessageKeys.LineShotsAdded, s, s.ShotsAdded, s.LengthAdded, s.SplaysAdded, withWho: true));
                    if (s.ShotsRemoved > 0) body.Add(Counts(CommitMessageKeys.LineShotsRemoved, s, s.ShotsRemoved, s.LengthRemoved, 0, withWho: false));
                    if (s.ShotsChanged > 0) body.Add(Line(CommitMessageKeys.LineShotsChanged, Text("survey", Name(s)), Count("shots", s.ShotsChanged)));
                    if (s.ShotsAdded == 0 && (s.SplaysAdded > 0 || s.SplaysRemoved > 0))
                        body.Add(Line(CommitMessageKeys.LineSplays, Text("survey", Name(s)), Count("added", s.SplaysAdded), Count("removed", s.SplaysRemoved)));
                    foreach (var h in s.Header) if (HeaderLine(s, h) is { } line) body.Add(line);
                    break;
            }
            if (s.Kind != ChangeKind.Removed && !s.StationsMoved.IsEmpty)
                body.Add(Line(CommitMessageKeys.LineStationsMoved, Text("survey", Name(s)), Count("count", s.StationsMoved.Length)));
        }
        foreach (var f in changes.Fixes)
        {
            var key = f.Kind switch
            {
                ChangeKind.Added => CommitMessageKeys.LineFixAdded,
                ChangeKind.Removed => CommitMessageKeys.LineFixRemoved,
                _ => CommitMessageKeys.LineFixChanged,
            };
            body.Add(f.Kind == ChangeKind.Removed
                ? Line(key, Text("station", f.Station))
                : Line(key, Text("station", f.Station), Text("cs", f.Cs)));
        }
        if (!changes.Equates.IsEmpty && changes.Surveys.Length + changes.Fixes.Length > 0)
            body.Add(Line(CommitMessageKeys.LineEquates,
                Count("added", changes.Equates.Count(e => e.Kind == ChangeKind.Added)),
                Count("removed", changes.Equates.Count(e => e.Kind == ChangeKind.Removed))));
        foreach (var p in changes.Problems.Where(p => p.Side == ChangeSide.After && p.InChangedFile
                                                      && p.Problem.Kind is SnapshotProblemKind.ParseError or SnapshotProblemKind.ReadFailed))
            body.Add(Line(CommitMessageKeys.LineUnreadable, Text("file", p.Problem.File)));

        if (body.Count > MaxBodyLines)
        {
            int more = body.Count - (MaxBodyLines - 1);
            body = [.. body.Take(MaxBodyLines - 1), Line(CommitMessageKeys.LineMore, Count("count", more))];
        }
        return new CommitMessageData(subject, [.. body]);
    }

    private static MessageLine Subject(List<SurveyChange> surveys, SurveyChangeSet changes)
    {
        if (surveys.Count == 1)
        {
            var s = surveys[0];
            return s.Kind switch
            {
                ChangeKind.Added => Counts(CommitMessageKeys.AddSurvey, s, s.ShotsAdded, s.LengthAdded, 0, withWho: true),
                ChangeKind.Removed => Counts(CommitMessageKeys.RemoveSurvey, s, s.ShotsRemoved, s.LengthRemoved, 0, withWho: false),
                _ when s.ShotsAdded > 0 => Counts(CommitMessageKeys.ExtendSurvey, s, s.ShotsAdded, s.LengthAdded, 0, withWho: true),
                _ => Line(CommitMessageKeys.EditSurvey, Text("survey", Name(s))),
            };
        }
        if (surveys.Count > 1)
        {
            int shots = surveys.Sum(s => s.ShotsAdded);
            double length = surveys.Sum(s => s.LengthAdded);
            if (surveys.All(s => s.Kind == ChangeKind.Added))
                return Line(CommitMessageKeys.AddSurveys, Count("count", surveys.Count), Count("shots", shots), Metres("length", length));
            return shots > 0
                ? Line(CommitMessageKeys.UpdateSurveys, Count("count", surveys.Count), Count("shots", shots), Metres("length", length))
                : Line(CommitMessageKeys.UpdateSurveys, Count("count", surveys.Count));
        }
        if (!changes.Fixes.IsEmpty) return Line(CommitMessageKeys.UpdateFixedPoints, Count("count", changes.Fixes.Length));
        return Line(CommitMessageKeys.UpdateEquates, Count("count", changes.Equates.Length));
    }

    private static MessageLine? HeaderLine(SurveyChange s, HeaderChange h) => h.Field switch
    {
        HeaderField.Title when h.Added.Length > 0 => Line(CommitMessageKeys.LineTitleChanged, Text("survey", Name(s)), Text("title", h.Added[0])),
        HeaderField.Date when h.Added.Length > 0 => Line(CommitMessageKeys.LineDateChanged, Text("survey", Name(s)), Date("date", h.Added)),
        HeaderField.Team when h.Added.Length > 0 => Line(CommitMessageKeys.LineTeamChanged, Text("survey", Name(s)), Names("team", h.Added)),
        HeaderField.Instruments => Line(CommitMessageKeys.LineInstrumentsChanged, Text("survey", Name(s))),
        _ => null,
    };

    private static MessageLine Counts(string key, SurveyChange s, int shots, double length, int splays, bool withWho)
    {
        var args = new List<MessageArgument?> { Text("survey", Name(s)), Count("shots", shots), Metres("length", length) };
        if (splays > 0) args.Add(Count("splays", splays));
        if (withWho)
        {
            args.Add(Names("team", s.Team));
            args.Add(Date("date", s.Dates));
        }
        return Line(key, [.. args]);
    }

    /// <summary>The name a person knows the survey by: its title, else its own name, else (top level) its file.</summary>
    internal static string Name(SurveyChange s)
    {
        if (!string.IsNullOrWhiteSpace(s.Title)) return s.Title.Trim();
        if (s.Survey.Length > 0)
        {
            int dot = s.Survey.IndexOf('.');
            return dot < 0 ? s.Survey : s.Survey[..dot];
        }
        return s.Shots.FirstOrDefault() is { } shot ? Path.GetFileNameWithoutExtension(shot.File) : "";
    }

    private static MessageLine Line(string key, params MessageArgument?[] args) =>
        new(key, [.. args.OfType<MessageArgument>()]);

    private static MessageArgument? Text(string name, string? value) =>
        value is null ? null : new MessageArgument(name, MessageArgumentKind.Text, value);

    private static MessageArgument Count(string name, int value) =>
        new(name, MessageArgumentKind.Count, value.ToString(CultureInfo.InvariantCulture));

    private static MessageArgument Metres(string name, double value) =>
        new(name, MessageArgumentKind.Metres, Math.Round(value, 1).ToString("0.0", CultureInfo.InvariantCulture));

    private static MessageArgument? Names(string name, IReadOnlyCollection<string> values) =>
        values.Count == 0 ? null : new MessageArgument(name, MessageArgumentKind.Names, string.Join("\n", values));

    private static MessageArgument? Date(string name, IEnumerable<string> therionDates) =>
        IsoDates.Range(therionDates) is { } iso ? new MessageArgument(name, MessageArgumentKind.Date, iso) : null;
}

/// <summary>Therion dates (<c>2026.02.14@10:30</c>, <c>2026.02.14 - 2026.02.16</c>) as ISO dates.</summary>
public static class IsoDates
{
    /// <summary>One date as ISO (<c>2026-02-14</c>, <c>2026-02</c>, <c>2026</c>); null when it is not a date.</summary>
    public static string? FromTherion(string date)
    {
        var d = date.Trim();
        int at = d.IndexOf('@');
        if (at >= 0) d = d[..at];
        var parts = d.Split('.');
        if (parts.Length is < 1 or > 3 || parts[0].Length != 4) return null;
        foreach (var p in parts)
            if (p.Length == 0 || p.Length > 4 || !p.All(char.IsAsciiDigit)) return null;
        return string.Join('-', parts.Select((p, i) => i == 0 ? p : p.PadLeft(2, '0')));
    }

    /// <summary>The span of <paramref name="therionDates"/> (each a date or a range): <c>first</c> or <c>first/last</c>; null when none is a date.</summary>
    public static string? Range(IEnumerable<string> therionDates)
    {
        var all = new List<string>();
        foreach (var raw in therionDates)
            foreach (var part in raw.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (FromTherion(part) is { } iso) all.Add(iso);
        if (all.Count == 0) return null;
        all.Sort(StringComparer.Ordinal);
        return all[0] == all[^1] ? all[0] : all[0] + "/" + all[^1];
    }
}

/// <summary>Fills message templates in for a culture: numbers, metres, plural forms, optional parts.</summary>
public static class CommitMessageRenderer
{
    /// <summary>
    /// The message as text: the subject, a blank line and one "- " line per body line.
    /// <paramref name="template"/>, when given, overrides the text of a key (say, from the app's string
    /// resources); otherwise the library's templates for <paramref name="culture"/> are used, then English.
    /// </summary>
    public static string Render(CommitMessageData message, Func<string, string?>? template, CultureInfo culture)
    {
        var sb = new StringBuilder(RenderLine(message.Subject, template, culture));
        if (!message.Body.IsEmpty)
        {
            sb.Append("\n\n");
            sb.Append(string.Join("\n", message.Body.Select(l => "- " + RenderLine(l, template, culture))));
        }
        return sb.ToString();
    }

    public static string RenderLine(MessageLine line, Func<string, string?>? template, CultureInfo culture)
    {
        var text = template?.Invoke(line.Key) is { Length: > 0 } t ? t
            : CommitMessageTemplates.For(culture).GetValueOrDefault(line.Key)
              ?? CommitMessageTemplates.English.GetValueOrDefault(line.Key) ?? line.Key;
        var args = line.Arguments.ToDictionary(a => a.Name, StringComparer.Ordinal);
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '[')
            {
                int end = text.IndexOf(']', i);
                if (end < 0) end = text.Length;
                var part = text[(i + 1)..end];
                if (Fill(part, args, culture) is { } filled) sb.Append(filled);
                i = end + 1;
                continue;
            }
            int next = text.IndexOf('[', i);
            if (next < 0) next = text.Length;
            sb.Append(Fill(text[i..next], args, culture) ?? "");
            i = next;
        }
        return sb.ToString().Trim();
    }

    /// <summary>The text with its arguments filled in; null when one of them is not given.</summary>
    private static string? Fill(string text, Dictionary<string, MessageArgument> args, CultureInfo culture)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('{', i);
            if (open < 0) { sb.Append(text, i, text.Length - i); break; }
            sb.Append(text, i, open - i);
            int close = text.IndexOf('}', open);
            if (close < 0) { sb.Append(text, open, text.Length - open); break; }
            var parts = text[(open + 1)..close].Split('|');
            if (!args.TryGetValue(parts[0], out var arg)) return null;
            sb.Append(parts.Length > 1 ? Plural(arg, parts[1..]) : Format(arg, culture));
            i = close + 1;
        }
        return sb.ToString();
    }

    private static string Format(MessageArgument arg, CultureInfo culture) => arg.Kind switch
    {
        MessageArgumentKind.Count when long.TryParse(arg.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n.ToString(culture),
        MessageArgumentKind.Metres when double.TryParse(arg.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) => m.ToString("0.0", culture),
        MessageArgumentKind.Date => arg.Value.Replace("/", " – ", StringComparison.Ordinal),
        MessageArgumentKind.Names => string.Join(", ", arg.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries)),
        _ => arg.Value,
    };

    /// <summary>
    /// The plural form for the argument's number: two forms are English-style (1 / other), three are
    /// Romanian-style (1 / 0 and 2–19 after the hundreds / 20 and up, which takes "de").
    /// </summary>
    internal static string Plural(MessageArgument arg, string[] forms)
    {
        double.TryParse(arg.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n);
        bool one = n == 1;
        if (forms.Length == 2) return one ? forms[0] : forms[1];
        if (forms.Length >= 3)
        {
            if (one) return forms[0];
            bool whole = n == Math.Floor(n);
            long rest = whole ? (long)Math.Abs(n) % 100 : -1;
            return !whole || n == 0 || rest is >= 1 and <= 19 ? forms[1] : forms[2];
        }
        return forms[0];
    }
}
