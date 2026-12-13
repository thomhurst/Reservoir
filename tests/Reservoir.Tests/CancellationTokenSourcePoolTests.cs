using System.Collections.Concurrent;
using Microsoft.Win32.SafeHandles;

namespace Reservoir.Tests;

public class CancellationTokenSourcePoolTests
{
    [Test]
    public async Task UnfiredSourceIsResetAndReused()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource expected = pool.Rent();
        expected.CancelAfter(TimeSpan.FromMilliseconds(250));

        expected.Dispose();
        CancellationTokenSource actual = pool.Rent();
        await Task.Delay(TimeSpan.FromMilliseconds(750));

        await Assert.That(actual).IsSameReferenceAs(expected);
        await Assert.That(actual.IsCancellationRequested).IsFalse();

        actual.Dispose();
    }

    [Test]
    public async Task CanceledSourceIsDiscarded()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource canceled = pool.Rent();
        SafeWaitHandle handle = canceled.Token.WaitHandle.SafeWaitHandle;

        using (canceled)
        {
            canceled.Cancel();
            await Assert.That(handle.IsClosed).IsFalse();
        }

        await Assert.That(handle.IsClosed).IsTrue();

        using CancellationTokenSource replacement = pool.Rent();
        await Assert.That(replacement).IsNotSameReferenceAs(canceled);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
        await Assert.That(() => canceled.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task TimerFiredSourceIsDiscarded()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource fired = pool.Rent();
        fired.CancelAfter(TimeSpan.Zero);
        await WaitForCancellation(fired.Token);

        fired.Dispose();
        CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(fired);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        replacement.Dispose();
    }

    [Test]
    public async Task LinkedTimeoutDiscardsRentalAndLeavesUpstreamActive()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);

        linked.CancelAfter(TimeSpan.Zero);
        await WaitForCancellation(linked.Token);

        await Assert.That(linked.IsCancellationRequested).IsTrue();
        await Assert.That(upstream.IsCancellationRequested).IsFalse();

        linked.Dispose();
        await Assert.That(() => linked.Cancel()).Throws<ObjectDisposedException>();

        using CancellationTokenSource replacement = pool.Rent();
        await Assert.That(replacement).IsNotSameReferenceAs(linked);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        upstream.Cancel();

        await Assert.That(upstream.IsCancellationRequested).IsTrue();
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UpstreamCancellationCancelsLinkedRental()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource source = pool.RentLinked(upstream.Token);

        upstream.Cancel();

        await Assert.That(source.IsCancellationRequested).IsTrue();
        source.Dispose();
    }

    [Test]
    public async Task RootCancellationCancelsAndDiscardsBothChainedRentals()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 2);
        using var root = new CancellationTokenSource();
        CancellationTokenSource parent = pool.RentLinked(root.Token);
        CancellationTokenSource child = pool.RentLinked(parent.Token);

        using (parent)
        using (child)
        {
            await Assert.That(child).IsNotSameReferenceAs(parent);
            await Assert.That(parent.IsCancellationRequested).IsFalse();
            await Assert.That(child.IsCancellationRequested).IsFalse();

            int childCallbacks = 0;
            using CancellationTokenRegistration registration = child.Token.Register(() => childCallbacks++);

            root.Cancel();

            await Assert.That(parent.IsCancellationRequested).IsTrue();
            await Assert.That(child.IsCancellationRequested).IsTrue();
            await Assert.That(childCallbacks).IsEqualTo(1);
        }

        using CancellationTokenSource first = pool.Rent();
        using CancellationTokenSource second = pool.Rent();

        await Assert.That(first).IsNotSameReferenceAs(parent);
        await Assert.That(first).IsNotSameReferenceAs(child);
        await Assert.That(second).IsNotSameReferenceAs(parent);
        await Assert.That(second).IsNotSameReferenceAs(child);
    }

    [Test]
    public async Task CancelingIntermediateRentalCancelsOnlyItsBranch()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 3);
        using var root = new CancellationTokenSource();
        CancellationTokenSource parent = pool.RentLinked(root.Token);
        using CancellationTokenSource sibling = pool.RentLinked(root.Token);

        int siblingCallbacks = 0;
        using CancellationTokenRegistration siblingRegistration = sibling.Token.Register(() => siblingCallbacks++);

        using (parent)
        {
            using CancellationTokenSource child = pool.RentLinked(parent.Token);
            int childCallbacks = 0;
            using CancellationTokenRegistration childRegistration = child.Token.Register(() => childCallbacks++);

            await Assert.That(parent.IsCancellationRequested).IsFalse();
            await Assert.That(child.IsCancellationRequested).IsFalse();

            parent.Cancel();

            await Assert.That(parent.IsCancellationRequested).IsTrue();
            await Assert.That(child.IsCancellationRequested).IsTrue();
            await Assert.That(childCallbacks).IsEqualTo(1);
            await Assert.That(root.IsCancellationRequested).IsFalse();
            await Assert.That(sibling.IsCancellationRequested).IsFalse();
            await Assert.That(siblingCallbacks).IsEqualTo(0);
        }

        root.Cancel();

        await Assert.That(sibling.IsCancellationRequested).IsTrue();
        await Assert.That(siblingCallbacks).IsEqualTo(1);
    }

    [Test]
    public async Task RootCancellationSkipsChildReusedWithoutLinkWhileParentIsActive()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 2);
        using var root = new CancellationTokenSource();
        using CancellationTokenSource parent = pool.RentLinked(root.Token);
        CancellationTokenSource child = pool.RentLinked(parent.Token);

        child.Dispose();
        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsSameReferenceAs(child);
        await Assert.That(parent.IsCancellationRequested).IsFalse();

        root.Cancel();

        await Assert.That(parent.IsCancellationRequested).IsTrue();
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ReturningOneLinkedSourceKeepsTheOtherSubscribedToSharedUpstream(bool returnFirst)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource first = pool.RentLinked(upstream.Token);
        CancellationTokenSource second = pool.RentLinked(upstream.Token);

        await Assert.That(second).IsNotSameReferenceAs(first);

        CancellationTokenSource returned = returnFirst ? first : second;
        using CancellationTokenSource remaining = returnFirst ? second : first;
        returned.Dispose();
        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsSameReferenceAs(returned);

        int remainingCallbacks = 0;
        int replacementCallbacks = 0;
        using CancellationTokenRegistration remainingRegistration = remaining.Token.Register(() => remainingCallbacks++);
        using CancellationTokenRegistration replacementRegistration = replacement.Token.Register(() => replacementCallbacks++);

        await Assert.That(remaining.IsCancellationRequested).IsFalse();
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        upstream.Cancel();

        await Assert.That(remaining.IsCancellationRequested).IsTrue();
        await Assert.That(remainingCallbacks).IsEqualTo(1);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
        await Assert.That(replacementCallbacks).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task CancelingOneLinkedSourceKeepsTheOtherSubscribedToSharedUpstream(bool cancelFirst)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource first = pool.RentLinked(upstream.Token);
        CancellationTokenSource second = pool.RentLinked(upstream.Token);
        CancellationTokenSource selected = cancelFirst ? first : second;
        using CancellationTokenSource sibling = cancelFirst ? second : first;

        int selectedCalls = 0;
        int siblingCalls = 0;
        using CancellationTokenRegistration siblingRegistration = sibling.Token.Register(() => siblingCalls++);

        using (selected)
        {
            using CancellationTokenRegistration selectedRegistration = selected.Token.Register(() => selectedCalls++);
            selected.Cancel();

            await Assert.That(selected.IsCancellationRequested).IsTrue();
            await Assert.That(selectedCalls).IsEqualTo(1);
            await Assert.That(upstream.IsCancellationRequested).IsFalse();
            await Assert.That(sibling.IsCancellationRequested).IsFalse();
            await Assert.That(siblingCalls).IsEqualTo(0);
        }

        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(selected);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        upstream.Cancel();

        await Assert.That(sibling.IsCancellationRequested).IsTrue();
        await Assert.That(siblingCalls).IsEqualTo(1);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task UpstreamCancelAsyncWaitsForLinkedCallbackAndReportsItsFailure()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);

        using (linked)
        {
            var failure = new InvalidOperationException("Linked callback failed.");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            int calls = 0;

            using CancellationTokenRegistration registration = linked.Token.Register(() =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();

                if (!release.Wait(TimeSpan.FromSeconds(30)))
                {
                    throw new TimeoutException("Linked callback was not released.");
                }

                throw failure;
            });

            Task cancellation = upstream.CancelAsync();
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
                await Assert.That(cancellation.IsCompleted).IsFalse();
            }
            finally
            {
                release.Set();
            }

            AggregateException? error = await Assert.That(() => cancellation.WaitAsync(TimeSpan.FromSeconds(30))).Throws<AggregateException>();
            IReadOnlyList<Exception> failures = error!.Flatten().InnerExceptions;

            await Assert.That(failures.Count).IsEqualTo(1);
            await Assert.That(failures[0]).IsSameReferenceAs(failure);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(linked.IsCancellationRequested).IsTrue();
        }

        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(linked);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task FaultedLocalCancelAsyncDiscardsLinkedRentalAndLeavesUpstreamActive()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);

        using (linked)
        {
            var failure = new InvalidOperationException("Cancellation callback failed.");
            int calls = 0;

            using CancellationTokenRegistration counting = linked.Token.Register(() => calls++);
            using CancellationTokenRegistration throwing = linked.Token.Register(() => throw failure);

            Task cancellation = linked.CancelAsync();
            AggregateException? error = await Assert.That(() => cancellation).Throws<AggregateException>();

            await Assert.That(error!.InnerExceptions.Count).IsEqualTo(1);
            await Assert.That(error.InnerExceptions[0]).IsSameReferenceAs(failure);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(linked.IsCancellationRequested).IsTrue();
            await Assert.That(upstream.IsCancellationRequested).IsFalse();
        }

        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(linked);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        upstream.Cancel();

        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task SharedUpstreamCancelsBothLinkedSourcesWhenOneCallbackThrows(bool throwOnFirst)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 2);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource first = pool.RentLinked(upstream.Token);
        CancellationTokenSource second = pool.RentLinked(upstream.Token);

        using (first)
        using (second)
        {
            await Assert.That(second).IsNotSameReferenceAs(first);

            CancellationTokenSource throwing = throwOnFirst ? first : second;
            CancellationTokenSource sibling = throwOnFirst ? second : first;
            var failure = new InvalidOperationException("Cancellation callback failed.");
            int throwingCalls = 0;
            int siblingCalls = 0;

            using CancellationTokenRegistration siblingRegistration = sibling.Token.Register(() => siblingCalls++);
            using CancellationTokenRegistration throwingRegistration = throwing.Token.Register(() =>
            {
                throwingCalls++;
                throw failure;
            });

            AggregateException? error = await Assert.That(() => upstream.Cancel()).Throws<AggregateException>();
            AggregateException flattened = error!.Flatten();

            await Assert.That(flattened.InnerExceptions.Count).IsEqualTo(1);
            await Assert.That(flattened.InnerExceptions[0]).IsSameReferenceAs(failure);
            await Assert.That(first.IsCancellationRequested).IsTrue();
            await Assert.That(second.IsCancellationRequested).IsTrue();
            await Assert.That(throwingCalls).IsEqualTo(1);
            await Assert.That(siblingCalls).IsEqualTo(1);
        }

        await Assert.That(() => first.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(() => second.Cancel()).Throws<ObjectDisposedException>();

        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement.IsCancellationRequested).IsFalse();
        await Assert.That(replacement).IsNotSameReferenceAs(first);
        await Assert.That(replacement).IsNotSameReferenceAs(second);
    }

    [Test]
    public async Task AlreadyCanceledUpstreamProducesCanceledRental()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        upstream.Cancel();

        CancellationTokenSource canceled = pool.RentLinked(upstream.Token);
        canceled.Dispose();
        CancellationTokenSource replacement = pool.Rent();

        await Assert.That(canceled.IsCancellationRequested).IsTrue();
        await Assert.That(replacement).IsNotSameReferenceAs(canceled);
        await Assert.That(() => canceled.Cancel()).Throws<ObjectDisposedException>();

        replacement.Dispose();
    }

    [Test]
    public async Task AlreadyCanceledUpstreamSkipsPreviousRentalCallbacksOnLinkedReuse()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var firstUpstream = new CancellationTokenSource();
        using var secondUpstream = new CancellationTokenSource();

        CancellationTokenSource first = pool.RentLinked(firstUpstream.Token);
        int callbackCount = 0;
        _ = first.Token.Register(() => callbackCount++);
        first.Dispose();

        secondUpstream.Cancel();
        CancellationTokenSource second = pool.RentLinked(secondUpstream.Token);

        using (second)
        {
            await Assert.That(second).IsSameReferenceAs(first);
            await Assert.That(second.IsCancellationRequested).IsTrue();
            await Assert.That(callbackCount).IsEqualTo(0);
        }

        using CancellationTokenSource replacement = pool.Rent();

        await Assert.That(replacement).IsNotSameReferenceAs(second);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();
    }

    [Test]
    public async Task LinkedReuseClearsPreviousCallbacksWhenUpstreamExceptionStopsForwarding()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var firstUpstream = new CancellationTokenSource();
        using var secondUpstream = new CancellationTokenSource();
        int firstCalls = 0;
        int secondCalls = 0;

        CancellationTokenSource first = pool.RentLinked(firstUpstream.Token);

        using (first)
        {
            // Leave this registration for the pool to clear on return.
            _ = first.Token.Register(() => firstCalls++);

            // The newest upstream registration runs before forwarding.
            var failure = new InvalidOperationException();
            using CancellationTokenRegistration throwing = firstUpstream.Token.Register(() => throw failure);

            InvalidOperationException? error = await Assert.That(() => firstUpstream.Cancel(throwOnFirstException: true))
                .Throws<InvalidOperationException>();

            await Assert.That(error).IsSameReferenceAs(failure);
            await Assert.That(firstUpstream.IsCancellationRequested).IsTrue();
            await Assert.That(first.IsCancellationRequested).IsFalse();
        }

        using CancellationTokenSource second = pool.RentLinked(secondUpstream.Token);

        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(second.IsCancellationRequested).IsFalse();

        using CancellationTokenRegistration registration = second.Token.Register(() => secondCalls++);
        secondUpstream.Cancel();

        await Assert.That(second.IsCancellationRequested).IsTrue();
        await Assert.That(firstCalls).IsEqualTo(0);
        await Assert.That(secondCalls).IsEqualTo(1);
    }

    [Test]
    public async Task OldUpstreamCannotCancelReusedSource()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);

        linked.Dispose();
        CancellationTokenSource reused = pool.Rent();
        upstream.Cancel();

        await Assert.That(reused).IsSameReferenceAs(linked);
        await Assert.That(reused.IsCancellationRequested).IsFalse();

        reused.Dispose();
    }

    [Test]
    public async Task OldUpstreamCannotCancelReusedScopedSource()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        int linkedCallbacks = 0;
        int scopedCallbacks = 0;
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);

        using (linked)
        {
            _ = linked.Token.Register(() => linkedCallbacks++);
        }

        CancellationTokenSource scoped;
        (bool Canceled, int LinkedCallbacks, int ScopedCallbacks) afterUpstream;
        (int LinkedCallbacks, int ScopedCallbacks) afterLocal;

        using (pool.RentScoped(out scoped))
        {
            _ = scoped.Token.Register(() => scopedCallbacks++);
            upstream.Cancel();
            afterUpstream = (scoped.IsCancellationRequested, linkedCallbacks, scopedCallbacks);

            scoped.Cancel();
            afterLocal = (linkedCallbacks, scopedCallbacks);
        }

        await Assert.That(scoped).IsSameReferenceAs(linked);
        await Assert.That(afterUpstream.Canceled).IsFalse();
        await Assert.That(afterUpstream.LinkedCallbacks).IsEqualTo(0);
        await Assert.That(afterUpstream.ScopedCallbacks).IsEqualTo(0);

        await Assert.That(afterLocal.LinkedCallbacks).IsEqualTo(0);
        await Assert.That(afterLocal.ScopedCallbacks).IsEqualTo(1);
    }

    [Test]
    public async Task ReturningLinkedSourceDuringCancellationRemovesPendingForwardingCallback()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);
        CancellationTokenSource? current = linked;
        bool returnedBeforeForwarding = false;

        try
        {
            // Cancellation runs the newest registration first, while forwarding is still pending.
            using CancellationTokenRegistration returnRegistration = upstream.Token.Register(() =>
            {
                returnedBeforeForwarding = !linked.IsCancellationRequested;
                current = null;
                linked.Dispose();
                current = pool.Rent();
            });

            upstream.Cancel();

            await Assert.That(returnedBeforeForwarding).IsTrue();
            await Assert.That(current).IsSameReferenceAs(linked);
            await Assert.That(current!.IsCancellationRequested).IsFalse();

            int callbackCount = 0;
            using CancellationTokenRegistration registration = current.Token.Register(() => callbackCount++);

            current.Cancel();

            await Assert.That(callbackCount).IsEqualTo(1);
        }
        finally
        {
            current?.Dispose();
        }
    }

    [Test]
    public async Task ReusedLinkedSourceRespondsOnlyToNewUpstream()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var firstUpstream = new CancellationTokenSource();
        using var secondUpstream = new CancellationTokenSource();

        CancellationTokenSource first = pool.RentLinked(firstUpstream.Token);
        await Assert.That(first.Token.WaitHandle.WaitOne(0)).IsFalse();
        first.Dispose();

        using CancellationTokenSource second = pool.RentLinked(secondUpstream.Token);
        await Assert.That(second).IsSameReferenceAs(first);

        WaitHandle handle = second.Token.WaitHandle;
        await Assert.That(handle.WaitOne(0)).IsFalse();

        int callbackCount = 0;
        using CancellationTokenRegistration registration = second.Token.Register(() => callbackCount++);

        firstUpstream.Cancel();

        await Assert.That(handle.WaitOne(0)).IsFalse();
        await Assert.That(second.IsCancellationRequested).IsFalse();
        await Assert.That(callbackCount).IsEqualTo(0);

        secondUpstream.Cancel();

        await Assert.That(handle.WaitOne(0)).IsTrue();
        await Assert.That(second.IsCancellationRequested).IsTrue();
        await Assert.That(callbackCount).IsEqualTo(1);
    }

    [Test]
    public async Task LinkedSourceCanBeReusedAfterUpstreamIsDisposedFirst()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource first;

        using (var firstUpstream = new CancellationTokenSource())
        {
            first = pool.RentLinked(firstUpstream.Token);
        }

        await Assert.That(first.IsCancellationRequested).IsFalse();
        first.Dispose();

        using var secondUpstream = new CancellationTokenSource();
        using CancellationTokenSource second = pool.RentLinked(secondUpstream.Token);

        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(second.IsCancellationRequested).IsFalse();

        int callbackCount = 0;
        using CancellationTokenRegistration registration = second.Token.Register(() => callbackCount++);

        secondUpstream.Cancel();

        await Assert.That(second.IsCancellationRequested).IsTrue();
        await Assert.That(callbackCount).IsEqualTo(1);
    }

    [Test]
    public async Task NonCancelableUpstreamUsesNormalRentalPath()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource expected = pool.Rent();
        expected.Dispose();

        CancellationTokenSource actual = pool.RentLinked(CancellationToken.None);

        await Assert.That(actual).IsSameReferenceAs(expected);
        actual.Dispose();
    }

    [Test]
    public async Task LinkedAndUnlinkedRentalsReuseSameSource()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var firstUpstream = new CancellationTokenSource();
        using var secondUpstream = new CancellationTokenSource();
        CancellationTokenSource first = pool.RentLinked(firstUpstream.Token);
        first.Dispose();

        CancellationTokenSource second = pool.Rent();
        second.Dispose();
        CancellationTokenSource third = pool.RentLinked(secondUpstream.Token);

        await Assert.That(second).IsSameReferenceAs(first);
        await Assert.That(third).IsSameReferenceAs(first);

        third.Dispose();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LinkedDisposalWaitsForInFlightUpstreamCallback(bool disposePool)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var callbackEntered = new ManualResetEventSlim();
        using var releaseCallback = new ManualResetEventSlim();
        using var disposeStarted = new ManualResetEventSlim();
        CancellationTokenSource source = pool.RentLinked(upstream.Token);
        _ = source.Token.Register(() =>
        {
            callbackEntered.Set();
            releaseCallback.Wait(deadline.Token);
        });

        // These workers intentionally block. Dedicated threads avoid waiting for thread-pool
        // injection while parallel tests occupy the pool's existing workers.
        Task cancelTask = Task.Factory.StartNew(
            upstream.Cancel, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task disposeTask = Task.CompletedTask;
        Exception? assertionFailure = null;
        try
        {
            await Assert.That(callbackEntered.Wait(TimeSpan.FromSeconds(5))).IsTrue();

            if (disposePool)
            {
                pool.Dispose();
            }

            disposeTask = Task.Factory.StartNew(() =>
            {
                disposeStarted.Set();
                source.Dispose();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            await Assert.That(disposeStarted.Wait(TimeSpan.FromSeconds(5))).IsTrue();

            // Give an incorrectly nonblocking Dispose time to finish after signalling startup.
            await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromMilliseconds(100)));
            await Assert.That(disposeTask.IsCompleted).IsFalse();
        }
        catch (Exception exception)
        {
            assertionFailure = exception;
            throw;
        }
        finally
        {
            releaseCallback.Set();
            // Join even when a startup assertion fails, before disposing worker-owned signals.
            try
            {
                await Task.WhenAll(cancelTask, disposeTask).WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception joinFailure) when (assertionFailure is not null)
            {
                throw new AggregateException("The assertion and worker cleanup both failed.", assertionFailure, joinFailure);
            }
        }

        if (disposePool)
        {
            await Assert.That(() => source.Cancel()).Throws<ObjectDisposedException>();
            await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
            return;
        }

        CancellationTokenSource replacement = pool.Rent();
        await Assert.That(replacement).IsNotSameReferenceAs(source);
        replacement.Dispose();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task OutstandingLinkedRentalStillReceivesCancellationAfterClearOrDispose(bool disposePool)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource source = pool.RentLinked(upstream.Token);

        using (source)
        {
            if (disposePool)
            {
                pool.Dispose();
            }
            else
            {
                pool.Clear();
            }

            await Assert.That(source.IsCancellationRequested).IsFalse();

            int callbackCount = 0;
            using CancellationTokenRegistration registration = source.Token.Register(() => callbackCount++);

            upstream.Cancel();

            await Assert.That(source.IsCancellationRequested).IsTrue();
            await Assert.That(callbackCount).IsEqualTo(1);
        }

        if (disposePool)
        {
            await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
        }
        else
        {
            using CancellationTokenSource replacement = pool.Rent();

            await Assert.That(replacement).IsNotSameReferenceAs(source);
            await Assert.That(replacement.IsCancellationRequested).IsFalse();
        }
    }

    [Test]
    public async Task DisposedPoolRejectsLinkedRentals()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();

        pool.Dispose();

        await Assert.That(() => pool.RentLinked(upstream.Token)).Throws<ObjectDisposedException>();
        await Assert.That(() => pool.RentLinked(CancellationToken.None)).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task OutstandingLinkedRentalIsDisposedWhenPoolIsClosed()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource source = pool.RentLinked(upstream.Token);

        pool.Dispose();
        source.Dispose();
        upstream.Cancel();

        await Assert.That(() => source.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentStressPreservesOwnershipAndFreshState()
    {
        const int Iterations = 10_000;
        int[] workerCounts = [1, 4, 8, 16, 32];
        var pool = new CancellationTokenSourcePool(maxCapacity: 32);
        var state = new StressState();

        foreach (int workerCount in workerCounts)
        {
            using var start = new Barrier(workerCount + 1);
            IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, workerCount)
                .Select<int, Action<CancellationToken>>(_ => token =>
                    StressPool(pool, state, start, Iterations, token));

            await ConcurrentTestWorkers.RunAsync(
                workers.Append(token => start.SignalAndWait(token)));
        }

        await Assert.That(state.Failures).IsEmpty();
        await Assert.That(state.ActiveSources).IsEmpty();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentTimerDisarmStressNeverProducesCanceledRental()
    {
        const int WorkerCount = 16;
        const int Iterations = 5_000;
        var pool = new CancellationTokenSourcePool(maxCapacity: 32);
        var state = new StressState();
        using var start = new Barrier(WorkerCount + 1);
        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(_ => token =>
                StressTimerDisarm(pool, state, start, Iterations, token));

        await ConcurrentTestWorkers.RunAsync(
            workers.Append(token => start.SignalAndWait(token)));

        await Assert.That(state.Failures).IsEmpty();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentScopedStressPreservesOwnershipAndFreshState()
    {
        const int WorkerCount = 8;
        const int Iterations = 5_000;
        using var pool = new CancellationTokenSourcePool(maxCapacity: WorkerCount);
        var state = new StressState();
        using var start = new Barrier(WorkerCount + 1);
        IEnumerable<Action<CancellationToken>> workers = Enumerable.Range(0, WorkerCount)
            .Select<int, Action<CancellationToken>>(_ => token =>
                StressScopedPool(pool, state, start, Iterations, token));

        await ConcurrentTestWorkers.RunAsync(
            workers.Append(token => start.SignalAndWait(token)));

        await Assert.That(state.Failures).IsEmpty();
        await Assert.That(state.ActiveSources).IsEmpty();
    }

    [Test]
    public async Task PreviousRentalCallbacksAreUnregistered()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource source = pool.Rent();
        int callbackCount = 0;
        _ = source.Token.Register(() => callbackCount++);

        source.Dispose();
        CancellationTokenSource reused = pool.Rent();
        reused.Cancel();

        await Assert.That(reused).IsSameReferenceAs(source);
        await Assert.That(callbackCount).IsEqualTo(0);

        reused.Dispose();
    }

    [Test]
    public async Task ScopedLeaseDisposalClearsCallbacksBeforeLinkedReuse()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        int scopedCallbacks = 0;
        CancellationTokenSource original;

        using (pool.RentScoped(out original))
        {
            _ = original.Token.Register(() => scopedCallbacks++);
        }

        using CancellationTokenSource linked = pool.RentLinked(upstream.Token);
        int linkedCallbacks = 0;
        using CancellationTokenRegistration registration = linked.Token.Register(() => linkedCallbacks++);

        await Assert.That(linked).IsSameReferenceAs(original);
        await Assert.That(linked.IsCancellationRequested).IsFalse();

        upstream.Cancel();

        await Assert.That(linked.IsCancellationRequested).IsTrue();
        await Assert.That(linkedCallbacks).IsEqualTo(1);
        await Assert.That(scopedCallbacks).IsEqualTo(0);
    }

    [Test]
    public async Task ReusedSourceCanArmNewTimer()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource source = pool.Rent();
        source.Dispose();

        CancellationTokenSource reused = pool.Rent();
        reused.CancelAfter(TimeSpan.Zero);
        await WaitForCancellation(reused.Token);

        await Assert.That(reused).IsSameReferenceAs(source);
        await Assert.That(reused.IsCancellationRequested).IsTrue();

        reused.Dispose();
    }

    [Test]
    public async Task ScopedLeaseReturnsSource()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource expected;
        bool valuesMatch;

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out expected);
            valuesMatch = ReferenceEquals(lease.Value, expected);
        }

        bool sourceWasReused;
        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            sourceWasReused = ReferenceEquals(lease.Value, expected);
        }

        await Assert.That(valuesMatch).IsTrue();
        await Assert.That(sourceWasReused).IsTrue();
    }

    [Test]
    public async Task CanceledScopedSourceIsDiscarded()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource canceled;
        SafeWaitHandle handle;
        bool closedAfterCancel;

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out canceled);
            handle = canceled.Token.WaitHandle.SafeWaitHandle;
            canceled.Cancel();
            closedAfterCancel = handle.IsClosed;
        }

        await Assert.That(handle.IsClosed).IsTrue();
        await Assert.That(closedAfterCancel).IsFalse();

        bool sourceWasReused;
        bool replacementIsCanceled;
        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            sourceWasReused = ReferenceEquals(lease.Value, canceled);
            replacementIsCanceled = lease.Value.IsCancellationRequested;
        }

        await Assert.That(sourceWasReused).IsFalse();
        await Assert.That(replacementIsCanceled).IsFalse();
        await Assert.That(() => canceled.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task MaximumRetainedReportsDefaultCapacityForSharedAndDedicatedPools()
    {
        using var pool = new CancellationTokenSourcePool();
        int expected = Math.Max(32, 2 * Environment.ProcessorCount);

        await Assert.That(CancellationTokenSourcePool.Shared.MaximumRetained).IsEqualTo(expected);
        await Assert.That(pool.MaximumRetained).IsEqualTo(expected);
    }

    [Test]
    public async Task MaximumRetainedReportsConfiguredCapacity()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 3);

        await Assert.That(pool.MaximumRetained).IsEqualTo(3);
    }

    [Test]
    public async Task StaleScopedLeaseCopyCannotReturnLaterRental()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 2);
        CancellationTokenSourcePool.Lease first = pool.RentScoped();
        CancellationTokenSourcePool.Lease stale = first;
        CancellationTokenSource firstSource = first.Value;
        first.Dispose();

        CancellationTokenSourcePool.Lease second = pool.RentScoped();
        stale.Dispose();
        CancellationTokenSource concurrent = pool.Rent();
        bool reusedFirstSource = ReferenceEquals(second.Value, firstSource);
        bool sourcesAreDistinct = !ReferenceEquals(concurrent, second.Value);

        second.Dispose();
        concurrent.Dispose();

        await Assert.That(reusedFirstSource).IsTrue();
        await Assert.That(sourcesAreDistinct).IsTrue();
    }

    [Test]
    public async Task StaleScopedLeaseCopyCannotDisruptLinkedRental()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSourcePool.Lease first = pool.RentScoped(out CancellationTokenSource original);
        CancellationTokenSourcePool.Lease stale = first;
        first.Dispose();

        using CancellationTokenSource linked = pool.RentLinked(upstream.Token);
        int callbacks = 0;
        using CancellationTokenRegistration registration = linked.Token.Register(() => callbacks++);

        stale.Dispose();
        using CancellationTokenSource concurrent = pool.Rent();

        await Assert.That(linked).IsSameReferenceAs(original);
        await Assert.That(concurrent).IsNotSameReferenceAs(linked);
        await Assert.That(linked.IsCancellationRequested).IsFalse();
        await Assert.That(callbacks).IsEqualTo(0);

        upstream.Cancel();

        await Assert.That(linked.IsCancellationRequested).IsTrue();
        await Assert.That(concurrent.IsCancellationRequested).IsFalse();
        await Assert.That(callbacks).IsEqualTo(1);
    }

    [Test]
    public async Task ClearPreservesCallbacksOnOutstandingScopedSource()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        int callbacks = 0;
        SafeWaitHandle leasedHandle;
        bool idleClosedBeforeClear;
        bool idleClosedAfterClear;
        bool leasedClosedAfterClear;
        bool canceledAfterClear;
        int callbacksAfterClear;
        int callbacksAfterCancel;
        bool leasedClosedBeforeReturn;

        using (pool.RentScoped(out CancellationTokenSource leased))
        {
            leasedHandle = leased.Token.WaitHandle.SafeWaitHandle;
            using CancellationTokenRegistration registration = leased.Token.Register(() => callbacks++);

            CancellationTokenSource idle = pool.Rent();
            SafeWaitHandle idleHandle = idle.Token.WaitHandle.SafeWaitHandle;
            idle.Dispose();
            idleClosedBeforeClear = idleHandle.IsClosed;

            pool.Clear();
            idleClosedAfterClear = idleHandle.IsClosed;
            leasedClosedAfterClear = leasedHandle.IsClosed;
            canceledAfterClear = leased.IsCancellationRequested;
            callbacksAfterClear = callbacks;

            leased.Cancel();
            callbacksAfterCancel = callbacks;
            leasedClosedBeforeReturn = leasedHandle.IsClosed;
        }

        await Assert.That(idleClosedBeforeClear).IsFalse();
        await Assert.That(idleClosedAfterClear).IsTrue();
        await Assert.That(leasedClosedAfterClear).IsFalse();
        await Assert.That(canceledAfterClear).IsFalse();
        await Assert.That(callbacksAfterClear).IsEqualTo(0);
        await Assert.That(callbacksAfterCancel).IsEqualTo(1);
        await Assert.That(leasedClosedBeforeReturn).IsFalse();
        await Assert.That(leasedHandle.IsClosed).IsTrue();
    }

    [Test]
    public async Task ClearDisposesScopedSourceAndLeavesPoolUsable()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource retained;
        SafeWaitHandle handle;

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out retained);
            handle = retained.Token.WaitHandle.SafeWaitHandle;
        }

        await Assert.That(handle.IsClosed).IsFalse();

        pool.Clear();
        await Assert.That(handle.IsClosed).IsTrue();
        CancellationTokenSource replacement = pool.Rent();

        await Assert.That(() => retained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(replacement).IsNotSameReferenceAs(retained);

        replacement.Dispose();
    }

    [Test]
    public async Task DisposeReleasesScopedSourceAndClosesPool()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource retained;
        SafeWaitHandle handle;

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out retained);
            handle = retained.Token.WaitHandle.SafeWaitHandle;
        }

        await Assert.That(handle.IsClosed).IsFalse();

        pool.Dispose();
        await Assert.That(handle.IsClosed).IsTrue();

        await Assert.That(() => retained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(() => pool.RentScoped()).Throws<ObjectDisposedException>();
        await Assert.That(() => pool.RentScoped(out _)).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task ScopedRentalDisposedAfterPoolIsClosedIsPermanentlyDisposed()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource outstanding;
        SafeWaitHandle handle;
        bool closedAfterShutdown;

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out outstanding);
            handle = outstanding.Token.WaitHandle.SafeWaitHandle;
            pool.Dispose();
            closedAfterShutdown = handle.IsClosed;
        }

        await Assert.That(handle.IsClosed).IsTrue();
        await Assert.That(closedAfterShutdown).IsFalse();

        await Assert.That(() => outstanding.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ConcurrentScopedReturnAfterDisposePermanentlyDisposesSource()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var rented = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        CancellationTokenSource? outstanding = null;
        await ConcurrentTestWorkers.RunAsync(
        [
            token =>
            {
                using CancellationTokenSourcePool.Lease lease = pool.RentScoped(out outstanding);
                rented.Set();
                ConcurrentTestWorkers.Checkpoint();
                release.Wait(token);
            },
            token =>
            {
                ConcurrentTestWorkers.Checkpoint();
                rented.Wait(token);
                pool.Dispose();
                release.Set();
            }
        ], timeout: TimeSpan.FromSeconds(5));

        await Assert.That(outstanding).IsNotNull();
        await Assert.That(() => outstanding!.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    [ParallelLimiter<ConcurrentWorkerLimit>]
    public async Task ScopedReturnRacingDisposeNeverRetainsSource()
    {
        const int Iterations = 2_000;
        var pools = new CancellationTokenSourcePool[Iterations];
        var sources = new CancellationTokenSource[Iterations];
        for (int i = 0; i < Iterations; i++)
        {
            pools[i] = new CancellationTokenSourcePool(maxCapacity: 1);
        }

        using var barrier = new Barrier(2);
        await ConcurrentTestWorkers.RunAsync(
        [
            token =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    using CancellationTokenSourcePool.Lease lease = pools[i].RentScoped(out sources[i]);
                    ConcurrentTestWorkers.Checkpoint();
                    barrier.SignalAndWait(token);
                }
            },
            token =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    ConcurrentTestWorkers.Checkpoint();
                    barrier.SignalAndWait(token);
                    pools[i].Dispose();
                }
            }
        ], timeout: TimeSpan.FromSeconds(20));

        for (int i = 0; i < Iterations; i++)
        {
            // Whichever side wins, a source returned to a closing pool must be permanently disposed.
            CancellationTokenSource source = sources[i];
            await Assert.That(() => source.Cancel()).Throws<ObjectDisposedException>();
        }
    }

    [Test]
    public async Task ClearDisposesRetainedSourceAndLeavesPoolUsable()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource retained = pool.Rent();
        SafeWaitHandle handle = retained.Token.WaitHandle.SafeWaitHandle;
        retained.Dispose();

        await Assert.That(handle.IsClosed).IsFalse();

        pool.Clear();
        await Assert.That(handle.IsClosed).IsTrue();
        CancellationTokenSource replacement = pool.Rent();

        await Assert.That(() => retained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(replacement).IsNotSameReferenceAs(retained);

        replacement.Dispose();
    }

    [Test]
    public async Task DisposeReleasesRetainedSourceAndClosesPool()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource retained = pool.Rent();
        SafeWaitHandle handle = retained.Token.WaitHandle.SafeWaitHandle;
        retained.Dispose();

        await Assert.That(handle.IsClosed).IsFalse();

        pool.Dispose();
        await Assert.That(handle.IsClosed).IsTrue();

        await Assert.That(() => retained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(() => pool.Rent()).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task RentalDisposedAfterPoolIsClosedIsPermanentlyDisposed()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource outstanding = pool.Rent();
        SafeWaitHandle handle = outstanding.Token.WaitHandle.SafeWaitHandle;

        using (outstanding)
        {
            pool.Dispose();
            await Assert.That(handle.IsClosed).IsFalse();
        }

        await Assert.That(handle.IsClosed).IsTrue();
        await Assert.That(() => outstanding.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task CapacityOverflowPermanentlyDisposesExcessSource()
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource retained = pool.Rent();
        SafeWaitHandle retainedHandle = retained.Token.WaitHandle.SafeWaitHandle;
        CancellationTokenSource excess = pool.Rent();
        SafeWaitHandle excessHandle = excess.Token.WaitHandle.SafeWaitHandle;

        using (excess)
        {
            retained.Dispose();
            await Assert.That(retainedHandle.IsClosed).IsFalse();
            await Assert.That(excessHandle.IsClosed).IsFalse();
        }

        await Assert.That(excessHandle.IsClosed).IsTrue();
        await Assert.That(retainedHandle.IsClosed).IsFalse();
        await Assert.That(() => excess.Cancel()).Throws<ObjectDisposedException>();

        using CancellationTokenSource reused = pool.Rent();
        await Assert.That(reused).IsSameReferenceAs(retained);
        await Assert.That(retainedHandle.IsClosed).IsFalse();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task LinkedAndScopedRentalsShareOneIdleSlot(bool returnLinkedFirst)
    {
        using var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource linked = pool.RentLinked(upstream.Token);
        CancellationTokenSourcePool.Lease lease = pool.RentScoped(out CancellationTokenSource scoped);

        SafeWaitHandle linkedHandle = linked.Token.WaitHandle.SafeWaitHandle;
        SafeWaitHandle scopedHandle = scoped.Token.WaitHandle.SafeWaitHandle;
        SafeWaitHandle retainedHandle = returnLinkedFirst ? linkedHandle : scopedHandle;
        SafeWaitHandle excessHandle = returnLinkedFirst ? scopedHandle : linkedHandle;
        bool excessClosedBeforeReturn;

        if (returnLinkedFirst)
        {
            linked.Dispose();
            excessClosedBeforeReturn = excessHandle.IsClosed;
            lease.Dispose();
        }
        else
        {
            lease.Dispose();
            excessClosedBeforeReturn = excessHandle.IsClosed;
            linked.Dispose();
        }

        await Assert.That(excessHandle.IsClosed).IsTrue();
        await Assert.That(excessClosedBeforeReturn).IsFalse();
        await Assert.That(retainedHandle.IsClosed).IsFalse();

        using CancellationTokenSource first = pool.Rent();
        using CancellationTokenSource second = pool.Rent();
        bool reusedLinked = ReferenceEquals(first, linked) || ReferenceEquals(second, linked);
        bool reusedScoped = ReferenceEquals(first, scoped) || ReferenceEquals(second, scoped);

        upstream.Cancel();

        await Assert.That(linked).IsNotSameReferenceAs(scoped);
        await Assert.That(first).IsNotSameReferenceAs(second);
        await Assert.That(reusedLinked).IsNotEqualTo(reusedScoped);
        await Assert.That(reusedLinked).IsEqualTo(returnLinkedFirst);
        await Assert.That(retainedHandle.IsClosed).IsFalse();
        await Assert.That(first.Token.IsCancellationRequested).IsFalse();
        await Assert.That(second.Token.IsCancellationRequested).IsFalse();

        CancellationTokenSource excess = reusedLinked ? scoped : linked;
        await Assert.That(() => excess.Cancel()).Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task DisposeClearsSharedPoolWithoutClosingIt()
    {
        CancellationTokenSourcePool pool = CancellationTokenSourcePool.Shared;
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource outstanding = pool.RentLinked(upstream.Token);
        CancellationTokenSource retained = pool.Rent();
        CancellationTokenSourcePool.Lease lease = pool.RentScoped(out CancellationTokenSource scopedRetained);
        bool sourcesAreDistinct = !ReferenceEquals(retained, scopedRetained);
        SafeWaitHandle handle = retained.Token.WaitHandle.SafeWaitHandle;
        SafeWaitHandle scopedHandle = scopedRetained.Token.WaitHandle.SafeWaitHandle;

        retained.Dispose();
        lease.Dispose();
        await Assert.That(handle.IsClosed).IsFalse();
        await Assert.That(scopedHandle.IsClosed).IsFalse();

        pool.Dispose();
        await Assert.That(handle.IsClosed).IsTrue();
        await Assert.That(scopedHandle.IsClosed).IsTrue();

        outstanding.Dispose();
        CancellationTokenSource replacement = pool.Rent();
        upstream.Cancel();

        await Assert.That(sourcesAreDistinct).IsTrue();
        await Assert.That(() => retained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(() => scopedRetained.Cancel()).Throws<ObjectDisposedException>();
        await Assert.That(replacement).IsNotSameReferenceAs(retained);
        await Assert.That(replacement).IsSameReferenceAs(outstanding);
        await Assert.That(replacement.IsCancellationRequested).IsFalse();

        replacement.Dispose();
    }

    [Test]
    public async Task WarmRentAndDisposeAllocatesNothing()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        CancellationTokenSource warm = pool.Rent();
        warm.Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            CancellationTokenSource source = pool.Rent();
            source.Dispose();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task WarmLinkedRentAndDisposeAllocatesNothing()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);
        using var upstream = new CancellationTokenSource();
        CancellationTokenSource warm = pool.RentLinked(upstream.Token);
        warm.Dispose();

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            CancellationTokenSource source = pool.RentLinked(upstream.Token);
            source.Dispose();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task WarmScopedRentAndDisposeAllocatesNothing()
    {
        var pool = new CancellationTokenSourcePool(maxCapacity: 1);

        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            _ = lease.Value.IsCancellationRequested;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int canceledCount = 0;

        for (int i = 0; i < 1_000; i++)
        {
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            canceledCount += lease.Value.IsCancellationRequested ? 1 : 0;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(canceledCount).IsEqualTo(0);
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task InvalidCapacityThrows()
    {
        await Assert.That(() => new CancellationTokenSourcePool(0))
            .Throws<ArgumentOutOfRangeException>();
    }

    private static async Task WaitForCancellation(CancellationToken token)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token)
                .WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void StressPool(
        CancellationTokenSourcePool pool,
        StressState state,
        Barrier start,
        int iterations,
        CancellationToken token)
    {
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            ConcurrentTestWorkers.Checkpoint();
            token.ThrowIfCancellationRequested();
            CancellationTokenSource source = pool.Rent();
            state.TrackRental(source);

            if (source.IsCancellationRequested)
            {
                state.RecordFailure("Pool returned a canceled source.");
            }

            if ((iteration & 3) == 0)
            {
                _ = source.Token.Register(
                    static callbackState => ((StressState)callbackState!).RecordFailure(
                        "Callback survived a prior rental."),
                    state);
            }

            if ((iteration & 7) == 0)
            {
                source.CancelAfter(TimeSpan.FromMinutes(1));
            }

            Thread.SpinWait(8);
            state.CompleteRental(source);
            source.Dispose();

            if ((iteration & 63) == 0)
            {
                CancellationTokenSource canceled = pool.Rent();
                state.TrackRental(canceled);

                if (canceled.IsCancellationRequested)
                {
                    state.RecordFailure("Pool returned a canceled source.");
                }

                canceled.Cancel();
                state.CompleteRental(canceled);
                canceled.Dispose();
            }
        }
    }

    private static void StressTimerDisarm(
        CancellationTokenSourcePool pool,
        StressState state,
        Barrier start,
        int iterations,
        CancellationToken token)
    {
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            ConcurrentTestWorkers.Checkpoint();
            token.ThrowIfCancellationRequested();
            CancellationTokenSource source = pool.Rent();
            state.TrackRental(source);
            source.CancelAfter(TimeSpan.FromMinutes(1));
            state.CompleteRental(source);
            source.Dispose();

            CancellationTokenSource next = pool.Rent();
            state.TrackRental(next);
            if (next.IsCancellationRequested)
            {
                state.RecordFailure("Timer disarm produced a canceled rental.");
            }

            state.CompleteRental(next);
            next.Dispose();
        }
    }

    private static void StressScopedPool(
        CancellationTokenSourcePool pool,
        StressState state,
        Barrier start,
        int iterations,
        CancellationToken token)
    {
        ConcurrentTestWorkers.Checkpoint();
        start.SignalAndWait(token);

        for (int iteration = 0; iteration < iterations; iteration++)
        {
            ConcurrentTestWorkers.Checkpoint();
            token.ThrowIfCancellationRequested();
            using CancellationTokenSourcePool.Lease lease = pool.RentScoped();
            CancellationTokenSource source = lease.Value;
            state.TrackRental(source);

            if (source.IsCancellationRequested)
            {
                state.RecordFailure("Scoped pool returned a canceled source.");
            }

            if ((iteration & 7) == 0)
            {
                source.CancelAfter(TimeSpan.FromMinutes(1));
            }

            Thread.SpinWait(8);
            state.CompleteRental(source);
        }
    }

    private sealed class StressState
    {
        private const int MaximumRecordedFailures = 100;
        private int _failureCount;

        internal ConcurrentDictionary<CancellationTokenSource, byte> ActiveSources
        {
            get;
        } = new(ReferenceEqualityComparer.Instance);

        internal ConcurrentQueue<string> Failures
        {
            get;
        } = new();

        internal void TrackRental(CancellationTokenSource source)
        {
            if (!ActiveSources.TryAdd(source, 0))
            {
                RecordFailure("One source was rented concurrently.");
            }
        }

        internal void CompleteRental(CancellationTokenSource source)
        {
            if (!ActiveSources.TryRemove(source, out _))
            {
                RecordFailure("Rental ownership tracking was lost.");
            }
        }

        internal void RecordFailure(string message)
        {
            if (Interlocked.Increment(ref _failureCount) <= MaximumRecordedFailures)
            {
                Failures.Enqueue(message);
            }
        }
    }
}
