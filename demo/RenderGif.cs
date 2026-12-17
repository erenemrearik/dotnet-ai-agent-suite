// Turns the demo's output into a terminal-style GIF: the lines appear one by one, pausing where the
// demo waits on a tool call, and scroll like a terminal. The text is drawn by ffmpeg's libass filter.
//
// dotnet run demo/Demo.cs > demo-output.txt
// dotnet run demo/RenderGif.cs -- demo-output.txt docs/demo.gif [path/to/CascadiaMono.ttf]
//
// Needs ffmpeg on PATH, built with libass. The font defaults to Windows' Cascadia Mono.
using System.Diagnostics;
using System.Globalization;
using System.Text;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: dotnet run demo/RenderGif.cs -- <demo output> <gif> [font file]");
    return 2;
}

var output = File.ReadAllLines(args[0]);
var gif = Path.GetFullPath(args[1]);
var font = args.Length > 2 ? args[2] : @"C:\Windows\Fonts\CascadiaMono.ttf";

const int Width = 980;
const int Rows = 24;
const int FontSize = 20;
const int LineHeight = 26;
const int Padding = 20;
const int TitleBar = 36;
const int Height = TitleBar + Padding * 2 + Rows * LineHeight;
const string Command = "dotnet run demo/Demo.cs";

// Colours are ASS &HBBGGRR&.
const string Text = "&HF4D6CD&";
const string Dim = "&HA6857F&";
const string Heading = "&HEBDC89&";
const string Call = "&HA1E3A6&";
const string Label = "&HFAB489&";
const string Bar = "&H2E1E18&";
var severity = new Dictionary<string, string>
{
    ["Critical"] = "&HA88BF3&",
    ["High"] = "&H87B3FA&",
    ["Medium"] = "&HAFE2F9&",
    ["Low"] = Dim,
};

// Each frame of the terminal is the list of lines on screen from a moment on.
var lines = new List<string>();
var frames = new List<(double At, List<string> Lines)>();
var time = 0.6;

// The command is typed first, then the output follows with pauses that match the work being done.
for (var typed = 1; typed <= Command.Length; typed++)
{
    frames.Add((time, [Prompt(Command[..typed])]));
    time += 0.06;
}

lines.Add(Prompt(Command));
time += 1.2;
for (var i = 0; i < output.Length; i++)
{
    lines.Add(Colour(output[i]));
    frames.Add((time, [.. lines.TakeLast(Rows)]));
    var next = i + 1 < output.Length ? output[i + 1] : null;
    time += output[i].StartsWith("> ", StringComparison.Ordinal) ? 1.3
        : output[i].StartsWith("# ", StringComparison.Ordinal) ? 0.7
        : next is "" ? 2.8
        : 0.14;
}

var end = time + 6;
var ass = new StringBuilder();
ass.AppendLine("[Script Info]");
ass.AppendLine("ScriptType: v4.00+");
ass.AppendLine(Invariant($"PlayResX: {Width}"));
ass.AppendLine(Invariant($"PlayResY: {Height}"));
ass.AppendLine("WrapStyle: 2");
ass.AppendLine();
ass.AppendLine("[V4+ Styles]");
ass.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
ass.AppendLine(Invariant($"Style: Term,Cascadia Mono,{FontSize},{Text},{Text},&H000000&,&H000000&,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1"));
ass.AppendLine();
ass.AppendLine("[Events]");
ass.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

// The window: a title bar with three buttons and a caption.
Event(0, 0, end, Invariant($"{{\\an7\\pos(0,0)\\p1\\c{Bar}}}m 0 0 l {Width} 0 {Width} {TitleBar} 0 {TitleBar}"));
foreach (var (x, colour) in new[] { (22, "&H5F56FF&"), (46, "&H2EBDFF&"), (70, "&H3FC928&") })
{
    Event(1, 0, end, Invariant($"{{\\an7\\pos(0,0)\\p1\\c{colour}}}{Circle(x, TitleBar / 2, 6)}"));
}

Event(1, 0, end, Invariant($"{{\\an8\\pos({Width / 2},{(TitleBar - 18) / 2})\\fs16\\c{Dim}}}ef-sql-guard demo"));

for (var f = 0; f < frames.Count; f++)
{
    var until = f + 1 < frames.Count ? frames[f + 1].At : end;
    for (var row = 0; row < frames[f].Lines.Count; row++)
    {
        var y = TitleBar + Padding + row * LineHeight;
        Event(2, frames[f].At, until, Invariant($"{{\\pos({Padding},{y})}}{frames[f].Lines[row]}"));
    }
}

