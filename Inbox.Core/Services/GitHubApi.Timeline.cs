using System.Text.Json;
using Inbox.Models;

namespace Inbox.Services;

internal sealed partial class GitHubApi
{
    public async Task<(TimelinePage Page, SubjectDetails? Details)> GetTimelineAsync(
        NotificationThread thread, string? before, CancellationToken cancellationToken)
    {
        var (owner, name) = SplitRepository(thread);
        var isPr = thread.Kind == ThreadKind.PullRequest;
        var field = isPr ? "pullRequest" : "issue";
        var prEvents = isPr
            ? "MERGED_EVENT PULL_REQUEST_COMMIT PULL_REQUEST_REVIEW CONVERT_TO_DRAFT_EVENT READY_FOR_REVIEW_EVENT" : "";
        var prFields = isPr ? """
            ... on MergedEvent { id createdAt actor { login } }
            ... on ConvertToDraftEvent { id createdAt actor { login } }
            ... on ReadyForReviewEvent { id createdAt actor { login } }
            ... on PullRequestCommit { id commit { abbreviatedOid messageHeadline committedDate author { name user { login } } } }
            ... on PullRequestReview {
              id author { login } submittedAt state body
              comments(last: 50) { nodes { id author { login } createdAt body path } }
            }
            """ : "";
        var cursor = before == null ? "null" : $"\"{JsonEncodedText.Encode(before)}\"";
        var query = $$"""
            query InboxTimeline {
              repository(owner: "{{owner}}", name: "{{name}}") {
                subject: {{field}}(number: {{thread.Number}}) {
                  {{(before == null ? "id createdAt body " + SubjectFields(thread) : "")}}
                  timelineItems(last: 50, before: {{cursor}},
                    itemTypes: [ISSUE_COMMENT CLOSED_EVENT REOPENED_EVENT {{prEvents}}]) {
                    pageInfo { hasPreviousPage startCursor }
                    nodes {
                      __typename
                      ... on IssueComment { id author { login } createdAt body }
                      ... on ClosedEvent { id createdAt actor { login } }
                      ... on ReopenedEvent { id createdAt actor { login } }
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
        return (ReadTimeline(subject, isPr, before == null), before == null ? ReadSubject(subject, thread.Kind) : null);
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
                    var headline = Text(node, "state") switch
                    {
                        "APPROVED" => "approved these changes",
                        "CHANGES_REQUESTED" => "requested changes",
                        "DISMISSED" => "had their review dismissed",
                        _ => "reviewed these changes",
                    };
                    Add(node, ActivityKind.Review, headline, "submittedAt");
                    foreach (var comment in Nodes(node, "comments"))
                        Add(comment, ActivityKind.Comment, $"commented on {Text(comment, "path")}");
                    break;
                case "PullRequestCommit":
                    var commit = Field(node, "commit");
                    var author = Field(commit, "author");
                    var login = Text(Field(author, "user"), "login") ?? Text(author, "name") ?? "Unknown author";
                    if (Field(commit, "committedDate") is { ValueKind: JsonValueKind.String } committed)
                        events.Add(new ActivityEvent(node.GetProperty("id").GetString()!, ActivityKind.Commit,
                            login, committed.GetDateTimeOffset(), $"committed {Text(commit, "abbreviatedOid")}",
                            Text(commit, "messageHeadline") ?? ""));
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

        var info = Field(Field(subject, "timelineItems"), "pageInfo");
        return new TimelinePage(events, Flag(info, "hasPreviousPage") ? Text(info, "startCursor") : null);

        void Add(JsonElement item, ActivityKind kind, string headline, string dateField = "createdAt")
        {
            var actor = Text(Field(item, "author"), "login") ?? Text(Field(item, "actor"), "login");
            if (Text(item, "id") is { } id && Field(item, dateField) is { ValueKind: JsonValueKind.String } date)
                events.Add(new ActivityEvent(id, kind, actor ?? "Ghost", date.GetDateTimeOffset(), headline,
                    Text(item, "body")?.Trim() ?? ""));
        }
    }
}
