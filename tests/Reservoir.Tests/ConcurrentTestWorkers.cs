using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using TUnit.Core.Interfaces;

namespace Reservoir.Tests;

// Each test launches dedicated threads. Limit overlapping runs without reducing
// contention within a test or extending its deadlines (#281).
public sealed class ConcurrentWorkerLimit : IParallelLimit
{
    public int Limit => 4;
}

// Every worker must observe cancellation in loops and synchronization waits.
internal static class ConcurrentTestWorkers
{
    // LongRunning workers are synchronous. Each writes only its own progress.
    [ThreadStatic]
    private static WorkerProgress? s_current;

    internal static void Checkpoint([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        WorkerProgress progress = s_current!;
        progress.File = file;
        progress.Line = line;
        progress.Checkpoints++;
    }

    private sealed class WorkerProgress(string role)
    {
        internal volatile string State = "not started";
        internal int ThreadId;
        internal volatile string File = "";
        internal volatile int Line;
        internal volatile int Checkpoints;

        public override string ToString()
        {
            return $"{role}: {State}, thread={ThreadId}, checkpoints={Checkpoints}, last={Path.GetFileName(File)}:{Line}";
        }
    }

    internal static async Task RunAsync(
        IEnumerable<Action<CancellationToken>> workers,
        Action<CancellationToken>? background = null,
        TimeSpan? timeout = null,
        TimeSpan? cleanupTimeout = null)
    {
        TimeSpan deadline = timeout ?? TimeSpan.FromSeconds(30);
        TimeSpan cleanupDeadline = cleanupTimeout ?? TimeSpan.FromSeconds(10);
        using var stop = new CancellationTokenSource(deadline);
        ExceptionDispatchInfo? failure = null;
        Exception? cleanupFailure = null;
        var tasks = new List<Task>();
        var progress = new List<WorkerProgress>();

        TimeoutException Timeout(string phase, TimeSpan limit, TimeoutException? inner = null)
        {
            return new TimeoutException($"Concurrency workers exceeded the {phase} deadline ({limit}). " +
                string.Join(" | ", progress), inner);
        }

        void RecordFailure(Exception exception)
        {
            Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(exception), null);
        }

        Task Start(Action<CancellationToken> worker, string role)
        {
            var status = new WorkerProgress(role);
            progress.Add(status);
            Task task = Task.Factory.StartNew(() =>
            {
                try
                {
                    s_current = status;
                    status.ThreadId = Environment.CurrentManagedThreadId;
                    status.State = "running";
                    worker(stop.Token);
                    status.State = "returned";
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    status.State = "canceled";
                }
                catch (Exception exception)
                {
                    status.State = "failed";
                    RecordFailure(exception);
                    stop.Cancel();
                }
                finally
                {
                    s_current = null;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            tasks.Add(task);
            return task;
        }

        try
        {
            if (background is not null)
            {
                _ = Start(background, "background");
            }

            Task[] foreground = workers.Select((worker, index) => Start(worker, $"foreground[{index}]")).ToArray();
            // The source cancels cooperative loops and barriers, including during startup.
            // WaitAsync also bounds observation of a worker that never checks cancellation.
            try
            {
                await Task.WhenAll(foreground).WaitAsync(deadline);
            }
            catch (TimeoutException exception)
            {
                throw Timeout("test", deadline, exception);
            }

            if (stop.IsCancellationRequested && failure is null)
            {
                throw Timeout("test", deadline);
            }
        }
        catch (Exception exception)
        {
            RecordFailure(exception);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await Task.WhenAll(tasks).WaitAsync(cleanupDeadline);
            }
            catch (TimeoutException exception)
            {
                cleanupFailure = Timeout("cleanup", cleanupDeadline, exception);
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
            }
        }

        if (cleanupFailure is not null)
        {
            ExceptionDispatchInfo? primary = Volatile.Read(ref failure);
            if (primary is not null)
            {
                throw new AggregateException(
                    "Concurrency workers failed and did not complete cleanup.",
                    primary.SourceException, cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }

        failure?.Throw();
    }
}
