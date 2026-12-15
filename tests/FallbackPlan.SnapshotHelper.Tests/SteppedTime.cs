namespace FallbackPlan.SnapshotHelper.Tests;

/// <summary>
/// A clock that stands still until a test moves it, and fires each timer made
/// from it as the time it was set for is reached, so that what a helper does
/// when a wait runs out is seen however slowly the machine running it goes.
/// </summary>
internal sealed class SteppedTime(DateTimeOffset start) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<Stepped> _armed = [];
    private readonly List<TimeSpan> _made = [];
    private readonly List<(TimeSpan After, TaskCompletionSource Seen)> _awaited = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Stepped(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Completes once a timer has been set to fire this long after it was set.</summary>
    /// <param name="after">How long after its setting the timer fires.</param>
    /// <returns>A task that completes once such a timer has been set, at once if one already has.</returns>
    public Task SetToFireAsync(TimeSpan after)
    {
        lock (_gate)
        {
            if (_made.Contains(after))
            {
                return Task.CompletedTask;
            }

            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _awaited.Add((after, seen));
            return seen.Task;
        }
    }

    /// <summary>Moves the clock on, firing each timer whose time it passes, in the order their times fall.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by)
    {
        DateTimeOffset target;
        lock (_gate)
        {
            target = _now + by;
        }

        while (true)
        {
            Stepped? next;
            lock (_gate)
            {
                next = _armed.Where(timer => timer.Due <= target).MinBy(timer => timer.Due);
                if (next is null)
                {
                    _now = target;
                    return;
                }

                _now = next.Due;
                if (next.Period == Timeout.InfiniteTimeSpan)
                {
                    _armed.Remove(next);
                }
                else
                {
                    next.Due += next.Period;
                }
            }

            next.Fire();
        }
    }

    private void Arm(Stepped timer, TimeSpan dueTime, TimeSpan period)
    {
        List<TaskCompletionSource> seen;
        lock (_gate)
        {
            _armed.Remove(timer);
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                return;
            }

            timer.Due = _now + dueTime;
            timer.Period = period == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : period;
            _armed.Add(timer);
            _made.Add(dueTime);
            seen = [.. _awaited.Where(waiter => waiter.After == dueTime).Select(waiter => waiter.Seen)];
            _awaited.RemoveAll(waiter => waiter.After == dueTime);
        }

        foreach (var waiter in seen)
        {
            waiter.SetResult();
        }
    }

    private void Disarm(Stepped timer)
    {
        lock (_gate)
        {
            _armed.Remove(timer);
        }
    }

    private sealed class Stepped(SteppedTime time, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; set; }

        public TimeSpan Period { get; set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            time.Arm(this, dueTime, period);
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose() => time.Disarm(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
