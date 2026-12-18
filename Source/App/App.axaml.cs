using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using UnVault.App.Services;
using UnVault.App.ViewModels;
using UnVault.App.Views;
using UnVault.Core.Epic;

namespace UnVault.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        DropDownFocus.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime shell && Program.Selector is { } selector)
        {
            var picker = new Window
            {
                Title = "UnVault Launcher",
                Content = new ProjectSelectorView { DataContext = selector },
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            DarkTitleBar.Apply(picker);
            selector.Close = picker.Close;
            shell.MainWindow = picker;
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainViewModel(new AppServices());
            var window = new MainWindow { DataContext = viewModel };
            WindowPlacement.Load()?.ApplyTo(window); // as it was when last closed
            WindowPlacement.Remember(window);
            viewModel.Interaction = window;
            desktop.MainWindow = window;
            SystemTray.Add(this, desktop, window, viewModel);
            Program.Instance?.WhenStartedAgain(() => Dispatcher.UIThread.Post(window.ShowAgain));
            HandleUnexpectedErrors(viewModel);
            desktop.Exit += (_, _) => viewModel.RecordUnfinished();
            _ = Task.Run(SignInBrowser.ClearPendingAsync); // a sign-out that couldn't delete the sign-in browser's data
            _ = viewModel.StartAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// A bug on the UI thread shouldn't take down the launcher (possibly mid-download): log it, tell the user, carry on.
    /// Downloads are resumable, so even an interrupted one loses nothing.
    /// </summary>
    private static void HandleUnexpectedErrors(MainViewModel viewModel)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            CrashLog.Write("UI thread", e.Exception);
            viewModel.Notice = Localized.Format(Strings.SomethingWentWrong, e.Exception.Message, CrashLog.FilePath);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("Background task", e.Exception);
            e.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
                CrashLog.Write("Fatal", exception);
        };
    }
}
