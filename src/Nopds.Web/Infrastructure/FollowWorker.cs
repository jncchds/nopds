using Microsoft.Extensions.Primitives;
using Nopds.Infrastructure.Browse;
using Nopds.Infrastructure.Follows;
using Nopds.Scanner;

namespace Nopds.Web.Infrastructure;

/// <summary>When new books are looked for.</summary>
public sealed record FollowTimes
{
    /// <summary>After a change of the catalog: a scan is often followed by the next one, and uploads come one by one.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often a running scan is asked whether it is done, and waiting notices are looked at.</summary>
    public TimeSpan ScanPoll { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan Send { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Also without a noticed change.</summary>
    public TimeSpan Look { get; init; } = TimeSpan.FromHours(1);

    /// <summary>When the app stops, the message that is on its way has this long.</summary>
    public TimeSpan Finish { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Looks for new books of followed authors and series after the catalog changed and no scan runs, and sends notices. The scans
/// don't know about it. It starts with a look, so what happened before a restart is not missed.
/// </summary>
public sealed class FollowWorker(IServiceScopeFactory scopes, ScanCoordinator scans, NoticeSender sender, FollowTimes times, ILogger<FollowWorker> log) : BackgroundService
{
    private readonly SemaphoreSlim _changed = new(1, 1);
    private readonly SemaphoreSlim _one = new(1);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var changes = ChangeToken.OnChange(() => StatsInvalidation.Token, () =>
        {
            lock (_changed)
            {
                if (_changed.CurrentCount == 0)
                {
                    _changed.Release();
                }
            }
        });

        var looked = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (await _changed.WaitAsync(times.Send, stop))
                {
                    await Task.Delay(times.Settle, stop);
                    looked = DateTimeOffset.MinValue;
                }

                while (Scanning)
                {
                    await Task.Delay(times.ScanPoll, stop);
                }

                var look = DateTimeOffset.UtcNow - looked >= times.Look;
                if (look)
                {
                    looked = DateTimeOffset.UtcNow;
                }

                await RunAsync(look, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Looking for new books of followed authors failed");
            }
        }
    }

    private bool Scanning => scans.Status.Any(s => s.State is ScanState.Queued or ScanState.Running);

    /// <summary>One round: finds news, then sends what waits.</summary>
    public async Task RunAsync(bool look, CancellationToken stop)
    {
        await _one.WaitAsync(stop);
        try
        {
            if (look)
            {
                await LookAsync(stop);
            }

            using var abort = new CancellationTokenSource();
            using var stopping = stop.Register(() => abort.CancelAfter(times.Finish));
            await sender.SendAsync(stop, abort.Token);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task LookAsync(CancellationToken stop)
    {
        List<Guid> users;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var follows = scope.ServiceProvider.GetRequiredService<FollowService>();
            await follows.CleanUpAsync(stop);
            users = await follows.FollowersAsync(stop);
        }

        foreach (var user in users)
        {
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                await scope.ServiceProvider.GetRequiredService<FollowService>().FindNewsAsync(user, stop);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Looking for new books for user {User} failed", user);
            }
        }
    }
}
