// A stand-in for Blender in the UI tests: answers the version probe, and for a run writes a small
// file where the scene would have been rendered and prints the progress lines the real run prints.
// The application gives Blender either a scene plan with the player that plays it, or a generated
// script; the stub reads where the output goes from whichever it was given. It keeps a copy of
// each script, and of each plan, in $THIDE_STUB_BLENDER_SCRIPTS, so a test can check what the
// application made. With THIDE_STUB_BLENDER_FAIL set, a run ends as a Blender that crashed does.
// Started to show a scene in its window (the player's "--build-only"), it renders nothing and
// keeps the plan as built-plan-<n>.json: the name says how it was started.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args.Contains("--version"))
{
    Console.WriteLine("Blender 99.0.0 (stub)");
    return 0;
}

if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("THIDE_STUB_BLENDER_FAIL")))
{
    Console.Error.WriteLine("Error: the stub was told to fail");
    return 1;
}

var script = args[Array.IndexOf(args, "--python") + 1];
var own = args.Contains("--") ? args[(Array.IndexOf(args, "--") + 1)..] : [];
var planPath = Path.Combine(Path.GetDirectoryName(script)!, "scene-plan.json");
var keep = Environment.GetEnvironmentVariable("THIDE_STUB_BLENDER_SCRIPTS");
if (!string.IsNullOrEmpty(keep))
{
    Directory.CreateDirectory(keep);
    var number = Directory.GetFileSystemEntries(keep).Length;
    if (File.Exists(planPath))
    {
        var prefix = own.Contains("--build-only") ? "built-plan" : "scene-plan";
        File.Copy(planPath, Path.Combine(keep, $"{prefix}-{number}.json"), overwrite: true);
    }
    else
    {
        File.Copy(script, Path.Combine(keep, $"render-{number}.py"), overwrite: true);
    }
}

if (own.Contains("--build-only"))
{
    Say("phase=scene", "built=1");
    return 0;
}

if (File.Exists(planPath))
{
    // The player: one stage, or the first (frames) and the second (compose) of two.
    using var plan = JsonDocument.Parse(File.ReadAllText(planPath));
    var output = plan.RootElement.GetProperty("output");
    var stage = Option("--stage") ?? "all";
    var frames = Option("--frames") ?? Path.Combine(Path.GetDirectoryName(planPath)!, "frames");
    if (stage == "frames")
    {
        Write(Path.Combine(frames, "frame_0001.png"));
        Say("phase=render", "frames=1", "frame=1/1", "done=1");
    }
    else
    {
        if (stage == "compose")
        {
            Say("phase=compose");
            if (!own.Contains("--keep-frames"))
            {
                try { Directory.Delete(frames, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        else
        {
            Say("phase=render");
        }

        var kind = output.GetProperty("kind").GetString();
        var extension = kind == "video"
            ? "." + (output.TryGetProperty("container", out var container) ? container.GetString() : "mp4")
            : ".png";
        var fileName = output.GetProperty("baseName").GetString() + (kind == "frames" ? "_0001" : "") + extension;
        var directory = output.TryGetProperty("directory", out var folder) ? folder.GetString()! : ".";
        var written = Write(Path.Combine(directory, fileName));
        Say("frames=1", "frame=1/1", "output=" + written, "done=1");
    }

    return 0;
}

// A generated script: the folder is a Python string literal, whose escapes Regex.Unescape reads.
var text = File.ReadAllText(script).ReplaceLineEndings("\n");
var outDir = Regex.Unescape(Regex.Match(text, "^OUT_DIR = \"(.*)\"$", RegexOptions.Multiline).Groups[1].Value);
var name = Regex.Match(text, """scene\.render\.filepath = os\.path\.join\(OUT_DIR, "([^"]+)"\)""").Groups[1].Value;
if (outDir.Length == 0 || name.Length == 0)
{
    Console.Error.WriteLine("Error: the stub found no output in the script");
    return 1;
}

var target = Write(Path.Combine(outDir, name.Replace("####", "0001")));
Say("phase=render", "frames=1", "frame=1/1", "output=" + target, "done=1");
return 0;

string? Option(string option)
{
    var at = Array.IndexOf(own, option);
    return at < 0 ? null : own[at + 1];
}

static void Say(params string[] lines)
{
    foreach (var line in lines) Console.WriteLine("THIDE:" + line);
}

static string Write(string path)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, "stub render\n"u8.ToArray());
    return path;
}
