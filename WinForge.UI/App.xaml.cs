using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using WinForge.Core;

namespace WinForge.UI;

public partial class App : Application
{
    private ServiceProvider? services;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            MediaEngine.RequireAdmin();
            services = new ServiceCollection()
                .AddSingleton(_ => ConsoleModel.StartSession())
                .AddSingleton<IProgress<MediaProgress>>(s => s.GetRequiredService<ConsoleModel>())
                .AddSingleton<IStudioSession, StudioSession>()
                .AddSingleton<IRecoveryPreferences, RecoveryPreferences>()
                .AddSingleton<Dialogs>()
                .AddSingleton<StudioViewModel>()
                .AddSingleton<MainWindow>().BuildServiceProvider();
            MainWindow = services.GetRequiredService<MainWindow>();
            MainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.GetBaseException().Message, "WinForge Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    protected override void OnExit(ExitEventArgs e)
    {
        // A janela já aguardou CloseAsync no fluxo normal. Uma saída solicitada pelo
        // sistema pode pular esse fluxo, por isso o Core não depende do Dispatcher.
        try
        {
            if (services != null)
            {
                if (MainWindow?.DataContext is StudioViewModel model) model.RequestStop();
                services.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception error) { System.Diagnostics.Trace.TraceError(error.ToString()); }
        finally { base.OnExit(e); }
    }
}
