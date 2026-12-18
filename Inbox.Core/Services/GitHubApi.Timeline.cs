using System.Text.Json;
using Inbox.Models;

namespace Inbox.Services;

internal sealed partial class GitHubApi
{
    private const string ReviewComments = """
        totalCount
        pageInfo { hasPreviousPage startCursor }
        nodes { id url author { login url avatarUrl(size: 80) } createdAt body path }
        """;

    private static string TimelineTypes(bool isPr) => "ISSUE_COMMENT CLOSED_EVENT REOPENED_EVENT" + (isPr
        ? " MERGED_EVENT PULL_REQUEST_COMMIT PULL_REQUEST_REVIEW CONVERT_TO_DRAFT_EVENT READY_FOR_REVIEW_EVENT" : "");

    public async Task<(TimelinePage Page, SubjectDetails? Details)> GetTimelineAsync(
        NotificationThread thread, string? before, CancellationToken cancellationToken)
    {
        var (owner, name) = SplitRepository(thread);
        var isPr = thread.Kind == ThreadKind.PullRequest;
        var field = isPr ? "pullRequest" : "issue";
        var prFields = isPr ? $$"""
            ... on MergedEvent { id url createdAt actor { login url } }
            ... on ConvertToDraftEvent { id url createdAt actor { login url } }
            ... on ReadyForReviewEvent { id url createdAt actor { login url } }
            ... on PullRequestCommit {
              id commit {
                url oid abbreviatedOid messageHeadline committedDate
                authors(first: 3) {
                  totalCount
                  nodes { name avatarUrl(size: 80) user { login url } }
                }
              }
            }
            ... on PullRequestReview {
              id url author { login url avatarUrl(size: 80) } submittedAt state body
              comments(last: 50) { {{ReviewComments}} }
            }
            """ : "";
        var cursor = before == null ? "null" : $"\"{JsonEncodedText.Encode(before)}\"";
        var query = $$"""
            query InboxTimeline {
              repository(owner: "{{owner}}", name: "{{name}}") {
                subject: {{field}}(number: {{thread.Number}}) {
                  {{(before == null ? "id url body " + SubjectFields(thread, includeLatest: false) : "")}}
                  timelineItems(last: 50, before: {{cursor}},
                    itemTypes: [{{TimelineTypes(isPr)}}]) {
                    pageInfo { hasPreviousPage startCursor }
                    nodes {
                      __typename
                      ... on IssueComment { id url author { login url avatarUrl(size: 80) } createdAt body }
                      ... on ClosedEvent { id url createdAt actor { login url } }
                      ... on ReopenedEvent { id createdAt actor { login url } }
                      {{prFields}}
                    }
                  }
                }
              }
            }
            """;
        using var document = await QueryAsync(query, cancellationToken).ConfigureAwait(false);
        var subject = Field(Field(document.RootElement.GetProperty("data"), "repository"), "subject");
        if (subject.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Can’t view this conversation. Check your repository access on GitHub.");
        if (Field(Field(subject, "timelineItems"), "nodes").ValueKind != JsonValueKind.Array)
            throw IncompleteConversation();

        var page = ReadTimeline(subject, isPr, before == null);
        if (isPr)
            page = await CompleteReviewsAsync(page, subject, cancellationToken).ConfigureAwait(false);
        return (page, before == null ? ReadSubject(subject, thread.Kind, includeConversation: true) : null);
    }

    // A review's comments and the PR timeline have independent cursors.
    // Only fetch overflow comments for reviews on the requested timeline page.
    private async Task<TimelinePage> CompleteReviewsAsync(TimelinePage page, JsonElement subject, CancellationToken ct)
    {
        List<ActivityEvent>? extra = null;
        foreach (var review in Nodes(subject, "timelineItems"))
        {
            if (Text(review, "__typename") != "PullRequestReview" || Text(review, "submittedAt") == null) continue;
            var comments = Field(review, "comments");
            if (Field(comments, "nodes").ValueKind != JsonValueKind.Array) throw IncompleteConversation();
            var cursor = EarlierCursor(comments);
            if (cursor == null) continue;
            var reviewId = JsonEncodedText.Encode(Text(review, "id") ?? throw IncompleteConversation());
            var seen = new HashSet<string>();
            while (cursor != null)
            {
                if (!seen.Add(cursor)) throw IncompleteConversation();
                var query = $$"""
                    query InboxReviewComments {
                      node(id: "{{reviewId}}") {
                        ... on PullRequestReview {
                          comments(last: 50, before: "{{JsonEncodedText.Encode(cursor)}}") { {{ReviewComments}} }
                        }
                      }
                    }
                    """;
                using var result = await QueryAsync(query, ct).ConfigureAwait(false);
                var node = Field(result.RootElement.GetProperty("data"), "node");
                var earlier = Field(node, "comments");
                if (Field(earlier, "nodes").ValueKind != JsonValueKind.Array) throw IncompleteConversation();
                AddReviewComments(node, extra ??= []);
                cursor = EarlierCursor(earlier);
            }
        }
        return extra == null ? page : page with { Events = page.Events.Concat(extra).DistinctBy(e => e.Id).ToArray() };
    }

    private static string? EarlierCursor(JsonElement connection)
    {
        var info = Field(connection, "pageInfo");
        return Flag(info, "hasPreviousPage") ? Text(info, "startCursor") ?? throw IncompleteConversation() : null;
    }

    private static InvalidOperationException IncompleteConversation() =>
        new("GitHub returned an incomplete conversation. Retry or open the item in your browser.");

    private static Uri? GitHubUrl(JsonElement source) =>
        Uri.TryCreate(Text(source, "url"), UriKind.Absolute, out var url) &&
        url is { Scheme: "https", Host: "github.com", IsDefaultPort: true, UserInfo.Length: 0 } ? url : null;

    private static Uri? AvatarUrl(JsonElement source) =>
        Uri.TryCreate(Text(source, "avatarUrl"), UriKind.Absolute, out var url) &&
        url is { Scheme: "https", Host: "avatars.githubusercontent.com", IsDefaultPort: true, UserInfo.Length: 0 }
            ? url : null;

    private static CommitCredits ReadCredits(JsonElement commit)
    {
        // GitHub returns the primary author first, followed by co-authors.
        var authors = Nodes(commit, "authors").Select(actor =>
        {
            var user = Field(actor, "user");
            return new CommitAuthor(Text(user, "login") ?? Text(actor, "name") ?? "Unknown author",
                GitHubUrl(user), AvatarUrl(actor));
        }).ToArray();
        return new CommitCredits(authors, Number(Field(commit, "authors"), "totalCount") ?? authors.Length);
    }

    private static void AddReviewComments(JsonElement review, List<ActivityEvent> events)
    {
        foreach (var comment in Nodes(review, "comments"))
        {
            if (Text(comment, "id") is not { } id || Field(comment, "createdAt") is not { ValueKind: JsonValueKind.String } date)
                continue;
            var author = Field(comment, "author");
            var path = Text(comment, "path");
            events.Add(new ActivityEvent(id, ActivityKind.Comment, Text(author, "login") ?? "Ghost",
                date.GetDateTimeOffset(), path == null ? "commented" : "commented on", Text(comment, "body")?.Trim() ?? "",
                GitHubUrl(author), GitHubUrl(comment), path, AvatarUrl(author)));
        }
    }

    internal static TimelinePage ReadTimeline(JsonElement subject, bool isPr, bool includeOpening)
    {
        var events = new List<ActivityEvent>();
        if (includeOpening)
            Add(subject, ActivityKind.Opened, isPr ? "opened this pull request" : "opened this issue");

        foreach (var node in Nodes(subject, "timelineItems"))
        {
            switch (Text(node, "__typename"))
            {
                case "IssueComment":
                    Add(node, ActivityKind.Comment, "commented");
                    break;
                case "PullRequestReview":
                    if (Text(node, "submittedAt") == null) break;
                    var headline = ActivitySummary.ReviewAction(Text(node, "state"),
                        Number(Field(node, "comments"), "totalCount") ?? 0);
                    Add(node, ActivityKind.Review, headline, "submittedAt");
                    AddReviewComments(node, events);
                    break;
                case "PullRequestCommit":
                    var commit = Field(node, "commit");
                    var credits = ReadCredits(commit);
                    var author = credits.Authors.FirstOrDefault();
                    if (Field(commit, "committedDate") is { ValueKind: JsonValueKind.String } committed)
                        events.Add(new ActivityEvent(node.GetProperty("id").GetString()!, ActivityKind.Commit,
                            author?.Name ?? "Unknown author", committed.GetDateTimeOffset(), "committed",
                            Text(commit, "messageHeadline") ?? "", author?.ProfileUrl, GitHubUrl(commit),
                            Text(commit, "abbreviatedOid"), author?.AvatarUrl, CommitSha: Text(commit, "oid"),
                            Credits: credits));
                    break;
                case "ClosedEvent":
                    Add(node, ActivityKind.Closed, isPr ? "closed this pull request" : "closed this issue");
                    break;
                case "ReopenedEvent":
                    Add(node, ActivityKind.Reopened, isPr ? "reopened this pull request" : "reopened this issue");
                    break;
                case "MergedEvent":
                    Add(node, ActivityKind.Merged, "merged this pull request");
                    break;
                case "ConvertToDraftEvent":
                    Add(node, ActivityKind.Draft, "converted this pull request to a draft");
                    break;
                case "ReadyForReviewEvent":
                    Add(node, ActivityKind.Ready, "marked this pull request ready for review");
                    break;
            }
        }

        return new TimelinePage(events, EarlierCursor(Field(subject, "timelineItems")));

        void Add(JsonElement item, ActivityKind kind, string headline, string dateField = "createdAt")
        {
            var actor = Field(item, "author") is { ValueKind: JsonValueKind.Object } author ? author : Field(item, "actor");
            if (Text(item, "id") is { } id && Field(item, dateField) is { ValueKind: JsonValueKind.String } date)
                events.Add(new ActivityEvent(id, kind, Text(actor, "login") ?? "Ghost", date.GetDateTimeOffset(), headline,
                    Text(item, "body")?.Trim() ?? "", GitHubUrl(actor), GitHubUrl(item), AvatarUrl: AvatarUrl(actor),
                    ReviewState: kind == ActivityKind.Review ? Text(item, "state") : null));
        }
    }
}
