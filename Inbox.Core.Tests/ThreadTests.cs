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
        Assert.IsFalse(returned.IsNewThread);
        Assert.AreEqual(previous.LastActivityAt, returned.LastReadAt);
        Assert.IsFalse(current.WithActivitySince(returned).IsNewThread);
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
    public void ProseLinksOnlyTargetGitHubReferences()
    {
        const string text = "Fixes (#57472) and other/project#8. Thanks @test-user! Exclude a@b.org, CSS #123abc, @foo/bar and refs/#432.";
        var links = GitHubReference.Find(text, "org/project").ToList();
        CollectionAssert.AreEqual(new[] { "#57472", "other/project#8", "@test-user" }, links.Select(l => l.Text).ToArray());
        Assert.AreEqual("https://github.com/org/project/issues/57472", links[0].Url.AbsoluteUri);
        Assert.AreEqual("https://github.com/other/project/issues/8", links[1].Url.AbsoluteUri);
        Assert.AreEqual("https://github.com/test-user", links[2].Url.AbsoluteUri);
        foreach (var link in links) Assert.AreEqual(link.Text, text.Substring(link.Index, link.Text.Length));
    }

    [TestMethod]
    public void NewPrAndAllItsActivitiesStayNewUntilMarkedRead()
    {
        var pr = Create(kind: ThreadKind.PullRequest);
        var details = pr.Details! with
        {
            CreatedAt = Time.AddHours(-2),
            LatestActivity = new ActivitySummary(ActivityKind.Review, Time, "joperezr", "APPROVED"),
        };
        pr = (pr with { Details = details }).WithActivitySince(null);
        ActivityEvent[] events =
        [
            new("commit", ActivityKind.Commit, "bot", Time.AddDays(-1), "committed", ""),
            new("opened", ActivityKind.Opened, "bot", Time.AddHours(-2), "opened", ""),
            new("review", ActivityKind.Review, "joperezr", Time, "approved", ""),
        ];
        Assert.AreEqual("joperezr approved", pr.Summary);
        Assert.IsTrue(pr.IsNewThread);
        Assert.IsTrue(events.All(pr.IsNewActivity));
        var revisited = pr.WithActivitySince(pr);
        Assert.IsTrue(revisited.IsNewThread);
        Assert.IsTrue(events.All(revisited.IsNewActivity));
        foreach (var section in new[] { InboxSection.Read, InboxSection.Done })
        {
            var read = (pr with { Section = section }).WithActivitySince(pr);
            Assert.IsFalse(read.IsNewThread);
            Assert.IsFalse(events.Any(read.IsNewActivity));
            Assert.IsNull(read.NewActivity);
        }
    }

    [TestMethod]
    public void ReturningThreadsOnlyHighlightEventsAfterTheReadBoundary()
    {
        var item = Create() with { LastReadAt = Time, LastActivityAt = Time.AddMinutes(1) };
        var before = new ActivityEvent("old", ActivityKind.Comment, "a", Time.AddSeconds(-1), "commented", "");
        var at = before with { Timestamp = Time };
        var after = before with { Timestamp = Time.AddSeconds(1) };
        Assert.IsFalse(item.IsNewThread);
        Assert.IsFalse(item.IsNewActivity(before));
        Assert.IsFalse(item.IsNewActivity(at));
        Assert.IsTrue(item.IsNewActivity(after));
        var updated = item with { Details = item.Details! with { CreatedAt = Time.AddSeconds(1) } };
        Assert.IsTrue(updated.IsNewThread);
        Assert.IsTrue(updated.IsNewActivity(before));
    }

    [TestMethod]
    public void NewIssueNamesTheLatestCommenterWhenTheBatchOnlyIncludesACommentCount()
    {
        var issue = Create();
        var details = issue.Details! with
        {
            CommentCount = 3,
            LatestActivity = new ActivitySummary(ActivityKind.Comment, Time, "reviewer"),
        };
        var current = (issue with { Details = details }).WithActivitySince(null);
        Assert.IsTrue(current.IsNewThread);
        Assert.AreEqual("reviewer commented", current.Summary);
    }

    [TestMethod]
    public void CurrentEventWinsOverOldReviewDecision()
    {
        var pr = Create(kind: ThreadKind.PullRequest);
        var details = pr.Details! with
        {
            ReviewDecision = "APPROVED",
            LatestActivity = new ActivitySummary(ActivityKind.Commit, Time.AddHours(1), "dev"),
        };
        var current = (pr with { Details = details, LastReadAt = Time }).WithActivitySince(null);
        Assert.AreEqual("dev committed", current.Summary);
        var later = (current with { LastReadAt = Time.AddHours(1) }).WithActivitySince(current);
        Assert.AreEqual("New activity", later.Summary);
    }

    [TestMethod]
    public void SummaryAndTimelineAgreeOnTheActorAndUseActualPermalinks()
    {
        using var document = JsonDocument.Parse("""
            {
              "id":"pr", "url":"https://github.com/org/project/pull/42", "createdAt":"2026-12-15T02:00:00Z",
              "state":"OPEN", "reviewDecision":"APPROVED", "timelineItems":{"nodes":[
                {"__typename":"PullRequestCommit","id":"commit",
                 "commit":{"committedDate":"2026-12-15T01:00:00Z","abbreviatedOid":"524094c",
                           "oid":"524094c0123456789abcdef0123456789abcdef0","messageHeadline":"Update tests",
                           "url":"https://github.com/org/project/commit/524094c0123456789abcdef0123456789abcdef0",
                           "authors":{"nodes":[{"avatarUrl":"https://avatars.githubusercontent.com/u/7",
                                     "user":{"login":"contributor","url":"https://github.com/contributor"}}]}}},
                {"__typename":"PullRequestReview","id":"review","state":"APPROVED",
                 "author":{"login":"reviewer","url":"https://github.com/reviewer"},
                 "url":"https://github.com/org/project/pull/42#pullrequestreview-7","submittedAt":"2026-12-15T03:00:00Z",
                 "comments":{"nodes":[{"id":"file","path":"dir/test.cs","createdAt":"2026-12-15T02:59:00Z",
                     "url":"https://github.com/org/project/pull/42#discussion_r9","author":null}]}}
              ]}
            }
            """);
        var info = GitHubApi.ReadSubject(document.RootElement, ThreadKind.PullRequest);
        Assert.AreEqual("reviewer approved", info.LatestActivity?.Label);
        var pr = Create(kind: ThreadKind.PullRequest) with { Details = info };
        Assert.AreEqual("reviewer approved", pr.WithActivitySince(null).Summary);
        Assert.AreEqual("https://github.com/org/project", pr.RepositoryUrl.AbsoluteUri);
        Assert.AreEqual("https://github.com/org/project/pull/42/checks", pr.ChecksUrl.AbsoluteUri);
        var page = GitHubApi.ReadTimeline(document.RootElement, true, true);
        var commit = page.Events[1];
        var review = page.Events[2];
        var file = page.Events[3];
        Assert.AreEqual("524094c", commit.Target);
        Assert.AreEqual("524094c0123456789abcdef0123456789abcdef0", commit.CommitSha);
        Assert.AreEqual("Update tests", commit.Body);
        Assert.AreEqual($"https://github.com/org/project/commit/{commit.CommitSha}", commit.Url?.AbsoluteUri);
        Assert.AreEqual("https://github.com/contributor", commit.ActorUrl?.AbsoluteUri);
        Assert.AreEqual("https://avatars.githubusercontent.com/u/7", commit.AvatarUrl?.AbsoluteUri);
        Assert.AreEqual("https://github.com/reviewer", review.ActorUrl?.AbsoluteUri);
        Assert.AreEqual("#pullrequestreview-7", review.Url?.Fragment);
        Assert.AreEqual("dir/test.cs", file.Target);
        Assert.AreEqual("#discussion_r9", file.Url?.Fragment);
        Assert.IsNull(file.ActorUrl);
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
