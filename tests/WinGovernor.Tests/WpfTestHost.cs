using System.Windows;
using System.Windows.Threading;

namespace WinGovernor.Tests;

[CollectionDefinition("WPF")]
public sealed class WpfTestCollection
{
}

internal static class WpfTestHost
{
    private static readonly object InitLock = new();
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static Dispatcher? _dispatcher;

    private static Dispatcher EnsureDispatcher()
    {
        lock (InitLock)
        {
            if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                return _dispatcher;

            var ready = new ManualResetEventSlim(false);
            Exception? initError = null;

            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                        app.InitializeComponent();
                    }

                    _dispatcher = Dispatcher.CurrentDispatcher;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
                }
                catch (Exception ex)
                {
                    initError = ex;
                }
                finally
                {
                    ready.Set();
                }

                if (initError == null)
                    Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "WinGovernor.WpfTestHost",
            };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            if (!ready.Wait(DefaultTimeout))
                throw new TimeoutException("Timed out initializing the WPF test STA dispatcher.");

            if (initError != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(initError).Throw();

            return _dispatcher!;
        }
    }

    internal static void Run(Action action)
    {
        Dispatcher dispatcher = EnsureDispatcher();
        Exception? failure = null;
        var done = new ManualResetEventSlim(false);

        dispatcher.BeginInvoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(DefaultTimeout))
            throw new TimeoutException($"WPF test action timed out after {DefaultTimeout.TotalSeconds:F0} s.");

        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal static void RunAsync(Func<Task> action)
    {
        Dispatcher dispatcher = EnsureDispatcher();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!tcs.Task.Wait(DefaultTimeout))
            throw new TimeoutException($"Async WPF test action timed out after {DefaultTimeout.TotalSeconds:F0} s.");

        tcs.Task.GetAwaiter().GetResult();
    }
}
