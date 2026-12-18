using System.Diagnostics;
using WinForge.Core;

// Executar em processo isolado para que o testhost e outros testes não alterem a medição.
using var self = Process.GetCurrentProcess();
var path = Path.Combine(Environment.SystemDirectory, "cmd.exe");
int Count()
{
    self.Refresh();
    return self.HandleCount;
}

int AfterCollection()
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    return Count();
}

Console.WriteLine($"WinForge • contagem de handles no .NET {Environment.Version} x64");
int baseline = 0;
for (int batch = 0; batch <= 10; batch++)
{
    for (int n = 0; n < 24; n++)
    {
        var result = await ProcessRunner.RunAsync(path, ["/d", "/c", "exit", "0"], default, TimeSpan.FromSeconds(30));
        if (result.ExitCode != 0) throw new InvalidOperationException($"O comando terminou com código {result.ExitCode}.");
    }
    await Task.Delay(120);
    int count = Count();
    if (batch == 0)
    {
        baseline = AfterCollection();
        Console.WriteLine($"Após 24 execuções de aquecimento e coleta • {baseline}");
    }
    else Console.WriteLine($"{batch * 24,3} execuções acumuladas • {count}");
}
int final = AfterCollection();
Console.WriteLine($"Após a coleta final • {final} • variação de {final - baseline:+0;-0;0}");
Console.WriteLine("A contagem cobre todo o processo, incluindo o runtime. Compare várias execuções.");

