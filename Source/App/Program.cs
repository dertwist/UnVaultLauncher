using Avalonia;
using UnVault.App.ViewModels;

namespace UnVault.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // A file request has its own short lifetime, even when the launcher is already in the tray.
        if (ProjectRequest(args) is { } request)
        {
            Selector = new ProjectSelectorViewModel(Path.GetFullPath(request.File), request.SwitchVersion);
            if (!Selector.TryOpenFromExplorer())
                BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
            return;
        }
        using var instance = Services.SingleInstance.Claim();
        if (instance is null)
        {
            Services.SingleInstance.ShowRunning();
            return;
        }
        Instance = instance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    internal static ProjectSelectorViewModel? Selector { get; private set; }

    internal static (string File, bool SwitchVersion)? ProjectRequest(string[] args) =>
        (args.Length == 1 || args is ["--switch-version", _])
            && string.Equals(Path.GetExtension(args[^1]), ".uproject", StringComparison.OrdinalIgnoreCase)
            ? (args[^1], args.Length == 2) : null;

    /// <summary>This copy, the running one; App shows the window when the app is started again.</summary>
    internal static Services.SingleInstance? Instance { get; private set; }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
