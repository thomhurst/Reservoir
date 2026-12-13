namespace Reservoir.Tests;

public class ConcurrentTestWorkersTests
{
    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RenterFailureStopsAndJoinsClearerAndOtherRenters(bool cleanupThrows)
    {
        using var started = new Barrier(3);
        var original = new InvalidOperationException("Injected renter failure.");
        int active = 0;
        int exited = 0;

        void RunUntilCanceled(CancellationToken token)
        {
            Interlocked.Increment(ref active);
            try
            {
                started.SignalAndWait(token);
                while (!token.IsCancellationRequested)
                {
                    Thread.Yield();
                }
            }
            finally
            {
                Interlocked.Decrement(ref active);
                Interlocked.Increment(ref exited);
                if (cleanupThrows)
                {
                    throw new ApplicationException("Injected worker cleanup failure.");
                }
            }
        }

        Exception? observed = null;
        try
        {
            await ConcurrentTestWorkers.RunAsync(
            [
                token =>
                {
                    started.SignalAndWait(token);
                    throw original;
                },
                RunUntilCanceled
            ], RunUntilCanceled);
        }
        catch (Exception exception)
        {
            observed = exception;
        }

        await Assert.That(observed).IsSameReferenceAs(original);
        await Assert.That(original.StackTrace).IsNotNull();
        await Assert.That(active).IsEqualTo(0);
        await Assert.That(exited).IsEqualTo(2);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task CleanupTimeoutReportsBothFailuresAndPreservesOriginalStack()
    {
        using var started = new Barrier(2);
        using var release = new ManualResetEventSlim();
        var original = new InvalidOperationException("Injected renter failure before cleanup timeout.");
        Thread? blockedThread = null;
        Exception? observed = null;
        bool joined = false;
        try
        {
            await ConcurrentTestWorkers.RunAsync(
            [
                token =>
                {
                    started.SignalAndWait(token);
                    throw original;
                }
            ], token =>
            {
                blockedThread = Thread.CurrentThread;
                ConcurrentTestWorkers.Checkpoint();
                started.SignalAndWait(token);
                // Deliberately ignore cancellation to exercise the hard cleanup deadline.
                // The test releases and joins this owned thread in finally.
                release.Wait();
            }, cleanupTimeout: TimeSpan.FromMilliseconds(50));
        }
        catch (Exception exception)
        {
            observed = exception;
        }
        finally
        {
            release.Set();
            joined = blockedThread?.Join(TimeSpan.FromSeconds(5)) ?? false;
        }

        await Assert.That(joined).IsTrue();
        await Assert.That(observed).IsTypeOf<AggregateException>();
        var aggregate = (AggregateException)observed!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0]).IsSameReferenceAs(original);
        await Assert.That(original.StackTrace).Contains(nameof(CleanupTimeoutReportsBothFailuresAndPreservesOriginalStack));
        await Assert.That(aggregate.InnerExceptions[1]).IsTypeOf<TimeoutException>();
        string message = aggregate.InnerExceptions[1].Message;
        await Assert.That(message).Contains("cleanup");
        await Assert.That(message).Contains("background: running");
        await Assert.That(message).Contains("foreground[0]: failed");
        await Assert.That(message).Contains("checkpoints=1, last=ConcurrentTestWorkersTests.cs:");
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task DeadlineCancelsAndJoinsBarrierWaiters()
    {
        using var barrier = new Barrier(2);
        int exited = 0;
        Exception? observed = null;
        try
        {
            await ConcurrentTestWorkers.RunAsync(
            [
                token =>
                {
                    try
                    {
                        ConcurrentTestWorkers.Checkpoint();
                        barrier.SignalAndWait(token);
                    }
                    finally
                    {
                        Interlocked.Increment(ref exited);
                    }
                }
            ], timeout: TimeSpan.FromMilliseconds(100));
        }
        catch (TimeoutException exception)
        {
            observed = exception;
        }

        await Assert.That(observed).IsNotNull();
        await Assert.That(observed!.Message).Contains("foreground[0]:");
        await Assert.That(observed.Message).Contains("thread=");

        await Assert.That(exited).IsEqualTo(1);
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task SuccessfulRentersStopAndJoinClearer()
    {
        using var started = new Barrier(2);
        int exited = 0;
        await ConcurrentTestWorkers.RunAsync(
            [token => started.SignalAndWait(token)],
            token =>
            {
                try
                {
                    started.SignalAndWait(token);
                    token.WaitHandle.WaitOne();
                }
                finally
                {
                    Interlocked.Increment(ref exited);
                }
            });

        await Assert.That(exited).IsEqualTo(1);
    }
}
