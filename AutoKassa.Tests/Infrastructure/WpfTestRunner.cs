using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace AutoKassa.Tests.Infrastructure;

public static class WpfTestRunner
{
    private static readonly object Sync = new();
    private static Dispatcher? _dispatcher;

    public static void Run(Func<Task> test)
    {
        lock (Sync)
        {
            var dispatcher = GetDispatcher();
            ExceptionDispatchInfo? failure = null;
            using var completed = new ManualResetEventSlim();
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    completed.Set();
                }
            }));
            if (!completed.Wait(TimeSpan.FromSeconds(20)))
                throw new TimeoutException("WPF-тест не завершился за 20 секунд");
            failure?.Throw();
        }
    }

    private static Dispatcher GetDispatcher()
    {
        if (_dispatcher != null) return _dispatcher;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
            ready.Set();
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        ready.Wait();
        return _dispatcher!;
    }
}
