using System.Diagnostics;
using WinForge.Core;

if (args is not ([] or ["--quick"] or ["--ramp"]))
{
    Console.Error.WriteLine("Uso: WinForge.HandleCheck [--quick | --ramp]");
    return 2;
}
bool quick = args is ["--quick"];
bool ramp = args is ["--ramp"];
int batches = quick ? 2 : 10;
int batchSize = quick ? 8 : 24;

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
async Task ExecuteBlock(int size)
{
    for (int n = 0; n < size; n++)
    {
        var result = await ProcessRunner.RunAsync(path, ["/d", "/c", "exit", "0"], default, TimeSpan.FromSeconds(30));
        if (result.ExitCode != 0) throw new InvalidOperationException($"O comando terminou com código {result.ExitCode}.");
    }
    await Task.Delay(120);
}

int baseline = 0;
if (ramp)
{
    await ExecuteBlock(50);
    baseline = AfterCollection();
    Console.WriteLine($"Aquecimento • 50 comandos • {baseline} handles após GC");
    int previous = baseline, total = 0;
    foreach (int size in new[] { 50, 200, 500 })
    {
        await ExecuteBlock(size);
        total += size;
        int before = Count(), after = AfterCollection();
        Console.WriteLine($"Bloco {size,3} • acumulado {total,3} • antes do GC {before} • após GC {after} • " +
            $"delta do bloco {after - previous:+0;-0;0} • delta total {after - baseline:+0;-0;0}");
        previous = after;
    }
    Console.WriteLine("A contagem inclui o runtime. Repita em processos independentes para investigar uma tendência.");
    return 0;
}
for (int batch = 0; batch <= batches; batch++)
{
    await ExecuteBlock(batchSize);
    int count = Count();
    if (batch == 0)
    {
        baseline = AfterCollection();
        Console.WriteLine($"Após {batchSize} execuções de aquecimento e coleta • {baseline}");
    }
    else Console.WriteLine($"{batch * batchSize,3} execuções acumuladas • {count}");
}
int final = AfterCollection();
Console.WriteLine($"Após a coleta final • {final} • variação de {final - baseline:+0;-0;0}");
Console.WriteLine("A contagem cobre todo o processo, incluindo o runtime. Compare várias execuções.");
return 0;

