using System.Runtime.CompilerServices;

namespace ThIDE.Tests;

internal static class TestThreadPool
{
    // Several tests here hold a pool thread while they wait (the document lifecycle model, held builds and
    // activations). The pool starts with one thread per core and adds barely one or two a second beyond
    // that: on a three-core runner a few such tests side by side left every other test, and the sockets and
    // timers it waits for, without a thread for many seconds. Threads up to this number start at once.
    private const int Threads = 64;

    [ModuleInitializer]
    internal static void Initialize()
    {
        ThreadPool.GetMinThreads(out int workers, out int ports);
        ThreadPool.SetMinThreads(Math.Max(workers, Threads), ports);
    }
}
