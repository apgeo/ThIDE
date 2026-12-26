// The stored form of a parsed file (ParsedTreeCache): a table of its distinct texts, then the tree with
// every text as an index into that table, numbers as varints and spans relative to the span before.
// ParsedTreeReader reads the fields back in the same order; a type that gains a property needs a line in
// both (ParsedTreeFormatTests fails until it has one).

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Workspace;

/// <summary>Which node type follows. Stored as one byte.</summary>
internal enum NodeKind : byte
{
        AreaObject = 1,
        BreakCommand = 2,
        CalibrateCommand = 3,
        CentrelineCommand = 4,
        CsCommand = 5,
        DataCommand = 6,
        DataRow = 7,
        DateCommand = 8,
        DeclinationCommand = 9,
        EquateCommand = 10,
        ExploDateCommand = 11,
        ExploTeamCommand = 12,
        ExportCommand = 13,
        ExtendCommand = 14,
        FlagsCommand = 15,
        GradeCommand = 16,
        GridAngleCommand = 17,
        GroupCommand = 18,
        InferCommand = 19,
        InputCommand = 20,
        InstrumentCommand = 21,
        JoinCommand = 22,
        LayoutCommand = 23,
        LineObject = 24,
        MapCommand = 25,
        MapsCommand = 26,
        MarkCommand = 27,
        PointObject = 28,
        ScanCommand = 29,
        ScrapBlock = 30,
        SdCommand = 31,
        SelectCommand = 32,
        ShotAttributeCommand = 33,
        SketchReference = 34,
        StationCommand = 35,
        StationFix = 36,
        StationNamesCommand = 37,
        SurfaceCommand = 38,
        SurveyCommand = 39,
        TeamCommand = 40,
        TrivialComment = 41,
        UnitsCommand = 42,
        UnknownCommand = 43,
        VThresholdCommand = 44,
        WallsCommand = 45,
}

internal sealed class ParsedTreeWriter
{
    private readonly string _path;
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<string> _texts = [];
    private byte[] _buffer = new byte[4096];
    private int _length;
    private int _line, _offset;   // start of the span written last

    private ParsedTreeWriter(string path) => _path = path;

    public static byte[] Write(string path, ParseResult<TherionFile> parse)
    {
        var w = new ParsedTreeWriter(path);
        w.Flag(parse.Value is not null);
        if (parse.Value is { } file)
        {
            w.Span(file.Span);
            w.Text(file.Path);
            w.List(file.Children, static (w, x) => w.Node(x));
            w.Version(file.Version);
        }
        w.List(parse.Diagnostics, static (w, x) => w.Diagnostic(x));

        // The table comes first, so that the reader has every text before it meets an index.
        var tree = w._buffer.AsSpan(0, w._length);
        var table = new ParsedTreeWriter(path);
        table.Count(w._texts.Count);
        foreach (var text in w._texts)
        {
            int bytes = Encoding.UTF8.GetByteCount(text);
            table.Count(bytes);
            Encoding.UTF8.GetBytes(text, table.Room(bytes));
        }
        var result = new byte[table._length + tree.Length];
        table._buffer.AsSpan(0, table._length).CopyTo(result);
        tree.CopyTo(result.AsSpan(table._length));
        return result;
    }

