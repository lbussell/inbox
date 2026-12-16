using System.Diagnostics;
using Inbox.Models;
using Inbox.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class TimedLoadTests
{
    private sealed class Counter() : DelegatingHandler(new GitHubNotificationService.VersionHandler())
    {
        public int Pages;
        public int Graph;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get) Interlocked.Increment(ref Pages);
            else if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/graphql")
                Interlocked.Increment(ref Graph);
            else throw new InvalidOperationException("Only reads allowed.");
            return base.SendAsync(request, ct);
        }
    }

    [TestMethod]
    [TestCategory("Profile")]
    public async Task MeasureInbox()
    {
        if (Environment.GetEnvironmentVariable("INBOX_MEASURE") != "1")
            Assert.Inconclusive("Set INBOX_MEASURE=1 to measure a read-only startup.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        var counter = new Counter();
        using var service = new GitHubNotificationService(GitHubCli.GetTokenAsync, () => counter);
        var initial = new TaskCompletionSource<NotificationThread>(TaskCreationOptions.RunContinuationsAsynchronously);
        long first = -1, firstGroup = -1;
        var timer = Stopwatch.StartNew();
        service.Changed += () =>
        {
            var snapshot = service.Snapshot;
            if (snapshot.Threads.FirstOrDefault(t => t.Section == InboxSection.Inbox) is { } row &&
                Interlocked.CompareExchange(ref first, timer.ElapsedMilliseconds, -1) == -1)
                initial.TrySetResult(row);
            if (snapshot.HasLoadedAllPages && !snapshot.IsRefreshing && initial.Task.IsCompleted)
                Interlocked.CompareExchange(ref firstGroup, timer.ElapsedMilliseconds, -1);
        };
        var refresh = service.RefreshAsync(false, ct);
        while (await Task.WhenAny(initial.Task, refresh) == refresh && !initial.Task.IsCompleted)
        {
            await refresh;
            Assert.IsNull(service.Snapshot.RefreshError);
            if (!service.Snapshot.HasEarlier) Assert.Inconclusive("No unread threads in the selected dates.");
            refresh = service.LoadEarlierAsync(false, ct);
        }
        var thread = await initial.Task;
        var viewport = ThreadSearch.Filter(service.Snapshot.Threads, InboxSection.Inbox, ThreadFilters.Empty).Take(12).ToArray();
        var rows = service.EnsureDetailsAsync(viewport, ct);
        var conversation = Stopwatch.StartNew();
        var timeline = await service.GetTimelineAsync(thread, null, ct);
        conversation.Stop();
        Console.WriteLine($"First rows {first} ms. Detail {conversation.ElapsedMilliseconds} ms " +
            $"({timeline.Events.Count} events), elapsed {timer.ElapsedMilliseconds} ms.");
        await Task.WhenAll(refresh, rows);
        timer.Stop();
        var data = service.Snapshot;
        var initialQueries = counter.Graph;
        Console.WriteLine($"Initial summaries {firstGroup} ms. First viewport and index {timer.ElapsedMilliseconds} ms. " +
            $"{counter.Pages} REST and {initialQueries} GraphQL requests including one timeline.");
        Console.WriteLine($"Indexed {data.Threads.Count} threads including " +
            $"{data.Threads.Count(t => t.Section == InboxSection.Inbox)} unread. " +
            $"Resolved {data.Threads.Count(t => t.Details != null)} subjects.");
        Assert.IsNull(data.RefreshError);
        var bounds = new NotificationRange().Resolve(TimeProvider.System);
        Assert.IsTrue(data.Threads.All(t => bounds.Contains(t.LastActivityAt)));
        Assert.IsLessThanOrEqualTo(24, data.Threads.Count(t => t.Details != null));

        var remaining = Stopwatch.StartNew();
        await service.LoadEarlierAsync(true, ct);
        remaining.Stop();
        var month = service.Snapshot;
        Console.WriteLine($"Remaining month index {remaining.ElapsedMilliseconds} ms. {month.Threads.Count} rows " +
            $"including {month.Threads.Count(t => t.Section == InboxSection.Inbox)} unread. " +
            $"{counter.Pages} REST and {counter.Graph} GraphQL requests total.");
        Assert.IsNull(month.RefreshError);
        Assert.AreEqual(initialQueries, counter.Graph, "Fetching older summaries should not fetch conversation details.");
        Assert.IsTrue(month.CoversRange);
        Assert.IsTrue(month.Threads.All(t => bounds.Contains(t.LastActivityAt)));

        if (viewport.Length < 2) return;
        var other = viewport.First(t => t.Id != thread.Id);
        await service.GetTimelineAsync(other, null, ct);
        var before = (counter.Pages, counter.Graph);
        var revisit = Stopwatch.StartNew();
        var firstView = service.GetCachedConversation(thread);
        var secondView = service.GetCachedConversation(other);
        revisit.Stop();
        Assert.IsNotNull(firstView);
        Assert.IsNotNull(secondView);
        Assert.IsTrue(service.GetTimelineAsync(thread, null, ct).IsCompletedSuccessfully);
        Assert.IsTrue(service.GetTimelineAsync(other, null, ct).IsCompletedSuccessfully);
        Assert.AreEqual(before, (counter.Pages, counter.Graph));
        Console.WriteLine($"Two cached conversation lookups {revisit.Elapsed.TotalMilliseconds:F2} ms. Zero network requests.");
    }
}
