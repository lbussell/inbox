using System.Text.Json;
using Inbox.Models;
using Inbox.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class ThreadTests
{
    private static readonly DateTimeOffset Time = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static NotificationThread Create(string id = "123", string repo = "org/project",
        ThreadKind kind = ThreadKind.Issue, SubjectState state = SubjectState.Open) =>
        new(id, repo, 42, kind, "Fix pagination", Time, null, InboxSection.Inbox,
            "review_requested", new SubjectDetails(state, "ada", false, CheckStatus.None, 0, [], null));

    [TestMethod]
    [DataRow(ThreadKind.PullRequest, "CLOSED", "", true, SubjectState.Closed)]
    [DataRow(ThreadKind.PullRequest, "MERGED", "", true, SubjectState.Merged)]
    [DataRow(ThreadKind.PullRequest, "OPEN", "", true, SubjectState.Draft)]
    [DataRow(ThreadKind.PullRequest, "OPEN", "", false, SubjectState.Open)]
    [DataRow(ThreadKind.Issue, "OPEN", "", false, SubjectState.Open)]
    [DataRow(ThreadKind.Issue, "OPEN", "REOPENED", false, SubjectState.Reopened)]
    [DataRow(ThreadKind.Issue, "CLOSED", "NOT_PLANNED", false, SubjectState.NotPlanned)]
    [DataRow(ThreadKind.Issue, "CLOSED", "DUPLICATE", false, SubjectState.Duplicate)]
    [DataRow(ThreadKind.Issue, "CLOSED", "COMPLETED", false, SubjectState.Completed)]
    [DataRow(ThreadKind.Issue, "CLOSED", "", false, SubjectState.Completed)]
    [DataRow(ThreadKind.PullRequest, "UNKNOWN", "", false, SubjectState.Unknown)]
    public void MapsGitHubStateAndLock(ThreadKind kind, string state, string stateReason, bool isDraft,
        SubjectState expected)
    {
        var subject = JsonSerializer.SerializeToElement(new { state, stateReason, isDraft, locked = true });
        var details = GitHubApi.ReadSubject(subject, kind);
        Assert.AreEqual(expected, details.State);
        Assert.IsTrue(details.IsLocked);
    }

    [TestMethod]
    public void ReturnsWithOnlyNewCommentsAfterReadOrDone()
    {
        var previous = Create() with { Section = InboxSection.Done };
        var details = previous.Details! with
        {
            RecentComments = [Time.AddDays(-1), Time, Time.AddMinutes(1)],
            CommentCount = 3,
        };
        previous = previous with { Details = previous.Details! with { CommentCount = 2 } };
        var current = Create() with { LastActivityAt = Time.AddMinutes(2), Details = details };
        var returned = current.WithActivitySince(previous);
        Assert.AreEqual("1 new comment", returned.Summary);
        Assert.AreEqual(returned.NewActivity, current.WithActivitySince(returned).NewActivity);
        Assert.IsNull((returned with { Section = InboxSection.Read }).WithActivitySince(returned).NewActivity);
    }

    [TestMethod]
    public void CountUsesGitHubLastReadTimeAndDoesNotClaimAnExactCountForAPartialWindow()
    {
        var t = Create();
        var dates = Enumerable.Range(1, 10).Select(i => Time.AddMinutes(i)).ToArray();
        var current = t with
        {
            LastReadAt = Time, LastActivityAt = dates[^1],
            Details = t.Details! with { CommentCount = 72, RecentComments = dates },
        };
        Assert.AreEqual("10+ new comments", current.WithActivitySince(null).Summary);
        Assert.AreEqual("3 new comments", (current with { LastReadAt = dates[6] }).WithActivitySince(null).Summary);
    }

    [TestMethod]
    public void MoreRecentReadOnGitHubTakesPrecedenceOverTheLocalCommentCount()
    {
        var prior = Create() with { Section = InboxSection.Done };
        var current = prior with
        {
            Section = InboxSection.Inbox, LastReadAt = Time.AddMinutes(2), LastActivityAt = Time.AddMinutes(4),
            Details = prior.Details! with
            {
                CommentCount = 3, RecentComments = [Time.AddMinutes(1), Time.AddMinutes(2), Time.AddMinutes(3)],
            },
        };
        Assert.AreEqual("1 new comment", current.WithActivitySince(prior).Summary);
    }

    [TestMethod]
    public void NewFailedChecksAreVisibleEvenWhenTheNotificationReasonIsAuthor()
    {
        var pr = Create(kind: ThreadKind.PullRequest) with { Reason = "author" };
        var previous = pr with { Section = InboxSection.Read };
        var current = pr with { Details = pr.Details! with { Checks = CheckStatus.Failed } };
        Assert.AreEqual("Checks failed", current.WithActivitySince(previous).Summary);
        Assert.AreEqual("https://github.com/org/project/pull/42", pr.Url.AbsoluteUri);
        Assert.AreEqual("https://github.com/org/project/issues/42", Create().Url.AbsoluteUri);
    }

    [TestMethod]
    public async Task ConversationCacheKeepsRecentlyUsedPagesAndEvictsOldOnes()
    {
        using var cache = new ConversationCache();
        var threads = Enumerable.Range(1, 33).Select(n => Create(n.ToString())).ToArray();
        var page = new TimelinePage([], null);
        foreach (var thread in threads.Take(32))
            await cache.GetOrAdd(thread, null, _ => Task.FromResult(page)).Value;
        Assert.AreSame(page, cache.Read(threads[0]));
        await cache.GetOrAdd(threads[^1], null, _ => Task.FromResult(page)).Value;
        Assert.AreSame(page, cache.Read(threads[0]));
        Assert.IsNull(cache.Read(threads[1]));
        Assert.IsNull(cache.Read(threads[0] with { LastActivityAt = Time.AddSeconds(1) }));
    }

    [TestMethod]
    public void SearchRequestsOnlyDetailsNeededForTheCurrentFilter()
    {
        var issue = Create() with { Details = null };
        var pull = Create("p", kind: ThreadKind.PullRequest) with { Details = null };
        var other = pull with { Id = "elsewhere", Repository = "another/repo" };
        var done = pull with { Id = "old", Section = InboxSection.Done };
        NotificationThread[] threads = [issue, pull, other, done];
        foreach (var text in new[] { "", " ", "  @ " })
        {
            var empty = new ThreadFilters(Query: text);
            Assert.IsFalse(empty.IsActive);
            Assert.IsFalse(empty.NeedsDetails);
            Assert.HasCount(3, ThreadSearch.Filter(threads, InboxSection.Inbox, empty));
        }
        foreach (var text in new[] { "pagination", "org/project", "#42" })
        {
            var search = new ThreadFilters(Query: text);
            Assert.IsTrue(search.IsActive);
            Assert.IsEmpty(search.DetailCandidates(threads, InboxSection.Inbox));
        }
        var author = new ThreadFilters(Repository: "org/project", Query: "  @ada ");
        Assert.HasCount(2, author.DetailCandidates(threads, InboxSection.Inbox));
        foreach (var state in new[] { StatusFilter.Merged, StatusFilter.Draft, StatusFilter.ChecksFailed })
        {
            var filter = author with { Status = state };
            Assert.AreEqual(pull, filter.DetailCandidates(threads, InboxSection.Inbox).Single());
            Assert.IsEmpty((filter with { Kind = ThreadKind.Issue }).DetailCandidates(threads, InboxSection.Inbox));
        }
    }

    [TestMethod]
    public void CombinesFiltersWithoutLeakingAcrossSections()
    {
        var draft = Create("d", "other/repo", ThreadKind.PullRequest, SubjectState.Draft);
        var merged = Create("m", "other/repo", ThreadKind.PullRequest, SubjectState.Merged);
        var issue = Create("i", "other/repo") with { Reason = "team_mention" };
        var read = draft with { Id = "r", Section = InboxSection.Read };
        NotificationThread[] threads = [Create(), draft, merged, issue, read];
        var filter = new ThreadFilters("Other/Repo", ThreadKind.PullRequest, StatusFilter.Open,
            ReasonFilter.ReviewRequested, "  @ADA ");
        Assert.AreEqual(draft, ThreadSearch.Filter(threads, InboxSection.Inbox, filter).Single());
        Assert.AreEqual(read, ThreadSearch.Filter(threads, InboxSection.Read, filter).Single());
        Assert.IsEmpty(ThreadSearch.Filter(threads, InboxSection.Done, filter));
        Assert.AreEqual(merged, ThreadSearch.Filter(threads, InboxSection.Inbox,
            filter with { Status = StatusFilter.Merged, Query = "repo#42" }).Single());
        Assert.AreEqual(issue, ThreadSearch.Filter(threads, InboxSection.Inbox,
            new ThreadFilters(Reason: ReasonFilter.Mentioned, Query: "#42")).Single());
    }

    [TestMethod]
    public void TimelineIncludesRealReviewCommentsAndAnEarlierCursorWithoutRepeatingTheOpening()
    {
        using var document = JsonDocument.Parse("""
            {
              "id":"pr","createdAt":"2026-12-15T02:00:00Z","body":"Description","author":null,
              "timelineItems":{
                "nodes":[
                  {"__typename":"PullRequestReview","id":"review","submittedAt":"2026-12-15T03:00:00Z",
                   "author":{"login":"dev"},"state":"CHANGES_REQUESTED","body":"Needs work",
                   "comments":{"nodes":[{"id":"comment","path":"foo.cs","body":"Use a token",
                     "createdAt":"2026-12-15T02:59:00Z","author":{"login":"dev"}}]}},
                  {"__typename":"MergedEvent","id":"merge","actor":{"login":"bot"},"createdAt":"2026-12-15T04:00:00Z"}
                ],
                "pageInfo":{"hasPreviousPage":true,"startCursor":"cursor"}
              }
            }
            """);
        var first = GitHubApi.ReadTimeline(document.RootElement, true, true);
        Assert.AreEqual("cursor", first.EarlierCursor);
        Assert.AreEqual("Description", first.Events[0].Body);
        Assert.AreEqual("requested changes", first.Events[1].Headline);
        Assert.AreEqual("commented on foo.cs", first.Events[2].Headline);
        Assert.AreEqual(ActivityKind.Merged, first.Events[3].Kind);
        Assert.HasCount(3, GitHubApi.ReadTimeline(document.RootElement, true, false).Events);
    }
}
