using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UnVault.Core.Util;

namespace UnVault.Core.Projects;

/// <summary>An Unreal project on disk.</summary>
public sealed record UnrealProject(string Name, string ProjectFile, string EngineAssociation, DateTime? LastOpened)
{
    public string Directory => Path.GetDirectoryName(ProjectFile)!;

    /// <summary>The editor's own picture of the project, Saved\AutoScreenshot.png; there may be none.</summary>
    public string ScreenshotFile => Path.Combine(Directory, "Saved", "AutoScreenshot.png");

    /// <summary>"5.7" → "UE_5.7". Null for source builds, which associate by GUID.</summary>
    public string? EngineAppName => Version.TryParse(EngineAssociation, out _) ? "UE_" + EngineAssociation : null;
}

/// <summary>
/// Finds the user's projects without asking: the editor's "recently opened" list for every engine version,
/// plus the project folders (see <see cref="AppSettings.ResolveProjectFolders()"/>).
/// </summary>
public static partial class ProjectLocator
{
    public static string EditorConfigRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnrealEngine");

    public static IReadOnlyList<UnrealProject> FindProjects(IEnumerable<string> projectFolders) =>
        FindProjects(EditorConfigRoot, projectFolders);

    public static IReadOnlyList<UnrealProject> FindProjects(string editorConfigRoot, IEnumerable<string> projectFolders)
    {
        var lastOpened = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);

        // %LOCALAPPDATA%\UnrealEngine\{version}\Saved\Config\WindowsEditor\EditorSettings.ini
        if (System.IO.Directory.Exists(editorConfigRoot))
        {
            foreach (string versionFolder in System.IO.Directory.EnumerateDirectories(editorConfigRoot))
            {
                string ini = Path.Combine(versionFolder, "Saved", "Config", "WindowsEditor", "EditorSettings.ini");
                if (!File.Exists(ini))
                    continue;
                foreach (Match match in RecentProjectRegex().Matches(File.ReadAllText(ini)))
                {
                    string file = Path.GetFullPath(match.Groups["path"].Value.Replace('/', Path.DirectorySeparatorChar));
                    DateTime? opened = DateTime.TryParseExact(match.Groups["time"].Value, "yyyy.MM.dd-HH.mm.ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;
                    if (!lastOpened.TryGetValue(file, out var known) || known < opened)
                        lastOpened[file] = opened;
                }
            }
        }

        // Each subfolder of a project folder that holds a .uproject.
        foreach (string folder in projectFolders.Where(System.IO.Directory.Exists))
        {
            foreach (string sub in SafeEnumerate(() => System.IO.Directory.EnumerateDirectories(folder)))
            {
                foreach (string file in SafeEnumerate(() => System.IO.Directory.EnumerateFiles(sub, "*.uproject")))
                    lastOpened.TryAdd(Path.GetFullPath(file), null);
            }
        }

        return lastOpened
            .Select(kv => Read(kv.Key, kv.Value))
            .OfType<UnrealProject>()
            .OrderByDescending(p => p.LastOpened ?? DateTime.MinValue)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Reads a .uproject's engine association. Null if the file is gone or unreadable.</summary>
    public static UnrealProject? Read(string projectFile, DateTime? lastOpened = null)
    {
        if (!File.Exists(projectFile))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(projectFile),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            string association = doc.RootElement.TryGetProperty("EngineAssociation", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
            return new UnrealProject(Path.GetFileNameWithoutExtension(projectFile), projectFile, association, lastOpened);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Change only the top-level association, keeping comments, formatting and plugin data intact.</summary>
    public static void SwitchEngine(UnrealProject project, string association)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(association);
        if (!string.Equals(Path.GetExtension(project.ProjectFile), ".uproject", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .uproject file.");

        byte[] file = File.ReadAllBytes(project.ProjectFile);
        int bom = file.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var reader = new Utf8JsonReader(file.AsSpan(bom), new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Expected a project object.");

        int start = bom + (int)reader.BytesConsumed, end = start;
        string? previous = null;
        bool hasFields = false;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName)
                continue;
            hasFields = true;
            if (!reader.ValueTextEquals("EngineAssociation"u8))
                continue;
            if (previous is not null || !reader.Read() || reader.TokenType != JsonTokenType.String)
                throw new JsonException("Invalid or duplicate EngineAssociation.");
            previous = reader.GetString();
            start = bom + (int)reader.TokenStartIndex;
            end = bom + (int)reader.BytesConsumed;
        }
        if ((previous ?? "") != project.EngineAssociation)
            throw new IOException("The engine association changed. Reopen the selector and try again.");
        if (previous == association)
            return;

        string value = JsonSerializer.Serialize(association);
        if (previous is null)
            value = $"\"EngineAssociation\": {value}" + (hasFields ? "," : "");
        AtomicFile.WriteAllBytes(project.ProjectFile, [.. file.AsSpan(0, start), .. Encoding.UTF8.GetBytes(value), .. file.AsSpan(end)]);
    }

    /// <summary>
    /// All a project's folder holds, as Explorer counts a folder's size: each file's length, hidden ones too. Only the
    /// folders' listings are read, not the files, but a big project has many, so it's counted in the background. A junction
    /// (a shared cache linked in) isn't followed: what's behind it isn't the project's. Folders it may not read are left out.
    /// </summary>
    public static long SizeOf(string projectDirectory, CancellationToken cancellationToken = default)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        long size = 0;
        foreach (var file in new DirectoryInfo(projectDirectory).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            size += file.Length;
        }
        return size;
    }

    private static IEnumerable<string> SafeEnumerate(Func<IEnumerable<string>> enumerate)
    {
        try
        {
            return enumerate().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // RecentlyOpenedProjectFiles=(ProjectName="D:/Dev/UE5/Foo/Foo.uproject",LastOpenTime=2026.09.27-23.18.27)
    [GeneratedRegex("""RecentlyOpenedProjectFiles=\(ProjectName="(?<path>[^"]+)",LastOpenTime=(?<time>[0-9.\-]+)\)""")]
    private static partial Regex RecentProjectRegex();
}
