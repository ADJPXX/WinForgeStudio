using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.Core;

/// <summary>O chamador deve preservar os arquivos de trabalho até a recuperação da sessão.</summary>
public sealed class ProcessCleanupException(string message, Exception inner) : IOException(message, inner);

/// <summary>Um job anônimo por comando. Seu único handle fica no pai e nunca é herdado.</summary>
internal sealed class Win32JobObject : SafeHandleZeroOrMinusOneIsInvalid
{
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectBasicAccountingInformation = 1;
    private const uint CreateNoWindow = 0x08000000, CreateSuspended = 4, ExtendedStartupInfoPresent = 0x80000;
    private const uint StartfUseStdHandles = 0x100;
    private const nuint ProcThreadAttributeHandleList = 0x20002, ProcThreadAttributeJobList = 0x2000D;
    private const uint ErrorCancelled = 1223;

    private Win32JobObject() : base(true) { }
    protected override bool ReleaseHandle() => CloseHandle(handle);

    internal static Win32JobObject Create()
    {
        var job = CreateJobObjectW(0, 0);
        try
        {
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = JobObjectLimitKillOnJobClose } };
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return job;
        }
        catch { job.Dispose(); throw; }
    }

    // O atributo JOB_LIST associa o job no próprio CreateProcessW. O filho não ganha
    // uma janela para criar descendentes fora do job, mesmo se o pai morrer na criação.
    internal Process Start(string path, StringBuilder commandLine, string directory,
        SafePipeHandle input, SafePipeHandle output, SafePipeHandle error)
    {
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
        if (bytes == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        // Os dois vetores de handles precisam sobreviver até DeleteProcThreadAttributeList.
        int size = checked((int)bytes);
        nint attributes = Marshal.AllocHGlobal(checked(size + 4 * IntPtr.Size));
        bool initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(attributes, 2, 0, ref bytes);
            if (!initialized) throw new Win32Exception(Marshal.GetLastWin32Error());
            var info = new StartupInfoEx
            {
                Size = Marshal.SizeOf<StartupInfoEx>(),
                Flags = StartfUseStdHandles,
                Input = input.DangerousGetHandle(),
                Output = output.DangerousGetHandle(),
                Error = error.DangerousGetHandle(),
                Attributes = attributes
            };
            nint handles = attributes + size;
            Marshal.Copy(new[] { info.Input, info.Output, info.Error, DangerousGetHandle() }, 0, handles, 4);
            if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeHandleList, handles, (nuint)(IntPtr.Size * 3), 0, 0)
                || !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeJobList, handles + IntPtr.Size * 3, (nuint)IntPtr.Size, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!CreateProcessW(path, commandLine, 0, 0, true,
                    CreateNoWindow | ExtendedStartupInfoPresent | CreateSuspended, 0, directory, ref info, out var pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            using var original = new SafeProcessHandle(pi.Process, ownsHandle: true);
            using var thread = new SafeWaitHandle(pi.Thread, ownsHandle: true);
            Process? process = null;
            try
            {
                // O handle gerenciado fica aberto antes de retomar até comandos muito rápidos.
                process = Process.GetProcessById(pi.ProcessId);
                _ = process.SafeHandle;
                if (ResumeThread(thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
                return process;
            }
            catch (Exception startError)
            {
                process?.Dispose();
                if (!TerminateJobObject(this, ErrorCancelled) || WaitForSingleObject(original, 10000) != 0)
                    throw new ProcessCleanupException("Não foi possível confirmar o fim do processo suspenso.", startError);
                throw;
            }
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            GC.KeepAlive(input);
            GC.KeepAlive(output);
            GC.KeepAlive(error);
            GC.KeepAlive(this);
        }
    }

    private uint ActiveCount()
    {
        if (!QueryInformationJobObject(this, JobObjectBasicAccountingInformation, out var counts,
                Marshal.SizeOf<BasicAccounting>(), 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return counts.ActiveProcesses;
    }

    private sealed class ProcessSignal : WaitHandle
    {
        public ProcessSignal(SafeProcessHandle process)
        {
            // Unregister(null) pode retornar antes da liberação da espera pelo pool.
            // Um handle emprestado de Process poderia ser fechado e reutilizado nesse intervalo.
            const uint synchronize = 0x00100000;
            nint current = GetCurrentProcess();
            if (!DuplicateHandle(current, process, current, out var signal, synchronize, false, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            SafeWaitHandle = signal;
        }
    }

    // Aguardar o sinal do kernel sem criar uma thread por processo. O registro usa
    // um handle independente do objeto Process e sem permissão de herança.
    internal static async Task WaitForSignalAsync(Process process, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var signal = new ProcessSignal(process.SafeHandle);
        if (signal.WaitOne(0)) return;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(signal, static (state, _) =>
            ((TaskCompletionSource)state!).TrySetResult(), exited, Timeout.Infinite, executeOnlyOnce: true);
        try { await exited.Task.WaitAsync(token).ConfigureAwait(false); }
        finally { wait.Unregister(null); }
    }

    internal async Task FinishAsync(Process? process = null)
    {
        try
        {
            // WaitForExitAsync só comprova a saída do processo raiz. Um neto pode manter
            // os pipes ou arquivos da imagem abertos mesmo após uma saída normal do pai.
            // Na saída de uma montagem, dê tempo para o auxiliar do DISM encerrar
            // depois da desmontagem. O processo raiz já foi aguardado pelo executor.
            if (process == null)
                for (int i = 0; i < 10 && ActiveCount() != 0; i++)
                    await Task.Delay(50).ConfigureAwait(false);
            if (ActiveCount() != 0 && !TerminateJobObject(this, ErrorCancelled))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (process != null)
            {
                await WaitForSignalAsync(process, deadline.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            }
            while (ActiveCount() != 0) await Task.Delay(20, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Dispose(); // KILL_ON_JOB_CLOSE também cobre falhas da API de supervisão.
            throw new ProcessCleanupException("O encerramento da árvore de processos não foi confirmado.", error);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public nint ReservedData, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern Win32JobObject CreateJobObjectW(nint security, nint name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(Win32JobObject job, int kind, ref ExtendedLimits limits, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(Win32JobObject job, int kind, out BasicAccounting counts, int size, nint returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(Win32JobObject job, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint list, uint count, uint flags, ref nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint length,
        nint previous, nint returned);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string path, StringBuilder commandLine, nint processSecurity, nint threadSecurity,
        bool inheritHandles, uint creationFlags, nint environment, string directory, ref StartupInfoEx info, out ProcessInformation pi);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeWaitHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(nint source, SafeProcessHandle handle, nint target,
        out SafeWaitHandle copy, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint value);
}
