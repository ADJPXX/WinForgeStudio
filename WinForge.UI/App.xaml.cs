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
    // OnExit é síncrono e o Dispatcher pode já ter parado. Iniciar também a primeira
    // chamada de DisposeAsync fora dele evita capturá-lo dentro de qualquer serviço.
    // Somente serviços independentes da UI são descartáveis no contêiner.
    internal static void DisposeOnExit(IAsyncDisposable provider) =>
        Task.Run(async () => await provider.DisposeAsync().ConfigureAwait(false)).GetAwaiter().GetResult();

    protected override void OnExit(ExitEventArgs e)
    {
        // A janela já aguardou CloseAsync no fluxo normal. Uma saída solicitada pelo
        // sistema pode pular esse fluxo, por isso o Core não depende do Dispatcher.
        var provider = Interlocked.Exchange(ref services, null);
        var model = MainWindow?.DataContext as StudioViewModel;
        try
        {
            if (provider != null)
            {
                try { model?.RequestStop(); }
                catch (Exception error)
                {
                    model?.Log.RecordError(error);
                    System.Diagnostics.Trace.TraceError("Falha ao solicitar cancelamento na saída. {0} • 0x{1:X8}",
                        error.GetType().Name, error.HResult);
                }
                finally { DisposeOnExit(provider); }
            }
        }
        catch (Exception error)
        {
            // O próprio log pode estar encerrado. Não registrar mensagens livres com credenciais.
            System.Diagnostics.Trace.TraceError("Falha ao liberar serviços do WinForge. {0} • 0x{1:X8} • {2}",
                error.GetType().Name, error.HResult, error.StackTrace);
            e.ApplicationExitCode = 1;
        }
        finally { base.OnExit(e); }
    }
}