var work = Directory.CreateTempSubdirectory("demo-gif-");
try
{
    File.Copy(font, Path.Combine(work.FullName, Path.GetFileName(font)));
    File.WriteAllText(Path.Combine(work.FullName, "demo.ass"), ass.ToString(), new UTF8Encoding(false));

    // One pass builds a small palette from the frames, so the text keeps its colours and stays sharp.
    var ffmpeg = Process.Start(new ProcessStartInfo("ffmpeg")
    {
        WorkingDirectory = work.FullName,
        ArgumentList =
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", Invariant($"color=c=0x181E2E:s={Width}x{Height}:r=10:d={end:0.##}"),
            "-vf", "ass=demo.ass:fontsdir=.,split[a][b];[a]palettegen=max_colors=64[p];[b][p]paletteuse=dither=none",
            "-loop", "0", gif,
        },
    })!;
    await ffmpeg.WaitForExitAsync();
    if (ffmpeg.ExitCode != 0)
    {
        return ffmpeg.ExitCode;
    }
}
finally
{
    work.Delete(recursive: true);
}

Console.WriteLine(Invariant($"{gif}: {end:0.#} s, {new FileInfo(gif).Length / 1024:N0} KiB"));
return 0;

void Event(int layer, double start, double stop, string text) =>
    ass.AppendLine(Invariant($"Dialogue: {layer},{Clock(start)},{Clock(stop)},Term,,0,0,0,,{text}"));

string Prompt(string typed) => $"{{\\c{Call}}}${{\\c{Text}}} {Escape(typed)}";

// Colours one line of demo output by what it is: a heading, a tool call, a finding label or a message.
string Colour(string line)
{
    if (line.StartsWith("# The agent read", StringComparison.Ordinal))
    {
        return $"{{\\b1\\c{Call}}}{Escape(line)}";
    }

    if (line.StartsWith("# ", StringComparison.Ordinal))
    {
        return $"{{\\b1\\c{Heading}}}{Escape(line)}";
    }

    if (line.StartsWith("> ", StringComparison.Ordinal))
    {
        return $"{{\\c{Dim}}}tools/call {{\\c{Call}}}{Escape(line[2..])}";
    }

    if (line.StartsWith("    ", StringComparison.Ordinal))
    {
        return Escape(line);
    }

    if (line.StartsWith("  summary ", StringComparison.Ordinal))
    {
        return $"{{\\c{Dim}}}{Escape(line)}";
    }

    if (line.StartsWith("  safe for zero downtime:", StringComparison.Ordinal))
    {
        var verdict = line.EndsWith("False", StringComparison.Ordinal) ? severity["Critical"] : Call;
        return $"{{\\c{Dim}}}{Escape(line[..^5])}{{\\b1\\c{verdict}}}{Escape(line[^5..].Trim())}";
    }

    if (line.StartsWith("  ", StringComparison.Ordinal))
    {
        var parts = line.TrimStart().Split(' ', 3);
        var level = parts.Length > 1 && severity.TryGetValue(parts[1], out var c) ? c : Text;
        var rest = parts.Length > 2 ? " " + parts[2] : "";
        return $"{Escape("  ")}{{\\b1\\c{Label}}}{Escape(parts[0])}{{\\b0\\c{level}}} {Escape(parts.Length > 1 ? parts[1] : "")}{{\\c{Dim}}}{Escape(rest)}";
    }

    return Escape(line);
}

// libass drops leading spaces and reads braces and backslashes as markup; keep the text as it is.
static string Escape(string text) =>
    text.Replace("\\", "\\\u200B", StringComparison.Ordinal)
        .Replace("{", "(", StringComparison.Ordinal)
        .Replace("}", ")", StringComparison.Ordinal)
        .Replace(" ", "\\h", StringComparison.Ordinal);

static string Circle(int x, int y, int r)
{
    var k = (int)Math.Round(r * 0.5523);
    return Invariant($"m {x} {y - r} b {x + k} {y - r} {x + r} {y - k} {x + r} {y} b {x + r} {y + k} {x + k} {y + r} {x} {y + r} b {x - k} {y + r} {x - r} {y + k} {x - r} {y} b {x - r} {y - k} {x - k} {y - r} {x} {y - r}");
}

static string Clock(double seconds)
{
    var t = TimeSpan.FromSeconds(Math.Round(seconds, 2));
    return Invariant($"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}");
}

static string Invariant(FormattableString text) => FormattableString.Invariant(text);