    private Span<byte> Room(int bytes)
    {
        if (_length + bytes > _buffer.Length) Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + bytes));
        var room = _buffer.AsSpan(_length, bytes);
        _length += bytes;
        return room;
    }

    private void Byte(byte value) => Room(1)[0] = value;
    private void Kind(NodeKind kind) => Byte((byte)kind);
    private void Flag(bool value) => Byte(value ? (byte)1 : (byte)0);

    private void Count(int value)
    {
        uint left = (uint)value;
        while (left >= 0x80) { Byte((byte)(left | 0x80)); left >>= 7; }
        Byte((byte)left);
    }

    // Zigzag: small negative numbers stay short too.
    private void Int(int value) => Count((value << 1) ^ (value >> 31));

    private void Number(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Room(sizeof(double)), value);

    private void OptionalNumber(double? value)
    {
        Flag(value.HasValue);
        if (value is { } number) Number(number);
    }

    private void OptionalPoint((double X, double Y)? value)
    {
        Flag(value.HasValue);
        if (value is not { } point) return;
        Number(point.X);
        Number(point.Y);
    }

    // 0 = null, 1 = the file's own path, then the table.
    private void Text(string? value)
    {
        if (value is null) { Count(0); return; }
        if (value == _path) { Count(1); return; }
        if (!_index.TryGetValue(value, out int i))
        {
            _index[value] = i = _texts.Count;
            _texts.Add(value);
        }
        Count(i + 2);
    }

    private void Version(TherionSyntaxVersion? value)
    {
        Flag(value is not null);
        if (value is null) return;
        Int(value.Major);
        Int(value.Minor);
        Int(value.Patch);
        Text(value.Source);
    }

    private void Span(SourceSpan value)
    {
        Text(value.FilePath);
        Int(value.Start.Line - _line);
        Int(value.Start.Column);
        Int(value.End.Line - value.Start.Line);
        Int(value.End.Column);
        Int(value.StartOffset - _offset);
        Int(value.Length);
        _line = value.Start.Line;
        _offset = value.StartOffset;
    }

    // 0 = default (never initialised), otherwise the length plus one.
    private void List<T>(ImmutableArray<T> values, Action<ParsedTreeWriter, T> write)
    {
        if (values.IsDefault) { Count(0); return; }
        Count(values.Length + 1);
        foreach (var value in values) write(this, value);
    }

    private void Texts(ImmutableArray<string> values) => List(values, static (w, x) => w.Text(x));

    private void Node(TherionNode node)
    {
        switch (node)
        {
            case AreaObject n: Kind(NodeKind.AreaObject); AreaObject(n); break;
            case BreakCommand n: Kind(NodeKind.BreakCommand); BreakCommand(n); break;
            case CalibrateCommand n: Kind(NodeKind.CalibrateCommand); CalibrateCommand(n); break;
            case CentrelineCommand n: Kind(NodeKind.CentrelineCommand); CentrelineCommand(n); break;
            case CsCommand n: Kind(NodeKind.CsCommand); CsCommand(n); break;
            case DataCommand n: Kind(NodeKind.DataCommand); DataCommand(n); break;
            case DataRow n: Kind(NodeKind.DataRow); DataRow(n); break;
            case DateCommand n: Kind(NodeKind.DateCommand); DateCommand(n); break;
            case DeclinationCommand n: Kind(NodeKind.DeclinationCommand); DeclinationCommand(n); break;
            case EquateCommand n: Kind(NodeKind.EquateCommand); EquateCommand(n); break;
            case ExploDateCommand n: Kind(NodeKind.ExploDateCommand); ExploDateCommand(n); break;
            case ExploTeamCommand n: Kind(NodeKind.ExploTeamCommand); ExploTeamCommand(n); break;
            case ExportCommand n: Kind(NodeKind.ExportCommand); ExportCommand(n); break;
            case ExtendCommand n: Kind(NodeKind.ExtendCommand); ExtendCommand(n); break;
            case FlagsCommand n: Kind(NodeKind.FlagsCommand); FlagsCommand(n); break;
            case GradeCommand n: Kind(NodeKind.GradeCommand); GradeCommand(n); break;
            case GridAngleCommand n: Kind(NodeKind.GridAngleCommand); GridAngleCommand(n); break;
            case GroupCommand n: Kind(NodeKind.GroupCommand); GroupCommand(n); break;
            case InferCommand n: Kind(NodeKind.InferCommand); InferCommand(n); break;
            case InputCommand n: Kind(NodeKind.InputCommand); InputCommand(n); break;
            case InstrumentCommand n: Kind(NodeKind.InstrumentCommand); InstrumentCommand(n); break;
            case JoinCommand n: Kind(NodeKind.JoinCommand); JoinCommand(n); break;
            case LayoutCommand n: Kind(NodeKind.LayoutCommand); LayoutCommand(n); break;
            case LineObject n: Kind(NodeKind.LineObject); LineObject(n); break;
            case MapCommand n: Kind(NodeKind.MapCommand); MapCommand(n); break;
            case MapsCommand n: Kind(NodeKind.MapsCommand); MapsCommand(n); break;
            case MarkCommand n: Kind(NodeKind.MarkCommand); MarkCommand(n); break;
            case PointObject n: Kind(NodeKind.PointObject); PointObject(n); break;
            case ScanCommand n: Kind(NodeKind.ScanCommand); ScanCommand(n); break;
            case ScrapBlock n: Kind(NodeKind.ScrapBlock); ScrapBlock(n); break;
            case SdCommand n: Kind(NodeKind.SdCommand); SdCommand(n); break;
            case SelectCommand n: Kind(NodeKind.SelectCommand); SelectCommand(n); break;
            case ShotAttributeCommand n: Kind(NodeKind.ShotAttributeCommand); ShotAttributeCommand(n); break;
            case SketchReference n: Kind(NodeKind.SketchReference); SketchReference(n); break;
            case StationCommand n: Kind(NodeKind.StationCommand); StationCommand(n); break;
            case StationFix n: Kind(NodeKind.StationFix); StationFix(n); break;
            case StationNamesCommand n: Kind(NodeKind.StationNamesCommand); StationNamesCommand(n); break;
            case SurfaceCommand n: Kind(NodeKind.SurfaceCommand); SurfaceCommand(n); break;
            case SurveyCommand n: Kind(NodeKind.SurveyCommand); SurveyCommand(n); break;
            case TeamCommand n: Kind(NodeKind.TeamCommand); TeamCommand(n); break;
            case TrivialComment n: Kind(NodeKind.TrivialComment); TrivialComment(n); break;
            case UnitsCommand n: Kind(NodeKind.UnitsCommand); UnitsCommand(n); break;
            case UnknownCommand n: Kind(NodeKind.UnknownCommand); UnknownCommand(n); break;
            case VThresholdCommand n: Kind(NodeKind.VThresholdCommand); VThresholdCommand(n); break;
            case WallsCommand n: Kind(NodeKind.WallsCommand); WallsCommand(n); break;
            default: throw new NotSupportedException($"{node.GetType().Name} has no stored form.");
        }
    }

    private void AreaObject(AreaObject v)
    {
        Span(v.Span);
        Text(v.AreaType);
        Text(v.OptionsRaw);
        Texts(v.BorderLineIds);
        Flag(v.IsTerminated);
        Th2OptionList(v.Options);
        Texts(v.BodyOptionsRaw);
    }

    private void BreakCommand(BreakCommand v)
    {
        Span(v.Span);
    }

    private void CalibrateCommand(CalibrateCommand v)
    {
        Span(v.Span);
        Texts(v.Quantities);
        Number(v.ZeroError);
        OptionalNumber(v.Scale);
        Text(v.Raw);
    }

    private void CentrelineCommand(CentrelineCommand v)
    {
        Span(v.Span);
        Text(v.OptionsRaw);
        List(v.Children, static (w, x) => w.Node(x));
        Flag(v.IsTerminated);
    }

    private void CsCommand(CsCommand v)
    {
        Span(v.Span);
        Text(v.System);
    }

    private void DataCommand(DataCommand v)
    {
        Span(v.Span);
        Text(v.Style);
        Texts(v.Fields);
    }

    private void DataRow(DataRow v)
    {
        Span(v.Span);
        Texts(v.Values);
        Text(v.LeadingComment);
        Text(v.TrailingComment);
        List(v.ValueSpans, static (w, x) => w.Span(x));
    }

    private void DateCommand(DateCommand v)
    {
        Span(v.Span);
        Text(v.Value);
    }

    private void DeclinationCommand(DeclinationCommand v)
    {
        Span(v.Span);
        OptionalNumber(v.SingleValue);
        Text(v.Unit);
        Flag(v.IsReset);
        Text(v.Raw);
    }

    private void EquateCommand(EquateCommand v)
    {
        Span(v.Span);
        Texts(v.Stations);
        List(v.StationSpans, static (w, x) => w.Span(x));
    }

    private void ExploDateCommand(ExploDateCommand v)
    {
        Span(v.Span);
        Text(v.Value);
    }

    private void ExploTeamCommand(ExploTeamCommand v)
    {
        Span(v.Span);
        Text(v.Name);
        Text(v.OptionsRaw);
    }

    private void ExportCommand(ExportCommand v)
    {
        Span(v.Span);
        Text(v.ExportType);
        Text(v.OptionsRaw);
        Text(v.Format);
        Text(v.Output);
    }

    private void ExtendCommand(ExtendCommand v)
    {
        Span(v.Span);
        Text(v.Spec);
        Texts(v.Stations);
    }

    private void FlagsCommand(FlagsCommand v)
    {
        Span(v.Span);
        Texts(v.Tokens);
    }

    private void GradeCommand(GradeCommand v)
    {
        Span(v.Span);
        Texts(v.Grades);
        Flag(v.IsBlockDefinition);
    }

    private void GridAngleCommand(GridAngleCommand v)
    {
        Span(v.Span);
        OptionalNumber(v.Value);
        Text(v.Unit);
    }

    private void GroupCommand(GroupCommand v)
    {
        Span(v.Span);
        List(v.Children, static (w, x) => w.Node(x));
        Flag(v.IsTerminated);
    }

    private void InferCommand(InferCommand v)
    {
        Span(v.Span);
        Text(v.What);
        Flag(v.On);
    }

    private void InputCommand(InputCommand v)
    {
        Span(v.Span);
        Text(v.Path);
    }

    private void InstrumentCommand(InstrumentCommand v)
    {
        Span(v.Span);
        Texts(v.Quantities);
        Text(v.Description);
    }

    private void JoinCommand(JoinCommand v)
    {
        Span(v.Span);
        Texts(v.Targets);
        Text(v.OptionsRaw);
    }

    private void LayoutCommand(LayoutCommand v)
    {
        Span(v.Span);
        Text(v.Id);
        Text(v.OptionsRaw);
        List(v.Options, static (w, x) => w.LayoutOption(x));
        List(v.CodeBlocks, static (w, x) => w.LayoutCodeBlock(x));
        Flag(v.IsTerminated);
        Text(v.CopyFrom);
        Text(v.CoordinateSystem);
        Text(v.SymbolSet);
        List(v.SymbolDirectives, static (w, x) => w.LayoutSymbolDirective(x));
    }

    private void LineObject(LineObject v)
    {
        Span(v.Span);
        Text(v.LineType);
        Text(v.OptionsRaw);
        List(v.Vertices, static (w, x) => w.LineVertex(x));
        Flag(v.IsTerminated);
        Th2OptionList(v.Options);
    }

    private void MapCommand(MapCommand v)
    {
        Span(v.Span);
        Text(v.Id);
        Text(v.OptionsRaw);
        Flag(v.IsTerminated);
        List(v.Members, static (w, x) => w.MapMemberRef(x));
        Text(v.Projection);
    }

    private void MapsCommand(MapsCommand v)
    {
        Span(v.Span);
        Flag(v.On);
        Flag(v.IsOffset);
    }

    private void MarkCommand(MarkCommand v)
    {
        Span(v.Span);
        Texts(v.Stations);
        Text(v.MarkType);
        List(v.StationSpans, static (w, x) => w.Span(x));
    }

    private void PointObject(PointObject v)
    {
        Span(v.Span);
        Number(v.X);
        Number(v.Y);
        Text(v.PointType);
        Text(v.OptionsRaw);
        Th2OptionList(v.Options);
    }

    private void ScanCommand(ScanCommand v)
    {
        Span(v.Span);
        Text(v.OptionsRaw);
        Flag(v.IsTerminated);
    }

    private void ScrapBlock(ScrapBlock v)
    {
        Span(v.Span);
        Text(v.Id);
        Text(v.OptionsRaw);
        List(v.Sketches, static (w, x) => w.SketchReference(x));
        List(v.Children, static (w, x) => w.Node(x));
        Flag(v.IsTerminated);
    }

    private void SdCommand(SdCommand v)
    {
        Span(v.Span);
        Texts(v.Quantities);
        OptionalNumber(v.Value);
        Text(v.Unit);
        Text(v.Raw);
    }

    private void SelectCommand(SelectCommand v)
    {
        Span(v.Span);
        Text(v.Object);
        Text(v.OptionsRaw);
        Flag(v.IsUnselect);
    }

    private void ShotAttributeCommand(ShotAttributeCommand v)
    {
        Span(v.Span);
        Texts(v.Arguments);
    }

    private void SketchReference(SketchReference v)
    {
        Span(v.Span);
        Text(v.XviPath);
        Number(v.X);
        Number(v.Y);
    }

    private void StationCommand(StationCommand v)
    {
        Span(v.Span);
        Text(v.Station);
        Text(v.Comment);
        Texts(v.Flags);
        Span(v.StationSpan);
    }

    private void StationFix(StationFix v)
    {
        Span(v.Span);
        Text(v.Station);
        Number(v.X);
        Number(v.Y);
        Number(v.Z);
        Text(v.OptionsRaw);
        Span(v.StationSpan);
    }

    private void StationNamesCommand(StationNamesCommand v)
    {
        Span(v.Span);
        Text(v.Prefix);
        Text(v.Suffix);
    }

    private void SurfaceCommand(SurfaceCommand v)
    {
        Span(v.Span);
        Text(v.OptionsRaw);
        Flag(v.IsTerminated);
    }

    private void SurveyCommand(SurveyCommand v)
    {
        Span(v.Span);
        Text(v.Name);
        Text(v.OptionsRaw);
        List(v.Children, static (w, x) => w.Node(x));
        Flag(v.IsTerminated);
        Span(v.NameSpan);
    }

    private void TeamCommand(TeamCommand v)
    {
        Span(v.Span);
        Text(v.Name);
        Text(v.OptionsRaw);
    }

    private void TrivialComment(TrivialComment v)
    {
        Span(v.Span);
        Text(v.Text);
    }

    private void UnitsCommand(UnitsCommand v)
    {
        Span(v.Span);
        Texts(v.Quantities);
        OptionalNumber(v.Factor);
        Text(v.Unit);
        Text(v.Raw);
    }

    private void UnknownCommand(UnknownCommand v)
    {
        Span(v.Span);
        Text(v.Keyword);
        Text(v.RawArguments);
    }

    private void VThresholdCommand(VThresholdCommand v)
    {
        Span(v.Span);
        OptionalNumber(v.Value);
        Text(v.Unit);
    }

    private void WallsCommand(WallsCommand v)
    {
        Span(v.Span);
        Text(v.Value);
    }

    private void Diagnostic(Diagnostic v)
    {
        Text(v.Code.Value);
        Int((int)v.Severity);
        Text(v.Message);
        Span(v.Span);
        List(v.RelatedSpans, static (w, x) => w.Span(x));
        Text(v.Hint);
        Text(v.HelpUri);
        Version(v.Version);
        Flag(v.HintNeedsReview);
    }

    private void Th2OptionList(Th2OptionList v) => List(v.Options, static (w, x) => w.Th2Option(x));

    private void LayoutOption(LayoutOption v)
    {
        Span(v.Span);
        Text(v.Key);
        Text(v.Value);
    }

    private void LayoutCodeBlock(LayoutCodeBlock v)
    {
        Span(v.Span);
        Text(v.Language);
    }

    private void LayoutSymbolDirective(LayoutSymbolDirective v)
    {
        Span(v.Span);
        Int((int)v.Action);
        Text(v.Kind);
        Text(v.Symbol);
        Text(v.Rest);
    }

    private void LineVertex(LineVertex v)
    {
        Span(v.Span);
        Number(v.X);
        Number(v.Y);
        Text(v.OptionsRaw);
        Th2OptionList(v.Options);
        OptionalPoint(v.Control1);
        OptionalPoint(v.Control2);
    }

    private void MapMemberRef(MapMemberRef v)
    {
        Span(v.Span);
        Text(v.Id);
    }

    private void Th2Option(Th2Option v)
    {
        Text(v.Name);
        Text(v.Value);
        Span(v.Span);
    }
}
