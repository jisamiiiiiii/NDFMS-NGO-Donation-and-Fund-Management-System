using NDFMS.Services;
using NDFMS.Views;
using System.Windows;

namespace NDFMS;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Ui.ApplyAccessibility();

        DispatcherUnhandledException += (_, args) =>
        {
            var friendly = NDFMS.Infrastructure.ErrorHandler.ToUserMessage(args.Exception, "UI.Dispatcher");
            MessageBox.Show(friendly, "NDFMS Error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            NDFMS.Infrastructure.AppLogger.Error("BackgroundTask", args.Exception, NDFMS.Infrastructure.ErrorCategory.System);
            args.SetObserved();
        };

        try
        {
            SeedService.EnsureSeeded();
            SeedService.EnsureRichDemoData();
            SeedService.EnsureCompleteDemoPortfolio();
            NDFMS.Data.AppDbContext.OnLocalDataChanged = ConnectivityService.NotifyLocalChange;
            _ = Task.Run(async () =>
            {
                try { await ConnectivityService.ProbeAsync(autoSyncPending: true); } catch { }
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Database initialization error:\n{Ui.FriendlyError(ex)}", "NDFMS Startup", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        var login = new LoginWindow();
        MainWindow = login;
        login.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
        base.OnExit(e);
    }
}
