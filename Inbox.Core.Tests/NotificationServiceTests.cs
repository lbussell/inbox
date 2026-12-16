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
        string type = "Issue", string repository = "example/project", int hour = 12) =>
        new
        {
            id, repository = new { full_name = repository }, unread, reason = "mention",
            updated_at = $"2026-12-15T{hour}:00:00Z", last_read_at = "2026-12-14T10:00:00Z",
            subject = new { type, title = $"Item {number}", url = $"https://api.github.com/repos/{repository}/issues/{number}" },
        };

    private static HttpResponseMessage Page(params object[] notifications) => Json(JsonSerializer.Serialize(notifications));

    private static bool Done(HttpRequestMessage request) => request.RequestUri!.Query.Contains("is_done=true");

    private static HttpResponseMessage Details(bool newComment = false) =>
        Json(newComment
            ? """{"data":{"r0":{"s1":{"state":"OPEN","comments":{"totalCount":2,"nodes":[{"createdAt":"2026-12-14T01:00:00Z"},{"createdAt":"2026-12-15T12:30:00Z"}]}}}}}"""
            : """{"data":{"r0":{"s1":{"state":"OPEN","comments":{"totalCount":1,"nodes":[]}},"s2":{"state":"CLOSED","stateReason":"NOT_PLANNED"},"s3":{"state":"OPEN"}}}}""");

    private static GitHubNotificationService Service(Transport transport) =>
        new(_ => Task.FromResult(Token), () => transport);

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

            var first = Page(Notice(1), Notice(4, id: "44", type: "Release"),
                Notice(5, id: "55", type: "Discussion"), Notice(6, id: "invalid/number"),
                Notice(7, id: "77", repository: "bad/owner/extra"));
            first.Headers.Add("Link", "<https://api.github.com/notifications?page=2>; rel=\"next\"");
            first.Headers.Add("X-Poll-Interval", "120");
            return Task.FromResult(first);
        });
        using var service = Service(transport);
        await service.RefreshAsync(false, Ct);

        var snapshot = service.Snapshot;
        Assert.IsNull(snapshot.RefreshError);
        Assert.IsTrue(snapshot.HasLoadedAllPages);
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
            ? Task.FromResult(Token) : throw new InvalidOperationException("Sign in with gh auth login."), () => transport);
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
        service.Changed += () => { if (service.Snapshot.HasLoadedAllPages) loaded.TrySetResult(); };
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
        service.Changed += () => { if (service.Snapshot.HasLoadedAllPages) listed.TrySetResult(); };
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
        var timeline = await service.GetTimelineAsync(thread, null, Ct);
        Assert.AreEqual("Description", timeline.Events.Single().Body);
        var selected = service.Snapshot.Threads.Single();
        Assert.AreEqual("Renamed PR", selected.Title);
        Assert.AreEqual(SubjectState.Draft, selected.State);
        Assert.AreEqual("Checks failed", selected.Summary);
        Assert.AreEqual(InboxSection.Inbox, selected.Section);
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
        Assert.AreEqual(1, queries.Count(q => q.Contains("InboxReviewComments")));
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
