using System.Globalization;
using System.Text.Json;
using Inbox.Models;
using Inbox.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class ActivityTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero).ToLocalTime();
    private static readonly NotificationThread Pull = new("1", "org/project", 42, ThreadKind.PullRequest, "Test",
        Now, Now.AddDays(-2), InboxSection.Inbox, "mention");

    [TestMethod]
    [DataRow("APPROVED", 0, "sam approved")]
    [DataRow("APPROVED", 2, "sam approved with 2 comments")]
    [DataRow("COMMENTED", 3, "sam left 3 review comments")]
    [DataRow("COMMENTED", 1, "sam left 1 review comment")]
    [DataRow("CHANGES_REQUESTED", 5, "sam requested changes with 5 comments")]
    [DataRow("CHANGES_REQUESTED", 1, "sam requested changes with 1 comment")]
    [DataRow("APPROVED", 82, "sam approved with 82 comments")]
    public void UsesReviewTotalInsteadOfTheNumberOfCommentsLoaded(string state, int count, string label)
    {
        var review = new
        {
            __typename = "PullRequestReview", id = "r", state, submittedAt = Now, author = new { login = "sam" },
            comments = new { totalCount = count, nodes = Array.Empty<object>() },
        };
        var item = JsonSerializer.SerializeToElement(new { state = "OPEN", timelineItems = new { nodes = new[] { review } } });
        var details = GitHubApi.ReadSubject(item, ThreadKind.PullRequest);
        Assert.AreEqual(label, (Pull with { Details = details }).WithActivitySince(null).Summary);
        var activity = GitHubApi.ReadTimeline(item, true, false).Events.Single();
        Assert.AreEqual(state, activity.ReviewState);
        Assert.AreEqual(label, "sam " + activity.Headline);
    }

    [TestMethod]
    [DataRow(ActivityKind.Comment, "sam", 0, "sam: Ready to merge")]
    [DataRow(ActivityKind.Comment, null, 0, "Ready to merge")]
    [DataRow(ActivityKind.Commit, "sam", 0, "sam committed “Ready to merge”")]
    [DataRow(ActivityKind.Review, "sam", 0, "sam approved: Ready to merge")]
    [DataRow(ActivityKind.Review, "sam", 2, "sam approved with 2 comments: Ready to merge")]
    public void SidebarMessageIdentifiesTheSenderOnce(ActivityKind kind, string? actor, int comments, string expected)
    {
        var latest = new ActivitySummary(kind, Now, actor, "APPROVED", comments, "Ready to merge");
        var details = new SubjectDetails(SubjectState.Open, "amy", false, CheckStatus.None, 0, [], null, LatestActivity: latest);
        var row = (Pull with { Details = details }).WithActivitySince(null);
        Assert.AreEqual(expected, row.FormatPreview(latest.Message));
        Assert.AreEqual(row.Summary, row.FormatPreview(""));
        var failed = (row with { Details = details with { Checks = CheckStatus.Failed } }).WithActivitySince(null);
        Assert.AreEqual($"Checks failed\n{expected}", failed.FormatPreview(latest.Message));
    }

    [TestMethod]
    public void MultipleCommentsKeepTheirCountAboveTheMessage()
    {
        var latest = new ActivitySummary(ActivityKind.Comment, Now, "pat", Message: "Looks good");
        var details = new SubjectDetails(SubjectState.Open, "kim", false, CheckStatus.None,
            2, [Now.AddHours(-2), Now], null, LatestActivity: latest);
        var row = (Pull with { Details = details }).WithActivitySince(null);
        Assert.AreEqual("2 new comments\npat: Looks good", row.FormatPreview(latest.Message));
    }

    [TestMethod]
    public void PreviewIncludesActualIssueCommentCommitAndReviewTextUntilRead()
    {
        var author = new { login = "kim" };
        object[] events =
        [
            new { __typename = "IssueComment", createdAt = Now, author, body = "  Can we simplify this?  " },
            new { __typename = "PullRequestReview", submittedAt = Now, author, state = "COMMENTED", body = "Can we simplify this?" },
            new { __typename = "PullRequestCommit", commit = new { committedDate = Now, author = new { user = author },
                messageHeadline = "Can we simplify this?" } },
        ];
        foreach (var item in events)
        {
            var subject = JsonSerializer.SerializeToElement(new { state = "OPEN", timelineItems = new { nodes = new[] { item } } });
            var row = (Pull with { Details = GitHubApi.ReadSubject(subject, Pull.Kind) }).WithActivitySince(null);
            Assert.IsNotNull(row.Preview);
            Assert.AreEqual("Can we simplify this?", row.Preview.Message);
            Assert.AreEqual("kim", row.Preview.Actor);
            Assert.IsNull((row with { Section = InboxSection.Read }).Preview);
            Assert.IsNull((row with { LastReadAt = Now }).Preview);
        }
    }

    [TestMethod]
    public void DetailIncludesAuthorBranchLinksAndDiffEvenWithADeletedFork()
    {
        var subject = JsonSerializer.SerializeToElement(new
        {
            author = new { login = "sam", url = "https://github.com/sam", avatarUrl = "https://avatars.githubusercontent.com/u/7" },
            baseRefName = "release/feature#3", baseRef = new { name = "release/feature#3" },
            baseRepository = new { url = "https://github.com/org/project" },
            headRefName = "old-branch", additions = 504, deletions = 26,
        });
        var details = GitHubApi.ReadSubject(subject, Pull.Kind, includeConversation: true);
        Assert.IsNotNull(details.Conversation);
        var info = details.Conversation;
        Assert.AreEqual("https://github.com/sam", info.AuthorUrl?.AbsoluteUri);
        Assert.AreEqual("https://avatars.githubusercontent.com/u/7", info.AvatarUrl?.AbsoluteUri);
        Assert.IsNotNull(info.Base);
        Assert.AreEqual("org:release/feature#3", info.Base.Label);
        Assert.AreEqual("https://github.com/org/project/tree/release/feature%233", info.Base.Url?.AbsoluteUri);
        Assert.IsNotNull(info.Head);
        Assert.AreEqual("old-branch", info.Head.Label);
        Assert.IsNull(info.Head.Url);
        Assert.AreEqual(504, info.Additions);
        Assert.AreEqual(26, info.Deletions);
        Assert.AreEqual("https://github.com/org/project/pull/42/files", Pull.FilesUrl.AbsoluteUri);
    }

    [TestMethod]
    public void CommitsWithTheSameMessageKeepTheirOwnAgeAndReadState()
    {
        var recent = new ActivityEvent("first", ActivityKind.Commit, "sam", Now.AddHours(-3),
            "committed", "Merge main", Target: "40b56e1");
        var old = recent with { Id = "second", Timestamp = Now.AddDays(-3), Target = "aa15ae0" };
        var comment = new ActivityEvent("comment", ActivityKind.Comment, "pat", Now, "commented", "Thanks");
        var rows = TimelineEntry.Build(Pull, [comment, recent, old], Now);
        var events = rows.OfType<TimelineEntry.Event>().ToArray();
        Assert.AreEqual($"at {RelativeTime.FormatTimeOfDay(Now)}", events[0].TimeLabel);
        Assert.AreEqual("3h ago", events[1].TimeLabel);
        Assert.AreEqual("3d ago", events[2].TimeLabel);
        Assert.IsTrue(events[1].IsNew);
        Assert.IsFalse(events[2].IsNew);
        Assert.HasCount(1, rows.OfType<TimelineEntry.Divider>().ToArray());
        Assert.AreNotEqual(events[1].Key, events[2].Key);
        Assert.AreEqual("4h ago", TimelineEntry.Build(Pull, [recent], Now.AddHours(1))
            .OfType<TimelineEntry.Event>().Single().TimeLabel);
    }

    [TestMethod]
    public void UnlinkedCommitAuthorKeepsTheGitNameWithoutInventingAProfile()
    {
        var commit = new
        {
            committedDate = Now, messageHeadline = "Fix paths", abbreviatedOid = "7f445dc",
            authors = new { nodes = new[] { new { name = "Pat Doe", avatarUrl = "https://other.example/avatar" } } },
        };
        var item = new { __typename = "PullRequestCommit", id = "id", commit };
        var data = JsonSerializer.SerializeToElement(new { timelineItems = new { nodes = new[] { item } } });
        var activity = GitHubApi.ReadTimeline(data, true, false).Events.Single();
        Assert.AreEqual("Pat Doe", activity.Actor);
        Assert.IsNull(activity.ActorUrl);
        Assert.IsNull(activity.AvatarUrl);
        Assert.IsNull(activity.CommitSha);
        Assert.AreEqual("7f445dc", activity.Target);
    }

    [TestMethod]
    public void CommitCreditsKeepThePrimaryAuthorAndCountAuthorsBeyondTheAvatarStack()
    {
        var nodes = new object[]
        {
            new { name = "Michael", user = new { login = "MiYanni", url = "https://github.com/MiYanni" } },
            new { user = new { login = "Copilot", url = "https://github.com/Copilot" },
                avatarUrl = "https://avatars.githubusercontent.com/in/1693627" },
            new { name = "Pat Doe", avatarUrl = "https://other.example/avatar" },
        };
        var commit = new { committedDate = Now, authors = new { totalCount = 5, nodes } };
        var item = new { __typename = "PullRequestCommit", id = "id", commit };
        var data = JsonSerializer.SerializeToElement(new { timelineItems = new { nodes = new[] { item } } });
        var activity = GitHubApi.ReadTimeline(data, true, false).Events.Single();
        Assert.AreEqual("MiYanni", activity.Actor);
        var credits = activity.Credits;
        Assert.IsNotNull(credits);
        Assert.AreEqual("MiYanni, Copilot, Pat Doe and 2 more", credits.Label);
        Assert.AreEqual("https://github.com/Copilot", credits.Authors[1].ProfileUrl?.AbsoluteUri);
        Assert.AreEqual("https://avatars.githubusercontent.com/in/1693627", credits.Authors[1].AvatarUrl?.AbsoluteUri);
        Assert.IsNull(credits.Authors[2].ProfileUrl);
        Assert.IsNull(credits.Authors[2].AvatarUrl);
    }

    [TestMethod]
    public void OnlyGitHubAvatarUrlsAreUsed()
    {
        var subject = JsonSerializer.SerializeToElement(new
        {
            author = new { login = "sam", avatarUrl = "https://other.example/avatars.githubusercontent.com/user" },
        });
        Assert.IsNull(GitHubApi.ReadSubject(subject, Pull.Kind, includeConversation: true).Conversation!.AvatarUrl);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void ReadDividerSplitsTheDateOrSitsBetweenDates(bool latestFirst, bool sameDay)
    {
        var noon = new DateTimeOffset(Now.LocalDateTime.Date.AddHours(12));
        var old = new ActivityEvent("old", ActivityKind.Comment, "a", noon, "commented", "");
        var recent = old with { Id = "recent", Timestamp = sameDay ? noon.AddMinutes(1) : noon.AddDays(1) };
        ActivityEvent[] events = latestFirst ? [recent, old] : [old, recent];
        var thread = Pull with { LastReadAt = noon };
        var rows = TimelineEntry.Build(thread, events, Now);
        Assert.HasCount(sameDay ? 1 : 2, rows.OfType<TimelineEntry.Day>().ToArray());
        Assert.AreEqual(!latestFirst, rows.OfType<TimelineEntry.Divider>().Single().NewBelow);
        Assert.IsInstanceOfType<TimelineEntry.Divider>(rows[2]);
        var activities = rows.OfType<TimelineEntry.Event>().ToArray();
        Assert.IsTrue(activities[0].Last && activities[1].First);
        Assert.AreEqual("recent", activities.Single(a => a.IsNew).Activity.Id);
        Assert.IsFalse(TimelineEntry.Build(thread with { LastReadAt = null }, events, Now).OfType<TimelineEntry.Divider>().Any());
        Assert.IsFalse(TimelineEntry.Build(thread with { Section = InboxSection.Read }, events, Now).OfType<TimelineEntry.Divider>().Any());
    }

    [TestMethod]
    public void IncludeYearForOlderCalendarYearsAndUseTheSameDateStyleAcrossWeeks()
    {
        var today = new DateTimeOffset(new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Local));
        foreach (var days in new[] { 6, 7, 20 })
        {
            var date = today.AddDays(-days);
            Assert.AreEqual(date.ToString("dddd, MMM d", CultureInfo.CurrentCulture), RelativeTime.FormatDayGroup(date, today));
        }
        var lastYear = today.AddYears(-1);
        Assert.Contains("2025", RelativeTime.FormatDayGroup(lastYear, today));
        Assert.Contains("2025", RelativeTime.FormatShort(lastYear, today));
        Assert.AreEqual("2 weeks ago", RelativeTime.FormatAge(today.AddDays(-14), today));
    }
}
