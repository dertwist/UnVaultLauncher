using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UnVault.Core.Install;
using UnVault.Core.Projects;

namespace UnVault.App.ViewModels;

public sealed record ProjectEngine(string Association, string Directory, string Label);

public partial class ProjectSelectorViewModel(string file, bool switchVersion) : ViewModelBase
{
    internal UnrealProject? Project { get; private set; }
    internal Action Close { get; set; } = () => { };
    internal Action<ProcessStartInfo> StartProcess { get; init; } = start => Process.Start(start)?.Dispose();

    public string FilePath => file;
    public string FileName => Path.GetFileName(file);
    public string Title => switchVersion ? Strings.SwitchEngineVersion : Strings.OpenProjectOnce;
    public string ConfirmText => switchVersion ? Strings.SwitchVersion : Strings.OpenOnce;
    public string Hint => switchVersion ? Strings.SwitchVersionHint : Strings.OpenOnceHint;
    public string Current { get; private set; } = "";
    public IReadOnlyList<ProjectEngine> Engines { get; private set; } = [];
    public bool HasEngines => Engines.Count > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial ProjectEngine? Selected { get; set; }

    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>Explorer can start the right editor without starting the launcher or contacting Epic.</summary>
    internal bool TryOpenFromExplorer()
    {
        try
        {
            return Prepare(EngineLibrary.ScanLocal(), CustomEngines.Registered());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or System.Security.SecurityException)
        {
            Error = Localized.Format(Strings.CouldNotOpenProject, file, ex.Message);
            return false;
        }
    }

    internal bool Prepare(IReadOnlyList<LocalEngine> local, IReadOnlyDictionary<string, CustomEngine> custom)
    {
        Project = ProjectLocator.Read(file);
        if (Project is null)
        {
            Error = Strings.CannotReadProject;
            return false;
        }

        string? current = EngineFor(Project, local, custom);
        if (!switchVersion && current is not null && MainViewModel.EditorIn(current) is { } editor)
        {
            Error = OpenEditor(Project, editor, StartProcess);
            if (Error is null)
                return true;
        }

        Current = Project.EngineAssociation.Length == 0 ? Strings.ProjectNoEngine
            : Localized.Format(Strings.CurrentEngine, Project.EngineAssociation);
        Engines = [.. local.Where(e => e.Exists && EngineLibrary.IsEngineApp(e.AppName) && Version.TryParse(e.AppName.AsSpan(3), out _))
            .Select(e => new ProjectEngine(e.AppName[3..], e.Directory, Localized.Format(Strings.ProjectEngine, e.AppName[3..])))
            .Concat(custom.Values.Select(e => new ProjectEngine(e.ID, e.Directory, e.Version is null
                ? Strings.ProjectSourceBuild : Localized.Format(Strings.ProjectSourceBuildVersion, e.Version))))
            .Where(e => MainViewModel.EditorIn(e.Directory) is not null)
            .DistinctBy(e => e.Association, StringComparer.OrdinalIgnoreCase)];
        Selected = Engines.FirstOrDefault(e => e.Directory == current);
        if (!HasEngines)
            Error = Strings.NoProjectEditors;
        return false;
    }

    internal static string? EngineFor(UnrealProject project, IReadOnlyList<LocalEngine> local, IReadOnlyDictionary<string, CustomEngine> custom) =>
        project.EngineAppName is { } app
            ? local.FirstOrDefault(e => e.Exists && string.Equals(e.AppName, app, StringComparison.OrdinalIgnoreCase))?.Directory
            : CustomEngines.Find(custom, project.EngineAssociation)?.Directory;

    private bool CanConfirm => Selected is not null && (!switchVersion || Selected.Association != Project?.EngineAssociation);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!CanConfirm || Selected is not { } engine || Project is null)
            return;
        if (MainViewModel.EditorIn(engine.Directory) is not { } editor)
        {
            Error = Localized.Format(Strings.NoEditorFound, engine.Directory);
            return;
        }
        if (switchVersion)
        {
            try
            {
                ProjectLocator.SwitchEngine(Project, engine.Association);
                Project = Project with { EngineAssociation = engine.Association };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                Error = Localized.Format(Strings.SwitchVersionFailed, ex.Message);
                return;
            }
        }
        else if (OpenEditor(Project, editor, StartProcess) is { } error)
        {
            Error = error;
            return;
        }
        Close();
    }

    [RelayCommand]
    private void Cancel() => Close();

    private static string? OpenEditor(UnrealProject project, string editor, Action<ProcessStartInfo> startProcess)
    {
        var start = new ProcessStartInfo(editor) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(editor) };
        start.ArgumentList.Add(project.ProjectFile);
        try
        {
            startProcess(start);
            return null;
        }
        catch (Win32Exception ex)
        {
            return Localized.Format(Strings.CouldNotOpenProject, project.Name, ex.Message);
        }
    }
}
