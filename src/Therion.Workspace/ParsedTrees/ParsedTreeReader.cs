// Reads back what ParsedTreeWriter wrote: the same fields in the same order.

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Workspace;

internal sealed class ParsedTreeReader
{
    private readonly string _path;
    private readonly byte[] _data;
    private readonly string[] _texts;
    private int _at;
    private int _line, _offset;   // start of the span read last

    private ParsedTreeReader(string path, byte[] data, int start)
    {
        _path = path;
        _data = data;
        _at = start;
        _texts = new string[Count()];
        for (int i = 0; i < _texts.Length; i++)
        {
            int bytes = Count();
            _texts[i] = Encoding.UTF8.GetString(_data, _at, bytes);
            _at += bytes;
        }
    }

    /// <summary>The parse stored in <paramref name="data"/> from <paramref name="start"/> on, for the file <paramref name="path"/>.</summary>
    public static ParseResult<TherionFile> Read(string path, byte[] data, int start)
    {
        var r = new ParsedTreeReader(path, data, start);
        var file = r.Flag()
            ? new TherionFile(r.Span(), r.Text()!, r.List(static r => r.Node()), r.Version()!)
            : null;
        return new ParseResult<TherionFile>(file, r.List(static r => r.Diagnostic()));
    }

    private byte Byte() => _data[_at++];
    private bool Flag() => Byte() != 0;

    private int Count()
    {
        uint value = 0;
        for (int shift = 0; ; shift += 7)
        {
            uint part = _data[_at++];
            value |= (part & 0x7F) << shift;
            if (part < 0x80) return (int)value;
        }
    }

    private int Int()
    {
        uint value = (uint)Count();
        return (int)(value >> 1) ^ -(int)(value & 1);
    }

