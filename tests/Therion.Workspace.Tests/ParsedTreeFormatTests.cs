// The stored form of a syntax tree must carry every property of every node type. The nodes are filled
// in by reflection, so a type or a property added to the tree fails here until the format has it.

using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Workspace.Tests;

public class ParsedTreeFormatTests
{
    private const string FilePath = "/p/cave.th";

    public static TheoryData<Type> NodeTypes()
    {
        var types = new TheoryData<Type>();
        foreach (var type in typeof(TherionNode).Assembly.GetTypes())
            if (!type.IsAbstract && typeof(TherionNode).IsAssignableFrom(type)
                && type != typeof(TherionFile) && type != typeof(XviFile))   // the root; not a source file
                types.Add(type);
        return types;
    }

    [Theory]
    [MemberData(nameof(NodeTypes))]
    public void Every_property_of_a_node_comes_back(Type type)
    {
        foreach (bool filled in new[] { true, false })
        {
            var node = (TherionNode)new Filler(filled).Make(type, depth: 0)!;
            var back = RoundTrip(File([node])).Value!.Children;
            AssertSame(node, Assert.Single(back), type.Name);
        }
    }

    [Fact]
    public void Diagnostics_come_back()
    {
        var diagnostic = (Diagnostic)new Filler(filled: true).Make(typeof(Diagnostic), depth: 0)!;
        var back = RoundTrip(new ParseResult<TherionFile>(null, [diagnostic]));
        Assert.Null(back.Value);
        AssertSame(diagnostic, Assert.Single(back.Diagnostics), "Diagnostic");
    }

    [Theory]
    [InlineData("a.th", "encoding utf-8\nsurvey a -title \"Peștera ț\"\n centreline\n  date 2020.01.02\n  units tape feet\n  data normal from to tape compass clino\n  1 2 3.5 10 - # c\n  2 3 x 400 -95\n  flags duplicate\n  equate 1 2@b\n endcentreline\n input b\nendsurvey z\nnonsense 1\n")]
    [InlineData("a.th2", "scrap s -projection plan\npoint 1 2 station -name 1@a\npoint 3 4 nonsense -orientation 20\nline wall -id w -subtype odd\n 1 2\n 3 4 5 6 7 8\n smooth off\nendline\narea water\n w\nendarea\nendscrap\n")]
    [InlineData("a.thconfig", "source a.th\nlayout l\n copy k\n scale 1 500\n symbol-hide point station\n code tex-map\n  \\def\\x{1}\n endcode\nendlayout\nselect a\nexport map -o a.pdf -fmt pdf\n")]
    [InlineData("a.th", "")]
    public void A_parsed_file_comes_back(string path, string text)
    {
        var parse = TherionWorkspace.ParseText(path, text);
        var data = ParsedTreeWriter.Write(path, parse);
        AssertSame(parse, ParsedTreeReader.Read(path, data, 0), "parse");
    }

    private static ParseResult<TherionFile> File(ImmutableArray<TherionNode> children) =>
        new(new TherionFile(new(FilePath, new(1, 1), new(9, 9), 0, 90), FilePath, children, new(1, 2, 3, "x")), []);

    private static ParseResult<TherionFile> RoundTrip(ParseResult<TherionFile> parse) =>
        ParsedTreeReader.Read(FilePath, ParsedTreeWriter.Write(FilePath, parse), 0);

    private static void AssertSame(object? expected, object? actual, string where)
    {
        if (expected is null || actual is null) { Assert.True(expected is null && actual is null, where); return; }
        var type = expected.GetType();
        Assert.True(type == actual.GetType(), where);
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(SourceSpan)
            || type.FullName!.StartsWith("System.ValueTuple"))
        {
            Assert.True(expected.Equals(actual), $"{where}: {expected} / {actual}");
            return;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
        {
            var isDefault = type.GetProperty("IsDefault")!;
            Assert.True(Equals(isDefault.GetValue(expected), isDefault.GetValue(actual)), where);
            if ((bool)isDefault.GetValue(expected)!) return;
            var a = ((IEnumerable)expected).Cast<object?>().ToList();
            var b = ((IEnumerable)actual).Cast<object?>().ToList();
            Assert.True(a.Count == b.Count, $"{where}: {a.Count} / {b.Count} items");
            for (int i = 0; i < a.Count; i++) AssertSame(a[i], b[i], $"{where}[{i}]");
            return;
        }
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.GetIndexParameters().Length == 0)
                AssertSame(property.GetValue(expected), property.GetValue(actual), $"{where}.{property.Name}");
    }

    /// <summary>Makes objects whose every property has a value of its own - or, not filled, none.</summary>
    private sealed class Filler(bool filled)
    {
        private int _next = 1;

        public object? Make(Type type, int depth)
        {
            int n = _next++;
            if (Nullable.GetUnderlyingType(type) is { } inner) return filled ? Make(inner, depth) : null;
            if (type == typeof(string)) return filled ? "text " + n : "";
            if (type == typeof(int)) return filled ? n * 1000 - 5000 : 0;
            if (type == typeof(double)) return filled ? n + 0.1 : 0d;
            if (type == typeof(bool)) return filled;
            if (type.IsEnum) return Enum.GetValues(type).GetValue(filled ? Enum.GetValues(type).Length - 1 : 0);
            if (type == typeof(SourceSpan))
                return filled ? new SourceSpan(n % 2 == 0 ? FilePath : "other", new(n, 2), new(n + 1, 3), n * 7, 11) : default(SourceSpan);
            if (type == typeof((double, double))) return (n + 0.25, n + 0.5);
            if (type == typeof(TherionNode))
                return new TrivialComment((SourceSpan)Make(typeof(SourceSpan), depth)!, "child " + n);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ImmutableArray<>))
            {
                var element = type.GetGenericArguments()[0];
                var items = Array.CreateInstance(element, filled ? 2 : 0);
                for (int i = 0; i < items.Length; i++) items.SetValue(Make(element, depth + 1), i);
                return typeof(ImmutableArray).GetMethods().Single(m => m.Name == "Create"
                        && m.GetParameters() is [{ ParameterType.IsArray: true }] && m.GetParameters()[0].IsDefined(typeof(ParamArrayAttribute)))
                    .MakeGenericMethod(element).Invoke(null, [items]);
            }

            Assert.True(depth < 8, type.Name);
            var constructor = type.GetConstructors()
                .Where(c => c.GetParameters().All(p => p.ParameterType != type))
                .MaxBy(c => c.GetParameters().Length)!;
            var made = constructor.Invoke(constructor.GetParameters().Select(p => Make(p.ParameterType, depth + 1)).ToArray());
            var given = constructor.GetParameters().Select(p => p.Name!.ToLowerInvariant()).ToHashSet();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (property.SetMethod is not null && !given.Contains(property.Name.ToLowerInvariant())
                    && property.Name != nameof(TherionCommand.Keyword))   // fixed by the type
                    property.SetValue(made, Make(property.PropertyType, depth + 1));
            return made;
        }
    }
}
