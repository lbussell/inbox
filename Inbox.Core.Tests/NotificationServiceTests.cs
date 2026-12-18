using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Inbox.Models;
using Inbox.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class NotificationServiceTests
{
    private const string ThreadId = "28082318730";
    private const string Token = "test-only";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    // Exercise the actual Octokit pipeline, including HTTP verbs and auth headers.
    // No tests in this class contact GitHub or invoke the GitHub CLI.
    private sealed class Transport(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        public ConcurrentQueue<(HttpMethod Method, Uri Uri)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.IsNotNull(request.RequestUri);
            Assert.AreEqual("api.github.com", request.RequestUri.Host);
            Assert.AreEqual(Token, request.Headers.Authorization?.Parameter);
            Requests.Enqueue((request.Method, request.RequestUri));
            return reply(request);
        }
    }

    private static HttpResponseMessage Json(string content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

    private static object Notice(int number, bool unread = true, string id = ThreadId,
        string type = "Issue", string repository = "example/project", int hour = 12, string? updated = null) =>
        new
        {
            id, repository = new { full_name = repository }, unread, reason = "mention",
            updated_at = updated ?? $"2026-12-15T{hour}:00:00Z", last_read_at = "2026-12-14T10:00:00Z",
            subject = new { type, title = $"Item {number}", url = $"https://api.github.com/repos/{repository}/issues/{number}" },
        };

    private static HttpResponseMessage Page(params object[] notifications) => Json(JsonSerializer.Serialize(notifications));

    private static HttpResponseMessage WithNext(HttpResponseMessage page, int next)
    {
        page.Headers.Add("Link", $"<https://api.github.com/notifications?page={next}>; rel=\"next\"");
        return page;
    }

    private static bool Done(HttpRequestMessage request) => request.RequestUri!.Query.Contains("is_done=true");

    private static HttpResponseMessage Details(bool newComment = false) =>
        Json(newComment
            ? """{"data":{"r0":{"s1":{"state":"OPEN","comments":{"totalCount":2,"nodes":[{"createdAt":"2026-12-14T01:00:00Z"},{"createdAt":"2026-12-15T12:30:00Z"}]}}}}}"""
            : """{"data":{"r0":{"s1":{"state":"OPEN","comments":{"totalCount":1,"nodes":[]}},"s2":{"state":"CLOSED","stateReason":"NOT_PLANNED"},"s3":{"state":"OPEN"}}}}""");

    private static GitHubNotificationService Service(Transport transport, Clock? clock = null) =>
        new(_ => Task.FromResult(Token), () => transport, clock ?? new Clock());

    [TestMethod]
    public async Task DateWindowIsSentToBothFeedsAndBoundsAreEnforcedLocally()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            Assert.Contains("since=2026-12-14T23:59:59Z", query);
            Assert.Contains("before=2026-12-16T00:00:00Z", query);
            return Task.FromResult(Done(request) ? Page() : Page(
                Notice(1, updated: "2026-12-15T00:00:00Z"),
                Notice(2, id: "2", updated: "2026-12-14T23:59:59Z"),
                Notice(3, id: "3", updated: "2026-12-16T00:00:00Z")));
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.AreEqual(1, service.Snapshot.Threads.Single().Number);
        Assert.AreEqual(2, transport.Requests.Count(r => r.Method == HttpMethod.Get));
    }

    [TestMethod]
    public async Task LateResponsesFromTheOldRangeCannotOverwriteANewerSelection()
    {
        var oldPage = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (Done(request)) return Task.FromResult(Page());
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            return query.Contains("since=2026-12-14") ? Task.FromResult(Page(Notice(1))) : oldPage.Task;
        });
        using var service = Service(transport);
        var slow = service.RefreshAsync(false, Ct, new NotificationRange(Period.Yesterday));
        await service.RefreshAsync(false, Ct, new NotificationRange(Period.Today));
        Assert.AreEqual(1, service.Snapshot.Threads.Single().Number);
        oldPage.SetResult(Page(Notice(2, id: "2")));
        await slow;
        Assert.AreEqual(1, service.Snapshot.Threads.Single().Number);
        Assert.IsFalse(service.Snapshot.IsRefreshing);
    }

    [TestMethod]
    public async Task InitialStatusWorkIsBoundedAndRepeatedVisibleRowsUseOneLookup()
    {
        var items = Enumerable.Range(1, 50).Select(n => Notice(n, id: n.ToString())).ToArray();
        var calls = new List<string>();
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get) return Done(request) ? Page() : Page(items);
            var query = await request.Content!.ReadAsStringAsync();
            calls.Add(query);
            return calls.Count == 1 ? Details() : Json("""{"data":{"r0":{"s35":{"state":"CLOSED"}}}}""");
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.HasCount(50, service.Snapshot.Threads);
        Assert.HasCount(1, calls);
        Assert.Contains("s12:", calls[0]);
        Assert.DoesNotContain("s13:", calls[0]);
        var target = service.Snapshot.Threads.Single(t => t.Number == 35);
        Assert.AreEqual("Loading state…", target.StateLabel);
        await service.EnsureDetailsAsync([target, target], Ct);
        await service.EnsureDetailsAsync([target], Ct);
        Assert.HasCount(2, calls);
        Assert.Contains("s35:", calls[1]);
        Assert.DoesNotContain("s34:", calls[1]);
        Assert.AreEqual(SubjectState.Completed, service.Snapshot.Threads.Single(t => t.Id == target.Id).State);
        Assert.AreEqual(0, service.Snapshot.PendingDetails);
    }

    [TestMethod]
    public async Task VisibleRowRetriesASharedLookupWhenItsFilterIsCancelled()
    {
        var items = Enumerable.Range(1, 13).Select(n => Notice(n, id: n.ToString())).ToArray();
        var lookup = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Get) return Task.FromResult(Done(request) ? Page() : Page(items));
            switch (++attempts)
            {
                case 1: return Task.FromResult(Details());
                case 2:
                    started.SetResult();
                    return lookup.Task;
                default: return Task.FromResult(Json("""{"data":{"r0":{"s13":{"state":"OPEN"}}}}"""));
            }
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var target = service.Snapshot.Threads.Single(t => t.Number == 13);
        using var cancel = new CancellationTokenSource();
        var details = service.EnsureDetailsAsync([target], cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var visible = service.EnsureDetailsAsync([target], Ct);
        Assert.IsFalse(visible.IsCompleted);
        cancel.Cancel();
        lookup.SetResult(Json("""{"data":{"r0":null}}"""));
        await Assert.ThrowsAsync<OperationCanceledException>(() => details);
        await visible.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(0, service.Snapshot.PendingDetails);
        Assert.AreEqual(3, attempts);
        Assert.AreEqual(SubjectState.Open, service.Snapshot.Threads.Single(t => t.Number == 13).State);
        Assert.IsNull(service.Snapshot.RefreshError);
    }

    [TestMethod]
    public async Task VisibleRowsJumpAheadOfABroadFilterWithoutBeingFetchedTwice()
    {
        var items = Enumerable.Range(1, 63).Select(n => Notice(n, id: n.ToString())).ToArray();
        var filtering = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                if (Done(request)) return Page();
                if (request.RequestUri!.Query.Contains("page=2")) return Page(items[50..]);
                return WithNext(Page(items[..50]), 2);
            }
            var query = await request.Content!.ReadAsStringAsync();
            if (query.Contains("s13:"))
            {
                filtering.TrySetResult();
                return await slow.Task;
            }
            return query.Contains("s63:") ? Json("""{"data":{"r0":{"s63":{"state":"OPEN"}}}}""") : Details();
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        var candidates = service.Snapshot.Threads;
        var filter = service.EnsureDetailsAsync(candidates, Ct);
        await filtering.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(50, service.Snapshot.PendingDetails);
        var visible = candidates.Single(t => t.Number == 63);
        await service.EnsureDetailsAsync([visible], Ct).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(SubjectState.Open, service.Snapshot.Threads.Single(t => t.Number == 63).State);
        slow.SetResult(Details());
        await filter.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(3, transport.Requests.Count(r => r.Method == HttpMethod.Post));
        Assert.AreEqual(0, service.Snapshot.PendingDetails);
    }

    [TestMethod]
    public async Task TodayRollsAtMidnightAndAHistoricalViewDoesNotPollTheWholePeriod()
    {
        var clock = new Clock();
        var transport = new Transport(request => Task.FromResult(request.Method == HttpMethod.Post
            ? Details() : Done(request) ? Page() : Page(Notice(1))));
        using var service = Service(transport, clock);
        var today = new NotificationRange(Period.Today);
        await service.RefreshAsync(false, Ct, today);
        Assert.HasCount(1, service.Snapshot.Threads);
        clock.Now = clock.Now.AddDays(1);
        await service.RefreshAsync(true, Ct, today);
        Assert.IsEmpty(service.Snapshot.Threads);
        var yesterday = new NotificationRange(Period.Yesterday);
        await service.RefreshAsync(false, Ct, yesterday);
        Assert.HasCount(1, service.Snapshot.Threads);
        var before = transport.Requests.Count;
        await service.RefreshAsync(true, Ct, yesterday);
        Assert.HasCount(before, transport.Requests);
    }

    [TestMethod]
    public async Task OlderDatesAreLazyDisjointAndSearchCanFinishTheRangeWithoutRefetchingToday()
    {
        var transport = new Transport(request => Task.FromResult(request.Method == HttpMethod.Post
            ? Details() : Done(request) ? Page() : Page(
                Notice(1),
                Notice(2, id: "2", updated: "2026-12-14T10:00:00Z"),
                Notice(3, id: "3", updated: "2026-11-16T00:00:00Z"),
                Notice(4, id: "4", updated: "2026-11-15T23:59:59Z"))));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.AreEqual(1, service.Snapshot.Threads.Single().Number);
        Assert.IsTrue(service.Snapshot.Active.HasEarlier);
        Assert.IsFalse(service.Snapshot.Active.CoversRange);
        Assert.AreEqual(new DateOnly(2026, 12, 15), service.Snapshot.Active.IndexedFrom);

        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        Assert.HasCount(2, service.Snapshot.Threads);
        Assert.IsTrue(service.Snapshot.Active.HasEarlier);
        Assert.AreEqual(new DateOnly(2026, 12, 14), service.Snapshot.Active.IndexedFrom);
        await service.LoadEarlierAsync(InboxSection.Inbox, true, Ct);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
        Assert.AreEqual(new DateOnly(2026, 11, 16), service.Snapshot.Active.IndexedFrom);
        Assert.HasCount(3, service.Snapshot.Threads);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        var queries = transport.Requests.Where(r => r.Method == HttpMethod.Get && r.Uri.Query.Contains("is_done=false"))
            .Select(r => Uri.UnescapeDataString(r.Uri.Query)).ToArray();
        Assert.HasCount(3, queries);
        Assert.Contains("since=2026-12-14T23:59:59Z", queries[0]);
        Assert.Contains("before=2026-12-15T00:00:00Z", queries[1]);
        Assert.Contains("since=2026-12-13T23:59:59Z", queries[1]);
        Assert.Contains("before=2026-12-14T00:00:00Z", queries[2]);
        Assert.Contains("since=2026-11-15T23:59:59Z", queries[2]);
        Assert.AreEqual(1, transport.Requests.Count(r => r.Method == HttpMethod.Post));
        await service.RefreshAsync(false, Ct);
        Assert.HasCount(3, service.Snapshot.Threads);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
    }

    [TestMethod]
    public async Task OlderPagesCanCarryRecentUpdatesWithoutLosingOrDuplicatingThreads()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (Done(request)) return Task.FromResult(Page());
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            if (query.Contains("since=2026-12-14")) return Task.FromResult(Page(Notice(1)));
            return Task.FromResult(Page(
                Notice(1),
                Notice(2, id: "2", updated: "2026-12-15T03:12:00Z"),
                Notice(3, id: "3", updated: "2026-12-14T23:00:00Z"),
                Notice(4, id: "4", updated: "2026-12-16T00:00:00Z")));
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.HasCount(1, service.Snapshot.Threads);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        var split = service.Snapshot.Threads;
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, split.Select(t => t.Number).ToArray());
        var sorted = ThreadSearch.Filter(split, InboxSection.Inbox, ThreadFilters.Empty);
        var groups = ThreadGroup.ByDate(sorted, new DateOnly(2026, 12, 15), DayOfWeek.Monday, TimeZoneInfo.Utc);
        Assert.HasCount(2, groups.Single(g => g.Group == DateGroup.Today).Threads);
        Assert.AreEqual(3, groups.Single(g => g.Group == DateGroup.Yesterday).Threads.Single().Number);

        await service.RefreshAsync(false, Ct);
        CollectionAssert.AreEquivalent(split.Select(t => t.Key).ToArray(),
            service.Snapshot.Threads.Select(t => t.Key).ToArray());
        await service.RefreshAsync(false, Ct, new NotificationRange(Period.Yesterday));
        Assert.AreEqual(3, service.Snapshot.Threads.Single().Number);
        Assert.IsNull(service.Snapshot.RefreshError);
    }

    [TestMethod]
    public async Task LargeDayStopsAfterOnePagePerFeedAndResumesAcrossPolls()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            if (query.Contains("since=2026-12-15T11:58:59Z")) return Task.FromResult(Page());
            var page = query.Contains("&page=2") ? 2 : query.Contains("&page=3") ? 3 : 1;
            var number = page + (Done(request) ? 10 : 0);
            var result = Page(Notice(number, id: number.ToString()));
            return Task.FromResult(page < (Done(request) ? 2 : 3) ? WithNext(result, page + 1) : result);
        });
        using var service = Service(transport);
        var range = new NotificationRange(Period.Today);
        await service.RefreshAsync(false, Ct, range);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.HasCount(2, service.Snapshot.Threads);
        Assert.HasCount(2, transport.Requests.Where(r => r.Method == HttpMethod.Get).ToArray());
        Assert.HasCount(1, transport.Requests.Where(r => r.Method == HttpMethod.Post).ToArray());
        Assert.IsTrue(service.Snapshot.Active.HasEarlier);
        Assert.IsFalse(service.Snapshot.Active.CoversRange);
        Assert.IsNull(service.Snapshot.Active.IndexedFrom);

        await service.RefreshAsync(true, Ct, range);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.IsTrue(service.Snapshot.Active.HasEarlier);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        Assert.HasCount(3, service.Snapshot.Threads);
        Assert.IsTrue(service.Snapshot.Done.HasEarlier);
        await service.LoadEarlierAsync(InboxSection.Done, false, Ct);
        Assert.HasCount(4, service.Snapshot.Threads);
        Assert.IsTrue(service.Snapshot.Done.CoversRange);
        Assert.IsFalse(service.Snapshot.Active.CoversRange);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3, 11, 12 }, service.Snapshot.Threads.Select(t => t.Number).ToArray());
        Assert.HasCount(7, transport.Requests.Where(r => r.Method == HttpMethod.Get).ToArray());
        Assert.HasCount(1, transport.Requests.Where(r => r.Method == HttpMethod.Post).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PagingDoesNotUndoReadOrSkipAThreadWhenAnotherMovesToDone(bool moveDuringRequest)
    {
        var moved = false;
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (request.Method == HttpMethod.Patch) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ResetContent));
            if (request.Method == HttpMethod.Delete)
            {
                moved = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (Done(request)) return Task.FromResult(Page());
            var second = request.RequestUri!.Query.Contains("&page=2");
            if (second && !moved)
            {
                requested.TrySetResult();
                return delayed.Task;
            }
            var numbers = Enumerable.Range(1, 52).Where(n => n != 1 || !moved);
            // GitHub repeats a stale copy of the read item and shifts #51
            // onto page one as soon as #1 leaves the active feed.
            var rows = numbers.Skip(second ? 50 : 0).Take(50).Select(n => Notice(n, id: n.ToString()));
            var response = Page(rows.ToArray());
            return Task.FromResult(second ? response : WithNext(response, 2));
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct, new NotificationRange(Period.Today));
        var initial = service.Snapshot.Threads;
        Assert.AreEqual(1, await service.MoveAsync([initial.Single(t => t.Number == 2)], InboxSection.Read, Ct));
        var paging = moveDuringRequest ? service.LoadEarlierAsync(InboxSection.Inbox, true, Ct) : null;
        if (moveDuringRequest) await requested.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(1, await service.MoveAsync([initial.Single(t => t.Number == 1)], InboxSection.Done, Ct));
        if (moveDuringRequest) delayed.SetResult(Page(Notice(52, id: "52")));
        await (paging ?? service.LoadEarlierAsync(InboxSection.Inbox, true, Ct));
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
        var final = service.Snapshot.Threads;
        CollectionAssert.AreEquivalent(Enumerable.Range(1, 52).ToArray(), final.Select(t => t.Number).ToArray());
        Assert.AreEqual(1, final.Single(t => t.Section == InboxSection.Done).Number);
        Assert.AreEqual(2, final.Single(t => t.Section == InboxSection.Read).Number);
    }

    [TestMethod]
    public async Task EmptyDoneCanReachYesterdayWhileTodayStillHasUnreadPages()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (!Done(request)) return Task.FromResult(WithNext(Page(Notice(1)), 2));
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            return Task.FromResult(query.Contains("before=2026-12-15T00:00:00Z")
                ? Page(Notice(9, false, "9", updated: "2026-12-14T12:00:00Z")) : Page());
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var active = service.Snapshot.Active;
        Assert.IsFalse(active.HasLoadedAllPages);
        Assert.IsTrue(service.Snapshot.Done.HasLoadedAllPages);
        await service.LoadEarlierAsync(InboxSection.Done, false, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.AreEqual(9, service.Snapshot.Threads.Single(t => t.Section == InboxSection.Done).Number);
        Assert.AreEqual(new DateOnly(2026, 12, 14), service.Snapshot.Done.IndexedFrom);
        Assert.AreEqual(active, service.Snapshot.Progress(InboxSection.Read));
        Assert.AreEqual(1, transport.Requests.Count(r => r.Uri.Query.Contains("is_done=false")));
    }

    [TestMethod]
    public async Task CompletingSearchFinishesAPartialDayThenVisitsOlderDatesOnce()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (Done(request)) return Task.FromResult(Page());
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            if (query.Contains("before=2026-12-15T00:00:00Z"))
                return Task.FromResult(Page(Notice(3, id: "3", updated: "2026-11-20T13:00:00Z")));
            return Task.FromResult(query.Contains("&page=2")
                ? Page(Notice(2, id: "2")) : WithNext(Page(Notice(1)), 2));
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.HasCount(1, service.Snapshot.Threads);
        await service.LoadEarlierAsync(InboxSection.Inbox, true, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
        Assert.HasCount(3, service.Snapshot.Threads);
        Assert.HasCount(4, transport.Requests.Where(r => r.Method == HttpMethod.Get).ToArray());
        Assert.AreEqual(1, transport.Requests.Count(r => r.Uri.Query.Contains("is_done=true")));
        Assert.HasCount(1, transport.Requests.Where(r => r.Method == HttpMethod.Post).ToArray());
    }

    [TestMethod]
    public async Task ClearingSearchKeepsCompletedPagesAndResumesOnlyTheUnfinishedFeed()
    {
        using var search = new CancellationTokenSource();
        var pages = new List<int>();
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            if (Done(request)) return Task.FromResult(Page());
            var query = request.RequestUri!.Query;
            var number = query.Contains("&page=3") ? 3 : query.Contains("&page=2") ? 2 : 1;
            pages.Add(number);
            if (number == 3 && !search.IsCancellationRequested) search.Cancel();
            var response = Page(Notice(number, id: number.ToString()));
            return Task.FromResult(number < 3 ? WithNext(response, number + 1) : response);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct, new NotificationRange(Period.Today));
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.LoadEarlierAsync(InboxSection.Inbox, true, search.Token));
        Assert.IsFalse(service.Snapshot.IsRefreshing);
        Assert.IsTrue(service.Snapshot.Active.HasEarlier);
        Assert.HasCount(2, service.Snapshot.Threads);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.IsTrue(service.Snapshot.Active.CoversRange);
        Assert.HasCount(3, service.Snapshot.Threads);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 3 }, pages);
        Assert.AreEqual(1, transport.Requests.Count(r => r.Uri.Query.Contains("is_done=true")));
    }

    [TestMethod]
    public async Task PaginatesBothSectionsAndIgnoresUnsupportedOrDuplicateSubjects()
    {
        var transport = new Transport(request =>
        {
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details());
            var query = request.RequestUri!.Query;
            Assert.Contains("all=true", query);
            if (Done(request)) return Task.FromResult(Page(Notice(3, false, "33")));
            if (query.Contains("page=2")) return Task.FromResult(Page(Notice(1), Notice(2, false, "22")));

            var first = WithNext(Page(Notice(1), Notice(4, id: "44", type: "Release"),
                Notice(5, id: "55", type: "Discussion"), Notice(6, id: "invalid/number"),
                Notice(7, id: "77", repository: "bad/owner/extra")), 2);
            first.Headers.Add("X-Poll-Interval", "120");
            return Task.FromResult(first);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.IsFalse(service.Snapshot.Active.HasLoadedAllPages);
        Assert.HasCount(2, service.Snapshot.Threads);
        await service.LoadEarlierAsync(InboxSection.Inbox, false, Ct);

        await service.EnsureDetailsAsync(service.Snapshot.Threads, Ct);
        var snapshot = service.Snapshot;
        Assert.IsNull(snapshot.RefreshError);
        Assert.IsTrue(snapshot.Active.HasLoadedAllPages);
        Assert.AreEqual(TimeSpan.FromMinutes(2), snapshot.PollInterval);
        Assert.AreEqual(0, snapshot.PendingDetails);
        Assert.HasCount(3, snapshot.Threads);
        Assert.AreEqual(InboxSection.Inbox, snapshot.Threads.Single(t => t.Number == 1).Section);
        Assert.AreEqual(InboxSection.Read, snapshot.Threads.Single(t => t.Number == 2).Section);
        Assert.AreEqual(InboxSection.Done, snapshot.Threads.Single(t => t.Number == 3).Section);
        Assert.AreEqual(SubjectState.NotPlanned, snapshot.Threads.Single(t => t.Number == 2).State);
        Assert.HasCount(3, transport.Requests.Where(r => r.Method == HttpMethod.Get).ToArray());
    }

    [TestMethod]
    public async Task ReadDoneAndNewActivityUseTheSameLongThreadIdAndRestoreOnlyOneRow()
    {
        var returned = false;
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "PATCH" => new HttpResponseMessage(HttpStatusCode.ResetContent),
            "DELETE" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "POST" => Details(returned),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith($"/{ThreadId}") => Json(JsonSerializer.Serialize(Notice(1, false))),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, hour: returned ? 13 : 12)),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        var original = service.Snapshot.Threads.Single();
        await service.MoveAsync([original], InboxSection.Read, Ct);
        Assert.AreEqual(InboxSection.Read, service.Snapshot.Threads.Single().Section);
        await service.MoveAsync(service.Snapshot.Threads, InboxSection.Done, Ct);
        var done = service.Snapshot.Threads.Single();
        Assert.AreEqual(InboxSection.Done, done.Section);
        Assert.IsNull(done.NewActivity);

        returned = true;
        await service.RefreshAsync(true, Ct);
        var current = service.Snapshot.Threads.Single();
        Assert.AreEqual(InboxSection.Inbox, current.Section);
        Assert.AreEqual("1 new comment", current.Summary);
        Assert.IsTrue(transport.Requests.Any(r => r.Uri.Query.Contains("since=")));

        // A stale bulk selection must never hide the newer revision.
        Assert.AreEqual(0, await service.MoveAsync([done], InboxSection.Done, Ct));
        Assert.AreSame(current, service.Snapshot.Threads.Single());
        var writes = transport.Requests.Where(r => r.Method == HttpMethod.Patch || r.Method == HttpMethod.Delete).ToArray();
        Assert.HasCount(2, writes);
        Assert.AreEqual(HttpMethod.Patch, writes[0].Method);
        Assert.AreEqual(HttpMethod.Delete, writes[1].Method);
        Assert.IsTrue(writes.All(r => r.Uri.AbsolutePath == $"/notifications/threads/{ThreadId}"));
    }

    [TestMethod]
    public async Task ReadCoversActivityAfterTheNotificationAndBeforeTheClick()
    {
        var clock = new Clock();
        var returned = false;
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "PATCH" => new HttpResponseMessage(HttpStatusCode.ResetContent),
            "POST" => Details(returned),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, hour: returned ? 13 : 12)),
        }));
        using var service = Service(transport, clock);
        await service.RefreshAsync(false, Ct);
        var first = service.Snapshot.Threads.Single();
        var comment = new ActivityEvent("seen", ActivityKind.Comment, "dev",
            first.LastActivityAt.AddMinutes(10), "commented", "");
        Assert.IsTrue(first.IsNewActivity(comment));

        clock.Now = first.LastActivityAt.AddMinutes(20);
        var clicked = clock.Now;
        Assert.AreEqual(1, await service.MoveAsync([first], InboxSection.Read, Ct));
        Assert.AreEqual(clicked, service.Snapshot.Threads.Single().LastReadAt);
        returned = true;
        clock.Now = first.LastActivityAt.AddHours(1);
        await service.RefreshAsync(true, Ct);
        var current = service.Snapshot.Threads.Single();
        Assert.AreEqual(InboxSection.Inbox, current.Section);
        Assert.AreEqual(clicked, current.LastReadAt);
        Assert.IsFalse(current.IsNewThread);
        Assert.IsFalse(current.IsNewActivity(comment));
        Assert.IsTrue(current.IsNewActivity(comment with { Timestamp = clicked.AddSeconds(1) }));
        Assert.AreEqual("1 new comment", current.Summary);
    }

    [TestMethod]
    public async Task PartialBulkFailureKeepsSuccessfulMovesAndLeavesTheRestInRead()
    {
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(),
            "DELETE" when request.RequestUri!.AbsolutePath.EndsWith("/11") => new HttpResponseMessage(HttpStatusCode.NoContent),
            "DELETE" => Json("""{"message":"Not found"}""", HttpStatusCode.NotFound),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/11") => Json(JsonSerializer.Serialize(Notice(1, false, "11"))),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/22") => Json(JsonSerializer.Serialize(Notice(2, false, "22"))),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, false, "11"), Notice(2, false, "22"), Notice(3, false, "33")),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.MoveAsync(service.Snapshot.Threads, InboxSection.Done, Ct));
        Assert.AreEqual(0, service.Snapshot.PendingMoves);
        Assert.AreEqual("11", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Done).Id);
        Assert.AreEqual(2, service.Snapshot.Threads.Count(t => t.Section == InboxSection.Read));
        Assert.AreEqual(2, transport.Requests.Count(r => r.Method == HttpMethod.Delete));
    }

    [TestMethod]
    public async Task ReadItemWithNewRemoteActivityIsExcludedFromBulkDone()
    {
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(),
            "DELETE" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/11") => Json(JsonSerializer.Serialize(Notice(1, false, "11"))),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/22") => Json(JsonSerializer.Serialize(Notice(2, true, "22", hour: 13))),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, false, "11"), Notice(2, false, "22")),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var moved = await service.MoveAsync(service.Snapshot.Threads, InboxSection.Done, Ct);
        Assert.AreEqual(1, moved);
        var write = transport.Requests.Single(r => r.Method == HttpMethod.Delete);
        Assert.AreEqual("/notifications/threads/11", write.Uri.AbsolutePath);
        Assert.AreEqual("22", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Inbox).Id);
        Assert.IsNotNull(service.Snapshot.Threads.Single(t => t.Id == "22").NewActivity);
    }

    [TestMethod]
    public async Task PollDuringReadRecheckPreventsAnOutdatedWrite()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recheck = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = false;
        var transport = new Transport(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/11"))
            {
                started.TrySetResult();
                return recheck.Task;
            }
            if (request.Method == HttpMethod.Post) return Task.FromResult(Details(updated));
            return Task.FromResult(Done(request) ? Page() : Page(Notice(1, updated, "11", hour: updated ? 13 : 12)));
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var move = service.MoveAsync(service.Snapshot.Threads, InboxSection.Done, Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        updated = true;
        await service.RefreshAsync(true, Ct);
        recheck.SetResult(Json(JsonSerializer.Serialize(Notice(1, false, "11"))));
        Assert.AreEqual(0, await move);
        Assert.IsFalse(transport.Requests.Any(r => r.Method == HttpMethod.Delete));
        Assert.AreEqual("1 new comment", service.Snapshot.Threads.Single().Summary);
    }

    [TestMethod]
    public async Task SingleFilteredReadMatchWithNewActivityIsNotDismissed()
    {
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(true),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/11") =>
                Json(JsonSerializer.Serialize(Notice(1, true, "11", hour: 13))),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, false, "11"), Notice(2, false, "22")),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var matches = ThreadSearch.Filter(service.Snapshot.Threads, InboxSection.Read, new ThreadFilters(Query: "#1"));
        Assert.HasCount(1, matches);
        Assert.AreEqual(0, await service.MoveAsync(matches, InboxSection.Done, Ct));
        Assert.AreEqual("1 new comment", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Inbox).Summary);
        Assert.AreEqual("22", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Read).Id);
        Assert.IsFalse(transport.Requests.Any(r => r.Method == HttpMethod.Delete));
    }

    [TestMethod]
    public async Task SignOutClearsPriorAccountAndBlocksQueuedActions()
    {
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(),
            _ when Done(request) => Page(),
            _ => Page(Notice(1)),
        }));
        var signedIn = true;
        using var service = new GitHubNotificationService(_ => signedIn
            ? Task.FromResult(Token) : throw new InvalidOperationException("Sign in with gh auth login."), () => transport, new Clock());
        await service.RefreshAsync(false, Ct);
        var prior = service.Snapshot.Threads;
        Assert.HasCount(1, prior);
        signedIn = false;
        await service.RefreshAsync(true, Ct);
        Assert.IsEmpty(service.Snapshot.Threads);
        Assert.IsNotNull(service.Snapshot.RefreshError);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.MoveAsync(prior, InboxSection.Done, Ct));
        Assert.AreEqual(0, service.Snapshot.PendingMoves);
        Assert.IsFalse(transport.Requests.Any(r => r.Method == HttpMethod.Delete));
    }

    [TestMethod]
    public async Task SlowDetailsDoNotBlockMembershipOrUndoAMove()
    {
        var details = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport(request => request.Method.Method switch
        {
            "POST" => details.Task,
            "PATCH" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ResetContent)),
            _ => Task.FromResult(Done(request) ? Page() : Page(Notice(1))),
        });
        using var service = Service(transport);
        service.Changed += () => { if (service.Snapshot.Active.HasLoadedAllPages) loaded.TrySetResult(); };
        var refresh = service.RefreshAsync(false, Ct);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(1, service.Snapshot.PendingDetails);
        await service.MoveAsync(service.Snapshot.Threads, InboxSection.Read, Ct);
        details.SetResult(Details());
        await refresh;
        Assert.AreEqual(InboxSection.Read, service.Snapshot.Threads.Single().Section);
        Assert.AreEqual(SubjectState.Open, service.Snapshot.Threads.Single().State);
        Assert.AreEqual(0, service.Snapshot.PendingDetails);
    }

    [TestMethod]
    public async Task ANewPollGetsPriorityAndALateResponseCannotReplaceFreshActivity()
    {
        var oldDetails = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = false;
        var transport = new Transport(request => request.Method.Method switch
        {
            "POST" when !updated => oldDetails.Task,
            "POST" => Task.FromResult(Details(true)),
            _ when Done(request) => Task.FromResult(Page()),
            _ => Task.FromResult(Page(Notice(1, unread: updated, hour: updated ? 13 : 12))),
        });
        using var service = Service(transport);
        service.Changed += () => { if (service.Snapshot.Active.HasLoadedAllPages) listed.TrySetResult(); };
        var first = service.RefreshAsync(false, Ct);
        await listed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(InboxSection.Read, service.Snapshot.Threads.Single().Section);

        updated = true;
        await service.RefreshAsync(true, Ct).WaitAsync(TimeSpan.FromSeconds(3));
        var fresh = service.Snapshot.Threads.Single();
        Assert.AreEqual(InboxSection.Inbox, fresh.Section);
        Assert.AreEqual("1 new comment", fresh.Summary);
        oldDetails.SetResult(Details());
        await first;
        Assert.AreSame(fresh, service.Snapshot.Threads.Single());
        Assert.AreEqual(0, service.Snapshot.PendingDetails);
    }

    [TestMethod]
    public async Task DelayedSidebarSummaryKeepsTheLoadedBranchDetailsWithoutExtraQueries()
    {
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sidebar = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get)
                return Done(request) ? Page() : Page(Notice(1, type: "PullRequest"));
            var query = await request.Content!.ReadAsStringAsync();
            if (query.Contains("InboxSubjects"))
            {
                requested.TrySetResult();
                Assert.Contains("timelineItems(last: 1,", query);
                Assert.Contains("comments { totalCount }", query);
                Assert.Contains("messageHeadline", query);
                Assert.DoesNotContain("avatarUrl", query);
                Assert.DoesNotContain("headRefName", query);
                Assert.DoesNotContain("additions", query);
                return await sidebar.Task;
            }
            Assert.Contains("headRefName", query);
            Assert.Contains("additions deletions", query);
            return Json("""
                {"data":{"repository":{"subject":{
                  "id":"pr","state":"OPEN","title":"Current","createdAt":"2026-12-14T14:00:00Z","body":"Description",
                  "headRefName":"dev/topic","baseRefName":"main","additions":12,"deletions":1,
                  "timelineItems":{"nodes":[]}
                }}}}
                """);
        });
        using var service = Service(transport);
        var refresh = service.RefreshAsync(false, Ct);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await service.GetTimelineAsync(service.Snapshot.Threads.Single(), null, Ct);
        sidebar.SetResult(Json("""
            {"data":{"r0":{"s1":{"state":"CLOSED","title":"Stale","timelineItems":{"nodes":[
              {"__typename":"PullRequestReview","state":"APPROVED","submittedAt":"2026-12-15T11:00:00Z",
               "author":{"login":"sam"},"comments":{"totalCount":2}}
            ]}}}}}
            """));
        await refresh;
        Assert.IsNull(service.Snapshot.RefreshError);
        var current = service.Snapshot.Threads.Single();
        Assert.AreEqual("sam approved with 2 comments", current.Summary);
        Assert.AreEqual("Current", current.Title);
        Assert.AreEqual(SubjectState.Open, current.State);
        Assert.AreEqual("dev/topic", current.Details?.Conversation?.Head?.Label);
        Assert.AreEqual(12, current.Details?.Conversation?.Additions);
        Assert.AreEqual(2, transport.Requests.Count(r => r.Method == HttpMethod.Post));
    }

    [TestMethod]
    public async Task AnOlderTimelineCannotReplaceANewerCommentPreview()
    {
        var transport = new Transport(async request =>
        {
            if (request.Method != HttpMethod.Post)
                return Done(request) ? Page() : Page(Notice(1));
            var query = await request.Content!.ReadAsStringAsync();
            if (query.Contains("InboxSubjects"))
                return Json("""
                    {"data":{"r0":{"s1":{"state":"OPEN","timelineItems":{"nodes":[
                      {"__typename":"IssueComment","createdAt":"2026-12-15T11:00:00Z",
                       "author":{"login":"sam"},"body":"Current comment"}
                    ]}}}}}
                    """);
            return Json("""
                {"data":{"repository":{"subject":{"id":"issue","state":"OPEN","title":"Current title",
                  "createdAt":"2026-12-14T14:00:00Z","body":"Description","timelineItems":{"nodes":[
                    {"__typename":"IssueComment","id":"old","createdAt":"2026-12-15T10:00:00Z",
                     "author":{"login":"alex"},"body":"Old comment"}
                  ]}}}}}
                """);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        await service.GetTimelineAsync(service.Snapshot.Threads.Single(), null, Ct);
        var current = service.Snapshot.Threads.Single();
        Assert.AreEqual("Current title", current.Title);
        Assert.AreEqual("sam: Current comment", current.FormatPreview(current.Preview?.Message));
    }

    [TestMethod]
    public async Task SelectingAnItemResolvesStateWhenTheBatchReturnedPartialData()
    {
        var transport = new Transport(async request =>
        {
            if (request.Method != HttpMethod.Post)
                return Done(request) ? Page() : Page(Notice(1, type: "PullRequest"));
            var query = await request.Content!.ReadAsStringAsync();
            if (query.Contains("InboxSubjects")) return Json("""{"data":{"r0":null},"errors":[{}]}""");
            Assert.Contains("pullRequest(number: 1)", query);
            Assert.Contains("statusCheckRollup", query);
            return Json("""
                {"data":{"repository":{"subject":{"state":"OPEN","isDraft":true,"id":"p",
                "createdAt":"2026-12-15T01:00:00Z","title":"Renamed PR","body":"Description","author":{"login":"dev"},
                "timelineItems":{"nodes":[]},
                "commits":{"nodes":[{"commit":{"statusCheckRollup":{"state":"FAILURE"}}}]}}}}}
                """);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var thread = service.Snapshot.Threads.Single();
        Assert.IsNull(thread.Details);
        Assert.AreEqual("State unavailable", thread.StateLabel);
        Assert.IsFalse(thread.NeedsDetails);
        await service.EnsureDetailsAsync([thread], Ct);
        Assert.AreEqual(1, transport.Requests.Count(r => r.Method == HttpMethod.Post));
        var timeline = await service.GetTimelineAsync(thread, null, Ct);
        Assert.AreEqual("Description", timeline.Events.Single().Body);
        var selected = service.Snapshot.Threads.Single();
        Assert.IsFalse(selected.DetailsUnavailable);
        Assert.AreEqual("Renamed PR", selected.Title);
        Assert.AreEqual(SubjectState.Draft, selected.State);
        Assert.AreEqual("Checks failed", selected.Summary);
        Assert.AreEqual(InboxSection.Inbox, selected.Section);
    }

    private static HttpResponseMessage Timeline(string body)
    {
        var subject = new
        {
            id = "subject-1", state = "OPEN", createdAt = "2026-12-14T01:00:00Z", body,
            timelineItems = new { nodes = Array.Empty<object>() },
        };
        return Json(JsonSerializer.Serialize(new { data = new { repository = new { subject } } }));
    }

    [TestMethod]
    public async Task ReturningToAConversationIsSynchronousUntilItChangesOrIsRefreshed()
    {
        var loads = 0;
        var hour = 12;
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get) return Done(request) ? Page() : Page(
                Notice(1, hour: hour), Notice(2, id: "22"));
            if (request.Method == HttpMethod.Patch) return new HttpResponseMessage(HttpStatusCode.ResetContent);
            var query = await request.Content!.ReadAsStringAsync();
            return query.Contains("InboxTimeline") ? Timeline($"Load {++loads}") : Details();
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        NotificationThread First() => service.Snapshot.Threads.Single(t => t.Number == 1);
        var first = First();
        var second = service.Snapshot.Threads.Single(t => t.Number == 2);
        Assert.IsNull(service.GetCachedConversation(first));
        var a = await service.GetTimelineAsync(first, null, Ct);
        var b = await service.GetTimelineAsync(second, null, Ct);
        await service.RefreshAsync(true, Ct);
        Assert.AreSame(a, service.GetCachedConversation(First()));
        Assert.AreSame(b, service.GetCachedConversation(second));
        var revisit = service.GetTimelineAsync(First(), null, Ct);
        Assert.IsTrue(revisit.IsCompletedSuccessfully);
        Assert.AreSame(a, await revisit);
        Assert.AreEqual(2, loads);
        await service.MoveAsync([First()], InboxSection.Read, Ct);
        Assert.AreSame(a, service.GetCachedConversation(First()));
        hour++;
        await service.RefreshAsync(true, Ct);
        Assert.IsNull(service.GetCachedConversation(First()));
        Assert.IsNull(service.GetCachedConversation(first));
        Assert.AreSame(b, service.GetCachedConversation(second));
        var changed = await service.GetTimelineAsync(First(), null, Ct);
        Assert.AreEqual("Load 3", changed.Events.Single().Body);
        await service.RefreshAsync(false, Ct);
        Assert.IsNull(service.GetCachedConversation(First()));
        Assert.IsNull(service.GetCachedConversation(second));
        Assert.AreEqual(1, service.Snapshot.ConversationRevision);
        await service.GetTimelineAsync(First(), null, Ct);
        Assert.AreEqual(4, loads);
    }

    [TestMethod]
    public async Task RapidReselectionSharesOneRequestAndOnlyCancelsTheOldWait()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loads = 0;
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get) return Done(request) ? Page() : Page(Notice(1));
            if (!(await request.Content!.ReadAsStringAsync()).Contains("InboxTimeline")) return Details();
            Interlocked.Increment(ref loads);
            started.TrySetResult();
            return await pending.Task;
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var item = service.Snapshot.Threads.Single();
        using var abandoned = new CancellationTokenSource();
        var request = service.GetTimelineAsync(item, null, abandoned.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        abandoned.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => request);
        Assert.IsNull(service.GetCachedConversation(item));
        var revisit = service.GetTimelineAsync(item, null, Ct);
        pending.SetResult(Timeline("One result"));
        var page = await revisit;
        Assert.AreSame(page, service.GetCachedConversation(item));
        Assert.AreEqual(1, loads);
    }

    [TestMethod]
    public async Task FailedConversationsAreRetriedAndSigningOutClearsPrivatePages()
    {
        var signedIn = true;
        var loads = 0;
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get) return Done(request) ? Page() : Page(Notice(1));
            if (!(await request.Content!.ReadAsStringAsync()).Contains("InboxTimeline")) return Details();
            if (++loads == 1) throw new HttpRequestException("offline");
            return Timeline("Private");
        });
        using var service = new GitHubNotificationService(_ => signedIn
            ? Task.FromResult(Token) : throw new InvalidOperationException("Signed out"), () => transport, new Clock());
        await service.RefreshAsync(false, Ct);
        var item = service.Snapshot.Threads.Single();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTimelineAsync(item, null, Ct));
        Assert.IsNull(service.GetCachedConversation(item));
        var loaded = await service.GetTimelineAsync(item, null, Ct);
        Assert.AreEqual(2, loads);
        Assert.AreSame(loaded, service.GetCachedConversation(item));
        var signedInRevision = service.Snapshot.ConversationRevision;
        signedIn = false;
        await service.RefreshAsync(true, Ct);
        Assert.IsNull(service.GetCachedConversation(item));
        signedIn = true;
        await service.RefreshAsync(false, Ct);
        Assert.IsNull(service.GetCachedConversation(item));
        Assert.AreNotEqual(signedInRevision, service.Snapshot.ConversationRevision);
    }

    [TestMethod]
    public async Task ConversationPagesIncludeOlderActivityAndAllInlineReviewComments()
    {
        var queries = new List<string>();
        var transport = new Transport(async request =>
        {
            if (request.Method == HttpMethod.Get)
                return Done(request) ? Page() : Page(Notice(1, type: "PullRequest"));
            var query = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()).RootElement.GetProperty("query").GetString()!;
            queries.Add(query);
            if (query.Contains("InboxSubjects")) return Details();
            if (query.Contains("InboxReviewComments"))
            {
                Assert.Contains("node(id: \"review\")", query);
                Assert.Contains("before: \"previous-comment\"", query);
                return Json("""
                    {"data":{"node":{"comments":{"nodes":[
                      {"id":"earlier","createdAt":"2025-05-02T00:00:00Z","body":"Earlier comment","path":"bar.cs"}
                    ],"pageInfo":{"hasPreviousPage":false}}}}}
                    """);
            }
            if (query.Contains("before: \"previous-event\""))
                return Json("""
                    {"data":{"repository":{"subject":{"timelineItems":{"nodes":[
                      {"__typename":"IssueComment","id":"old","createdAt":"2025-04-02T00:00:00Z","body":"Earlier event"}
                    ],"pageInfo":{"hasPreviousPage":false}}}}}}
                    """);
            Assert.Contains("pullRequest(number: 1)", query);
            Assert.Contains("title state", query);
            Assert.Contains("comments(last: 50)", query);
            return Json("""
                {"data":{"repository":{"subject":{"id":"pr","createdAt":"2025-01-01T00:00:00Z","title":"Current PR",
                "body":"Original body","state":"OPEN","timelineItems":{"nodes":[
                  {"__typename":"PullRequestReview","id":"review","submittedAt":"2025-05-03T00:00:00Z","state":"COMMENTED",
                   "comments":{"nodes":[{"id":"recent","createdAt":"2025-05-03T00:00:00Z","body":"New comment","path":"foo.cs"}],
                   "pageInfo":{"hasPreviousPage":true,"startCursor":"previous-comment"}}}
                ],"pageInfo":{"hasPreviousPage":true,"startCursor":"previous-event"}}}}}}
                """);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        var thread = service.Snapshot.Threads.Single();
        Assert.IsFalse(queries.Any(q => q.Contains("InboxTimeline")));
        var first = await service.GetTimelineAsync(thread, null, Ct);
        Assert.AreEqual("Current PR", service.Snapshot.Threads.Single().Title);
        Assert.AreEqual("Original body", first.Events[0].Body);
        Assert.AreEqual(2, first.Events.Count(e => e.Kind == ActivityKind.Comment));
        Assert.AreEqual("previous-event", first.EarlierCursor);
        var earlier = await service.GetTimelineAsync(thread, first.EarlierCursor, Ct);
        Assert.AreEqual("Earlier event", earlier.Events.Single().Body);
        Assert.IsNull(earlier.EarlierCursor);
        var restored = service.GetCachedConversation(thread);
        Assert.IsNotNull(restored);
        Assert.IsNull(restored.EarlierCursor);
        Assert.HasCount(first.Events.Count + 1, restored.Events);
        Assert.AreSame(earlier, await service.GetTimelineAsync(thread, first.EarlierCursor, Ct));
        Assert.AreEqual(1, queries.Count(q => q.Contains("InboxReviewComments")));
        Assert.AreEqual(2, queries.Count(q => q.Contains("InboxTimeline")));
    }

    [TestMethod]
    public async Task StopBulkActionPreservesCompletedWritesAndClearsPendingCount()
    {
        using var cancel = new CancellationTokenSource();
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(),
            "DELETE" => new HttpResponseMessage(HttpStatusCode.NoContent),
            "GET" when request.RequestUri!.AbsolutePath.EndsWith("/11") => Json(JsonSerializer.Serialize(Notice(1, false, "11"))),
            _ when Done(request) => Page(),
            _ => Page(Notice(1, false, "11"), Notice(2, false, "22")),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        service.Changed += () => { if (service.Snapshot.PendingMoves == 1) cancel.Cancel(); };
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.MoveAsync(service.Snapshot.Threads, InboxSection.Done, cancel.Token));
        Assert.AreEqual(0, service.Snapshot.PendingMoves);
        Assert.AreEqual("11", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Done).Id);
        Assert.AreEqual("22", service.Snapshot.Threads.Single(t => t.Section == InboxSection.Read).Id);
        Assert.AreEqual(1, transport.Requests.Count(r => r.Method == HttpMethod.Delete));
    }

    [TestMethod]
    public async Task FailedRefreshRetainsPriorDataAndRetryReconcilesRemovals()
    {
        var phase = 0;
        var transport = new Transport(request => Task.FromResult(request.Method.Method switch
        {
            "POST" => Details(),
            _ when phase == 1 => throw new HttpRequestException("offline"),
            _ when phase == 2 || Done(request) => Page(),
            _ => Page(Notice(1)),
        }));
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);
        phase = 1;
        await service.RefreshAsync(true, Ct);
        Assert.IsNotNull(service.Snapshot.RefreshError);
        Assert.HasCount(1, service.Snapshot.Threads);
        Assert.IsFalse(service.Snapshot.IsRefreshing);
        phase = 2;
        await service.RefreshAsync(false, Ct);
        Assert.IsNull(service.Snapshot.RefreshError);
        Assert.IsEmpty(service.Snapshot.Threads);
    }
}
