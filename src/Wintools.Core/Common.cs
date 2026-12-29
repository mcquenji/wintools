using System.Diagnostics;
using System.Text;
using Windows.Win32;

namespace Wintools.Core;

/// <summary>Whether something belongs to the signed-in user or to everyone who uses this PC.</summary>
public enum Scope { User, Machine }

/// <summary>An error whose message is written for the person using the app.</summary>
public class WintoolsException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The Windows permission prompt was declined.</summary>
public sealed class PermissionDeclinedException()
    : WintoolsException("Nothing was changed, because Windows did not get your permission.");

public static class Errors
{
    /// <summary>Puts an error into words that make sense without knowing how Windows works.</summary>
    public static string Describe(Exception e) => e switch
    {
        WintoolsException => e.Message,
        UnauthorizedAccessException or System.Security.SecurityException => "Windows does not allow this change.",
        FileNotFoundException or DirectoryNotFoundException => "The file or folder no longer exists.",
        IOException => "The file is in use or cannot be reached. Try again in a moment.",
        TimeoutException => "Windows took too long to answer. Try again.",
        InvalidOperationException { InnerException: { } inner } => Describe(inner),
        _ => e.Message,
    };
}

/// <summary>Writes files so that a crash or a full disk never leaves half of one behind.</summary>
public static class SafeFile
{
    public static void Write(string path, string text, Encoding? encoding = null)
    {
        // Settings such as the SSH config are often links into a folder that is synced or versioned.
        if (File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target)
            path = target.FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".wintools-new";
        File.WriteAllText(temporary, text, encoding ?? new UTF8Encoding(false));
        if (File.Exists(path))
        {
            // Unlike a move, this keeps the permissions and attributes of the file.
            File.Replace(temporary, path, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporary, path);
        }
    }
}

/// <summary>What Windows knows about a program file.</summary>
public sealed record ProgramInfo(string? Path, string? Name, string? Company, bool Exists)
{
    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    // Descriptions that say what kind of file it is instead of which app it belongs to.
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "update", "updater", "launcher", "electron", "setup", "app", "application", "helper", "service", "installer",
        "node.js", "node.js javascript runtime", "java(tm) platform se binary", "windows command processor",
        "windows host process (rundll32)", "microsoft ® windows based script host",
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ProgramInfo> Cache = new(StringComparer.OrdinalIgnoreCase);

    public bool IsPartOfWindows => Path is not null
        && Path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
        && (Company is null || Company.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase));

    public static ProgramInfo For(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new ProgramInfo(null, null, null, false);
        if (Cache.TryGetValue(path, out var known))
            return known;
        if (!File.Exists(path))
            return new ProgramInfo(path, null, null, false);

        string? name = null, company = null;
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            name = Clean(version.FileDescription);
            if (name is null || Generic.Contains(name))
                name = Clean(version.ProductName) is { } product && !Generic.Contains(product) ? product : null;
            company = Clean(version.CompanyName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The name stays unknown.
        }
        return Cache[path] = new ProgramInfo(path, name, company, true);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public static class CommandLine
{
    private static readonly string[] Extensions = [".exe", ".com", ".bat", ".cmd"];

    /// <summary>Finds the program in a command like <c>C:\Program Files\App\app.exe -min</c>, with or without quotes.</summary>
    public static string? FindProgram(string? command, Func<string, bool>? exists = null)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        exists ??= File.Exists;
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        // Service paths can come in these kernel spellings.
        if (command.StartsWith(@"\??\"))
            command = command[4..];
        if (command.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            command = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + command[11..];

        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            var quoted = end < 0 ? command[1..] : command[1..end];
            return Resolve(quoted, exists) ?? quoted;
        }

        // Without quotes a path can contain spaces, so try longer and longer parts as Windows does.
        for (var space = command.IndexOf(' '); space > 0; space = command.IndexOf(' ', space + 1))
        {
            if (Resolve(command[..space], exists) is { } program)
                return program;
        }
        if (Resolve(command, exists) is { } whole)
            return whole;

        foreach (var extension in Extensions)
        {
            var at = command.IndexOf(extension + " ", StringComparison.OrdinalIgnoreCase);
            if (at > 0)
                return command[..(at + extension.Length)];
        }
        return command.Split(' ')[0] is { } first && first.Contains('\\') && !Path.HasExtension(first) ? command : command.Split(' ')[0];
    }

    private static string? Resolve(string candidate, Func<string, bool> exists)
    {
        if (candidate.Length == 0)
            return null;
        if (candidate.Contains('\\') || candidate.Contains('/'))
        {
            if (exists(candidate))
                return candidate;
            return Path.HasExtension(candidate) ? null : Extensions.Select(e => candidate + e).FirstOrDefault(exists);
        }

        var names = Path.HasExtension(candidate) ? [candidate] : Extensions.Select(e => candidate + e);
        var folders = new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries));
        return folders.SelectMany(folder => names.Select(name => Path.Combine(folder.Trim('"'), name))).FirstOrDefault(exists);
    }
}

public static class IndirectString
{
    /// <summary>Resolves texts Windows stores as a reference into a file, such as <c>@shell32.dll,-8964</c>.</summary>
    public static string? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (text[0] != '@')
            return text.Trim();
        var buffer = new char[1024];
        if (PInvoke.SHLoadIndirectString(text, buffer).Failed)
            return null;
        var result = new string(buffer, 0, Math.Max(0, Array.IndexOf(buffer, '\0'))).Trim();
        return result.Length == 0 || result[0] == '@' ? null : result;
    }
}

/// <summary>Runs command line programs that have no window of their own.</summary>
public static class Tool
{
    public static async Task<(int Code, string Output)> RunAsync(string program, IEnumerable<string> arguments, TimeSpan? timeout = null,
        string? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(program)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            start.Environment[name] = value;
        if (input is not null)
            start.StandardInputEncoding = new UTF8Encoding(false);

        using var process = Process.Start(start) ?? throw new WintoolsException($"{program} could not be started.");
        try
        {
            if (input is not null)
                await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended without reading everything. Its exit code and output say why.
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException();
        }
        return (process.ExitCode, (await output + await error).Trim());
    }
}
