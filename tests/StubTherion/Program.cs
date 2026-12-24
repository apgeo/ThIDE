// A stand-in for Therion in the UI tests: answers the version probe, and for a configuration writes a
// small file for every "export … -o" and a therion.log with the length of the shots in the sourced
// files (rows of "from to length compass clino"), so a test can tell which version was built. A PDF it
// writes is a real one-page document, for the map viewer. It runs no command and knows nothing else.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

const string Banner = "therion 99.0.0 (2026-01-01)";
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
if (args.Contains("--version"))
{
    Console.WriteLine(Banner);
    return 0;
}

var config = Path.GetFullPath(args[^1]);
var folder = Path.GetDirectoryName(config)!;
var log = new StringBuilder();
void Say(string line)
{
    Console.WriteLine(line);
    log.Append(line).Append('\n');
}

Say(Banner);
Say("configuration file: " + config);
double length = 0;
int shots = 0;
foreach (var line in File.ReadAllLines(config))
{
    if (Regex.Match(line, @"^\s*source\s+""?([^""]+?)""?\s*$") is { Success: true } source)
    {
        foreach (var row in File.ReadAllLines(Path.Combine(folder, source.Groups[1].Value)))
            if (Regex.Match(row, @"^\s*\w+\s+\w+\s+([\d.]+)\s+[\d.]+\s+-?[\d.]+\s*$") is { Success: true } shot)
            {
                length += double.Parse(shot.Groups[1].Value, CultureInfo.InvariantCulture);
                shots++;
            }
    }
    else if (Regex.Match(line, @"^\s*export\b.*\s-o\s+(?:""([^""]+)""|(\S+))") is { Success: true } export)
    {
        var name = export.Groups[1].Success ? export.Groups[1].Value : export.Groups[2].Value;
        var output = Path.Combine(folder, name);
        File.WriteAllText(output, Path.GetExtension(output) == ".pdf" ? Pdf(length) : "stub output, " + length.ToString("0.00", CultureInfo.InvariantCulture) + " m\n", Encoding.Latin1);
        Say("writing " + name + " ... done");
    }
}
var metres = length.ToString("0.00", CultureInfo.InvariantCulture);
Say("####################### cavern log file ########################");
Say($" 1> Survey contains {shots + 1} survey stations, joined by {shots} legs.");
Say($" 2> Total length of survey legs =   {metres}m ( {metres}m adjusted)");
Say("#################### end of cavern log file ####################");
Say("compilation time: 1 sec");
File.WriteAllText(Path.Combine(folder, "therion.log"), log.ToString());
return 0;

// One page that says which length was built.
static string Pdf(double length)
{
    var text = $"BT /F1 24 Tf 40 100 Td (Stub map, {length.ToString("0.0", CultureInfo.InvariantCulture)} m) Tj ET";
    string[] objects =
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
        $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
    ];
    var pdf = new StringBuilder("%PDF-1.4\n");
    var offsets = new List<int>();
    for (int i = 0; i < objects.Length; i++)
    {
        offsets.Add(pdf.Length);
        pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
    }
    int xref = pdf.Length;
    pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
    foreach (var o in offsets) pdf.Append(o.ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
    pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    return pdf.ToString();
}