    private double Number()
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(_data.AsSpan(_at));
        _at += sizeof(double);
        return value;
    }

    private double? OptionalNumber() => Flag() ? Number() : null;

    private (double X, double Y)? OptionalPoint() => Flag() ? (Number(), Number()) : null;

    private string? Text() => Count() switch
    {
        0 => null,
        1 => _path,
        var i => _texts[i - 2],
    };

    private TherionSyntaxVersion? Version() => Flag() ? new(Int(), Int(), Int(), Text()!) : null;

    private SourceSpan Span()
    {
        var file = Text()!;
        int line = _line + Int(), column = Int();
        int endLine = line + Int(), endColumn = Int();
        int offset = _offset + Int(), length = Int();
        _line = line;
        _offset = offset;
        return new(file, new(line, column), new(endLine, endColumn), offset, length);
    }

    private ImmutableArray<T> List<T>(Func<ParsedTreeReader, T> read)
    {
        int count = Count();
        if (count == 0) return default;
        if (count == 1) return ImmutableArray<T>.Empty;
        var values = new T[count - 1];
        for (int i = 0; i < values.Length; i++) values[i] = read(this);
        return ImmutableCollectionsMarshal.AsImmutableArray(values);
    }

    private ImmutableArray<string> Texts() => List(static r => r.Text()!);

    private TherionNode Node() => (NodeKind)Byte() switch
    {
        NodeKind.AreaObject => AreaObject(),
        NodeKind.BreakCommand => BreakCommand(),
        NodeKind.CalibrateCommand => CalibrateCommand(),
        NodeKind.CentrelineCommand => CentrelineCommand(),
        NodeKind.CsCommand => CsCommand(),
        NodeKind.DataCommand => DataCommand(),
        NodeKind.DataRow => DataRow(),
        NodeKind.DateCommand => DateCommand(),
        NodeKind.DeclinationCommand => DeclinationCommand(),
        NodeKind.EquateCommand => EquateCommand(),
        NodeKind.ExploDateCommand => ExploDateCommand(),
        NodeKind.ExploTeamCommand => ExploTeamCommand(),
        NodeKind.ExportCommand => ExportCommand(),
        NodeKind.ExtendCommand => ExtendCommand(),
        NodeKind.FlagsCommand => FlagsCommand(),
        NodeKind.GradeCommand => GradeCommand(),
        NodeKind.GridAngleCommand => GridAngleCommand(),
        NodeKind.GroupCommand => GroupCommand(),
        NodeKind.InferCommand => InferCommand(),
        NodeKind.InputCommand => InputCommand(),
        NodeKind.InstrumentCommand => InstrumentCommand(),
        NodeKind.JoinCommand => JoinCommand(),
        NodeKind.LayoutCommand => LayoutCommand(),
        NodeKind.LineObject => LineObject(),
        NodeKind.MapCommand => MapCommand(),
        NodeKind.MapsCommand => MapsCommand(),
        NodeKind.MarkCommand => MarkCommand(),
        NodeKind.PointObject => PointObject(),
        NodeKind.ScanCommand => ScanCommand(),
        NodeKind.ScrapBlock => ScrapBlock(),
        NodeKind.SdCommand => SdCommand(),
        NodeKind.SelectCommand => SelectCommand(),
        NodeKind.ShotAttributeCommand => ShotAttributeCommand(),
        NodeKind.SketchReference => SketchReference(),
        NodeKind.StationCommand => StationCommand(),
        NodeKind.StationFix => StationFix(),
        NodeKind.StationNamesCommand => StationNamesCommand(),
        NodeKind.SurfaceCommand => SurfaceCommand(),
        NodeKind.SurveyCommand => SurveyCommand(),
        NodeKind.TeamCommand => TeamCommand(),
        NodeKind.TrivialComment => TrivialComment(),
        NodeKind.UnitsCommand => UnitsCommand(),
        NodeKind.UnknownCommand => UnknownCommand(),
        NodeKind.VThresholdCommand => VThresholdCommand(),
        NodeKind.WallsCommand => WallsCommand(),
        var kind => throw new InvalidDataException($"Unknown node kind {(int)kind}."),
    };

    private AreaObject AreaObject() => new(
        Span: Span(),
        AreaType: Text()!,
        OptionsRaw: Text()!,
        BorderLineIds: Texts(),
        IsTerminated: Flag())
    {
        Options = Th2OptionList(),
        BodyOptionsRaw = Texts(),
    };

    private BreakCommand BreakCommand() => new(
        Span: Span());

    private CalibrateCommand CalibrateCommand() => new(
        Span: Span(),
        Quantities: Texts(),
        ZeroError: Number(),
        Scale: OptionalNumber(),
        Raw: Text()!);

    private CentrelineCommand CentrelineCommand() => new(
        Span: Span(),
        OptionsRaw: Text()!,
        Children: List(static r => r.Node()),
        IsTerminated: Flag());

    private CsCommand CsCommand() => new(
        Span: Span(),
        System: Text()!);

    private DataCommand DataCommand() => new(
        Span: Span(),
        Style: Text()!,
        Fields: Texts());

    private DataRow DataRow() => new(
        Span: Span(),
        Values: Texts(),
        LeadingComment: Text(),
        TrailingComment: Text())
    {
        ValueSpans = List(static r => r.Span()),
    };

    private DateCommand DateCommand() => new(
        Span: Span(),
        Value: Text()!);

    private DeclinationCommand DeclinationCommand() => new(
        Span: Span(),
        SingleValue: OptionalNumber(),
        Unit: Text(),
        IsReset: Flag(),
        Raw: Text()!);

    private EquateCommand EquateCommand() => new(
        Span: Span(),
        Stations: Texts())
    {
        StationSpans = List(static r => r.Span()),
    };

    private ExploDateCommand ExploDateCommand() => new(
        Span: Span(),
        Value: Text()!);

    private ExploTeamCommand ExploTeamCommand() => new(
        Span: Span(),
        Name: Text()!,
        OptionsRaw: Text()!);

    private ExportCommand ExportCommand() => new(
        Span: Span(),
        ExportType: Text()!,
        OptionsRaw: Text()!)
    {
        Format = Text(),
        Output = Text(),
    };

    private ExtendCommand ExtendCommand() => new(
        Span: Span(),
        Spec: Text()!,
        Stations: Texts());

    private FlagsCommand FlagsCommand() => new(
        Span: Span(),
        Tokens: Texts());

    private GradeCommand GradeCommand() => new(
        Span: Span(),
        Grades: Texts())
    {
        IsBlockDefinition = Flag(),
    };

    private GridAngleCommand GridAngleCommand() => new(
        Span: Span(),
        Value: OptionalNumber(),
        Unit: Text());

    private GroupCommand GroupCommand() => new(
        Span: Span(),
        Children: List(static r => r.Node()),
        IsTerminated: Flag());

    private InferCommand InferCommand() => new(
        Span: Span(),
        What: Text()!,
        On: Flag());

    private InputCommand InputCommand() => new(
        Span: Span(),
        Path: Text()!);

    private InstrumentCommand InstrumentCommand() => new(
        Span: Span(),
        Quantities: Texts(),
        Description: Text()!);

    private JoinCommand JoinCommand() => new(
        Span: Span(),
        Targets: Texts(),
        OptionsRaw: Text()!);

    private LayoutCommand LayoutCommand() => new(
        Span: Span(),
        Id: Text()!,
        OptionsRaw: Text()!,
        Options: List(static r => r.LayoutOption()),
        CodeBlocks: List(static r => r.LayoutCodeBlock()),
        IsTerminated: Flag())
    {
        CopyFrom = Text(),
        CoordinateSystem = Text(),
        SymbolSet = Text(),
        SymbolDirectives = List(static r => r.LayoutSymbolDirective()),
    };

    private LineObject LineObject() => new(
        Span: Span(),
        LineType: Text()!,
        OptionsRaw: Text()!,
        Vertices: List(static r => r.LineVertex()),
        IsTerminated: Flag())
    {
        Options = Th2OptionList(),
    };

    private MapCommand MapCommand() => new(
        Span: Span(),
        Id: Text()!,
        OptionsRaw: Text()!,
        IsTerminated: Flag())
    {
        Members = List(static r => r.MapMemberRef()),
        Projection = Text(),
    };

    private MapsCommand MapsCommand() => new(
        Span: Span(),
        On: Flag(),
        IsOffset: Flag());

    private MarkCommand MarkCommand() => new(
        Span: Span(),
        Stations: Texts(),
        MarkType: Text()!)
    {
        StationSpans = List(static r => r.Span()),
    };

    private PointObject PointObject() => new(
        Span: Span(),
        X: Number(),
        Y: Number(),
        PointType: Text()!,
        OptionsRaw: Text()!)
    {
        Options = Th2OptionList(),
    };

    private ScanCommand ScanCommand() => new(
        Span: Span(),
        OptionsRaw: Text()!,
        IsTerminated: Flag());

    private ScrapBlock ScrapBlock() => new(
        Span: Span(),
        Id: Text()!,
        OptionsRaw: Text()!,
        Sketches: List(static r => r.SketchReference()),
        Children: List(static r => r.Node()),
        IsTerminated: Flag());

    private SdCommand SdCommand() => new(
        Span: Span(),
        Quantities: Texts(),
        Value: OptionalNumber(),
        Unit: Text(),
        Raw: Text()!);

    private SelectCommand SelectCommand() => new(
        Span: Span(),
        Object: Text()!,
        OptionsRaw: Text()!,
        IsUnselect: Flag());

    private ShotAttributeCommand ShotAttributeCommand() => new(
        Span: Span(),
        Arguments: Texts());

    private SketchReference SketchReference() => new(
        Span: Span(),
        XviPath: Text()!,
        X: Number(),
        Y: Number());

    private StationCommand StationCommand() => new(
        Span: Span(),
        Station: Text()!,
        Comment: Text(),
        Flags: Texts())
    {
        StationSpan = Span(),
    };

    private StationFix StationFix() => new(
        Span: Span(),
        Station: Text()!,
        X: Number(),
        Y: Number(),
        Z: Number(),
        OptionsRaw: Text()!)
    {
        StationSpan = Span(),
    };

    private StationNamesCommand StationNamesCommand() => new(
        Span: Span(),
        Prefix: Text()!,
        Suffix: Text()!);

    private SurfaceCommand SurfaceCommand() => new(
        Span: Span(),
        OptionsRaw: Text()!,
        IsTerminated: Flag());

    private SurveyCommand SurveyCommand() => new(
        Span: Span(),
        Name: Text()!,
        OptionsRaw: Text()!,
        Children: List(static r => r.Node()),
        IsTerminated: Flag())
    {
        NameSpan = Span(),
    };

    private TeamCommand TeamCommand() => new(
        Span: Span(),
        Name: Text()!,
        OptionsRaw: Text()!);

    private TrivialComment TrivialComment() => new(
        Span: Span(),
        Text: Text()!);

    private UnitsCommand UnitsCommand() => new(
        Span: Span(),
        Quantities: Texts(),
        Factor: OptionalNumber(),
        Unit: Text()!,
        Raw: Text()!);

    private UnknownCommand UnknownCommand() => new(
        Span: Span(),
        Keyword: Text()!,
        RawArguments: Text()!);

    private VThresholdCommand VThresholdCommand() => new(
        Span: Span(),
        Value: OptionalNumber(),
        Unit: Text());

    private WallsCommand WallsCommand() => new(
        Span: Span(),
        Value: Text()!);

    private Diagnostic Diagnostic() => new(
        Code: new DiagnosticCode(Text()!),
        Severity: (DiagnosticSeverity)Int(),
        Message: Text()!,
        Span: Span(),
        RelatedSpans: List(static r => r.Span()),
        Hint: Text(),
        HelpUri: Text(),
        Version: Version())
    {
        HintNeedsReview = Flag(),
    };

    private Th2OptionList Th2OptionList()
    {
        var options = List(static r => r.Th2Option());
        return options.IsDefaultOrEmpty ? Syntax.Th2OptionList.Empty : new(options);
    }

    private LayoutOption LayoutOption() => new(
        Span: Span(),
        Key: Text()!,
        Value: Text()!);

    private LayoutCodeBlock LayoutCodeBlock() => new(
        Span: Span(),
        Language: Text()!);

    private LayoutSymbolDirective LayoutSymbolDirective() => new(
        Span: Span(),
        Action: (SymbolDirectiveKind)Int(),
        Kind: Text()!,
        Symbol: Text()!,
        Rest: Text()!);

    private LineVertex LineVertex() => new(
        Span: Span(),
        X: Number(),
        Y: Number(),
        OptionsRaw: Text()!)
    {
        Options = Th2OptionList(),
        Control1 = OptionalPoint(),
        Control2 = OptionalPoint(),
    };

    private MapMemberRef MapMemberRef() => new(
        Span: Span(),
        Id: Text()!);

    private Th2Option Th2Option() => new(
        Name: Text()!,
        Value: Text()!,
        Span: Span());
}
