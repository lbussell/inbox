using Inbox.Models;
using Inbox.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Octokit.Internal;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Inbox.Core.Tests;

[TestClass]
public sealed class GitHubLiveTests
{
    [TestMethod]
    [TestCategory("Live")]
    public async Task SignedInAccountCanReadNotificationsAndConversations()
    {
        if (Environment.GetEnvironmentVariable("INBOX_LIVE_TESTS") != "1")
            Assert.Inconclusive("Set INBOX_LIVE_TESTS=1 to run read-only GitHub integration tests.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct = timeout.Token;
        using var http = new HttpClientAdapter(() => new GitHubNotificationService.VersionHandler());
        var api = new GitHubApi(await GitHubCli.GetTokenAsync(ct), http);
        var bounds = new NotificationRange().Resolve(TimeProvider.System);
        var page = await api.GetPageAsync(false, 1, bounds, ct);
        var done = await api.GetPageAsync(true, 1, bounds, ct);
        Assert.IsTrue(page.Threads.All(t => t.Section != InboxSection.Done));
        Assert.IsTrue(done.Threads.All(t => t.Section == InboxSection.Done));
        var threads = page.Threads.Count > 0 ? page.Threads : done.Threads;
        if (threads.Count == 0) Assert.Inconclusive("No issue or pull request notifications to inspect.");

        var details = await api.GetSubjectsAsync(threads, ct);
        Console.WriteLine($"Resolved {details.Count} of {threads.Count} items on page one.");
        Assert.IsNotEmpty(details);
        var current = await api.GetThreadAsync(threads[0].Id, ct);
        Assert.AreEqual(threads[0].Key, current?.Key);
        foreach (var thread in threads.Where(t => details.ContainsKey(t.Id)).DistinctBy(t => t.Kind))
        {
            var (timeline, subject) = await api.GetTimelineAsync(thread, null, ct);
            Assert.IsNotNull(subject);
            Assert.IsNotNull(subject.Conversation);
            Assert.IsNull(details[thread.Id].Conversation);
            if (thread.Kind == ThreadKind.PullRequest)
            {
                Assert.IsNotNull(subject.Conversation.Base);
                Assert.IsNotNull(subject.Conversation.Head);
                Assert.IsNotNull(subject.Conversation.Additions);
                Assert.IsNotNull(subject.Conversation.Deletions);
            }
            Assert.AreNotEqual(SubjectState.Unknown, subject.State);
            var opening = timeline.Events.Single(e => e.Kind == ActivityKind.Opened);
            Assert.IsNotNull(opening.Url);
            Assert.AreEqual(subject.Conversation.AuthorUrl, opening.ActorUrl);
            Assert.AreEqual(subject.Conversation.AvatarUrl, opening.AvatarUrl);
            Assert.AreEqual(subject.CreatedAt, opening.Timestamp);
            foreach (var activity in timeline.Events)
            {
                if (activity.Kind is ActivityKind.Commit or ActivityKind.Review or ActivityKind.Comment)
                    Assert.IsNotNull(activity.Url);
                if (activity.Kind == ActivityKind.Commit)
                {
                    Assert.IsNotNull(activity.CommitSha);
                    Assert.IsNotNull(activity.Credits);
                    Assert.IsNotEmpty(activity.Credits.Authors);
                    Assert.AreEqual(activity.Actor, activity.Credits.Authors[0].Name);
                    Assert.IsNotNull(activity.Target);
                    Assert.StartsWith(activity.Target, activity.CommitSha);
                    Assert.IsGreaterThan(activity.Target.Length, activity.CommitSha.Length);
                }
                if (activity.ActorUrl != null) Assert.AreEqual("github.com", activity.ActorUrl.Host);
            }
            Console.WriteLine($"{thread.Kind} timeline returned {timeline.Events.Count} entries.");
        }
    }
}
