using System.Globalization;
using System.Text;
using ModelContextProtocol;

namespace EfSqlGuard.Mcp.Tools;

/// <summary>Opens a log file the agent names, and nothing that is not a plain local file.</summary>
internal static class LogFile
{
    private const int BufferSize = 16 * 1024;
    private const int MaxLinks = 40;
    private const string NotLocal = "logPath must be the absolute path of a local file.";

    public static TextReader Open(string path)
    {
        try
        {
            // Unix reads //server/share as /server/share, but it was meant as a network path.
            if (!Path.IsPathFullyQualified(path)
                || path.StartsWith("//", StringComparison.Ordinal)
                || ResolveLocal(Path.GetFullPath(path), MaxLinks) is not { } resolved)
            {
                throw new McpException(NotLocal);
            }

            // Opening a named pipe waits for a writer, and nothing could cancel that. Unix reports
            // no length for pipes, sockets and devices, and an empty file has nothing to read.
            if (!OperatingSystem.IsWindows()
                && new FileInfo(resolved).Length == 0)
            {
                return TextReader.Null;
            }

            // The path that was checked, not the one with links. The application may still be writing to it.
            var stream = new FileStream(resolved, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.CanSeek)
            {
                return new StreamReader(stream);
            }

            stream.Dispose();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new McpException("logPath could not be opened. Check that the file exists and is readable.", e);
        }

        throw new McpException(NotLocal);
    }

    // \\server\share, a mapped drive or a link to either would send the user's Windows credentials to
    // that server; \\.\ and /dev name devices, and /proc/self/fd/0 is the protocol's own input.
    // Links are followed one at a time, so a remote target is refused before anything touches it.
    // Returns the path without links, or null when it is not local.
    private static string? ResolveLocal(string path, int linksLeft)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || path.StartsWith("/dev/", StringComparison.Ordinal)
            || path.StartsWith("/proc/", StringComparison.Ordinal))
        {
            return null;
        }

        var root = Path.GetPathRoot(path)!;
        if (OperatingSystem.IsWindows() && new DriveInfo(root).DriveType == DriveType.Network)
        {
            return null;
        }

        var current = root;
        var parts = path[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            if (new FileInfo(current).LinkTarget is { } target)
            {
                var resolved = Path.GetFullPath(target, Path.GetDirectoryName(current)!);
                return linksLeft > 0 ? ResolveLocal(Path.Combine([resolved, .. parts[(i + 1)..]]), linksLeft - 1) : null;
            }
        }

        return current;
    }

    /// <summary>The lines of a log, stopping with a tool error once it is longer than allowed.</summary>
    public static IEnumerable<string> Lines(TextReader reader, int maxCharacters, CancellationToken cancellationToken)
    {
        // Not ReadLine: a file without line breaks would be read whole before its size is known.
        var buffer = new char[BufferSize];
        var line = new StringBuilder();
        long total = 0;
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total += read;
            if (total > maxCharacters)
            {
                throw new McpException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"The log is over the limit of {maxCharacters:N0} characters. Pass the part with the slow request."));
            }

            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == '\n')
                {
                    yield return TakeLine(line.Append(buffer, start, i - start));
                    start = i + 1;
                }
            }

            line.Append(buffer, start, read - start);
        }

        if (line.Length > 0)
        {
            yield return TakeLine(line);
        }
    }

    private static string TakeLine(StringBuilder line)
    {
        var text = line.ToString().TrimEnd('\r');
        line.Clear();
        return text;
    }
}
