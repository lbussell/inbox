using System.Text;
using System.Text.Json;
using Inbox.Models;

namespace Inbox.Services;

internal sealed partial class GitHubApi
{
    public async Task<IReadOnlyDictionary<string, SubjectDetails>> GetSubjectsAsync(
        IReadOnlyList<NotificationThread> threads, CancellationToken cancellationToken)
    {
        var query = new StringBuilder("query InboxSubjects {");
        // Repository names and numbers have been validated by Parse. Aliases
        // use only indexes so that names containing dots or hyphens are safe.
        var groups = threads.GroupBy(t => t.Repository, StringComparer.OrdinalIgnoreCase).ToArray();
        for (var i = 0; i < groups.Length; i++)
        {
            var (owner, name) = SplitRepository(groups[i].First());
            query.AppendLine($"r{i}: repository(owner: \"{owner}\", name: \"{name}\") {{");
            foreach (var thread in groups[i])
            {
                var field = thread.Kind == ThreadKind.PullRequest ? "pullRequest" : "issue";
                query.AppendLine($"s{thread.Number}: {field}(number: {thread.Number}) {{");
                query.AppendLine(SubjectFields(thread));
                query.AppendLine("}");
            }
            query.AppendLine("}");
        }
        query.Append('}');

        using var document = await QueryAsync(query.ToString(), cancellationToken).ConfigureAwait(false);
        var data = document.RootElement.GetProperty("data");
        var result = new Dictionary<string, SubjectDetails>();
        for (var i = 0; i < groups.Length; i++)
        {
            // GraphQL can return useful data and errors for inaccessible repositories in the same batch.
            var repository = Field(data, $"r{i}");
            foreach (var thread in groups[i])
            {
                if (Field(repository, $"s{thread.Number}") is { ValueKind: JsonValueKind.Object } subject)
                    result[thread.Id] = ReadSubject(subject, thread.Kind);
            }
        }
        return result;
    }

    private static string SubjectFields(NotificationThread thread, bool includeLatest = true)
    {
        var comments = thread is { Section: InboxSection.Inbox, LastReadAt: not null }
            ? "comments(last: 10) { totalCount nodes { createdAt } }"
            : "comments { totalCount }";
        var state = thread.Kind == ThreadKind.PullRequest
            ? "isDraft reviewDecision commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }"
            : "stateReason";
        var latest = includeLatest && thread.Section == InboxSection.Inbox
            ? LatestActivityFields(thread.Kind == ThreadKind.PullRequest) : "";
        var author = includeLatest ? "author { login }" : "author { login url }";
        return $"title state createdAt locked {author} {comments} {state} {latest}";
    }

    // Request only the last event's actor and action in the existing batch.
    // The detail query already has these fields in its full timeline.
    private static string LatestActivityFields(bool isPr)
    {
        var prFields = isPr ? """
            ... on MergedEvent { createdAt actor { login } }
            ... on ConvertToDraftEvent { createdAt actor { login } }
            ... on ReadyForReviewEvent { createdAt actor { login } }
            ... on PullRequestCommit { commit { committedDate author { name user { login } } } }
            ... on PullRequestReview { author { login } state submittedAt }
            """ : "";
        return $$"""
            timelineItems(last: 1, itemTypes: [{{TimelineTypes(isPr)}}]) {
              nodes {
                __typename
                ... on IssueComment { createdAt author { login } }
                ... on ClosedEvent { createdAt actor { login } }
                ... on ReopenedEvent { createdAt actor { login } }
                {{prFields}}
              }
            }
            """;
    }

    private static ActivitySummary? ReadLatest(JsonElement subject)
    {
        var latest = Nodes(subject, "timelineItems").LastOrDefault();
        var kind = Text(latest, "__typename") switch
        {
            "PullRequestReview" => ActivityKind.Review,
            "PullRequestCommit" => ActivityKind.Commit,
            "IssueComment" => ActivityKind.Comment,
            "MergedEvent" => ActivityKind.Merged,
            "ClosedEvent" => ActivityKind.Closed,
            "ReopenedEvent" => ActivityKind.Reopened,
            "ReadyForReviewEvent" => ActivityKind.Ready,
            "ConvertToDraftEvent" => ActivityKind.Draft,
            _ => (ActivityKind?)null,
        };
        if (kind == null) return null;
        var when = kind switch
        {
            ActivityKind.Commit => Field(Field(latest, "commit"), "committedDate"),
            ActivityKind.Review => Field(latest, "submittedAt"),
            _ => Field(latest, "createdAt"),
        };
        if (when.ValueKind != JsonValueKind.String) return null;
        var author = Field(Field(latest, "commit"), "author");
        var actor = Text(Field(latest, "author"), "login") ?? Text(Field(latest, "actor"), "login")
            ?? Text(Field(author, "user"), "login") ?? Text(author, "name");
        return new ActivitySummary(kind.Value, when.GetDateTimeOffset(), actor, Text(latest, "state"));
    }

    internal static SubjectDetails ReadSubject(JsonElement subject, ThreadKind kind)
    {
        var state = (kind, Text(subject, "state")) switch
        {
            (ThreadKind.PullRequest, "MERGED") => SubjectState.Merged,
            (ThreadKind.PullRequest, "CLOSED") => SubjectState.Closed,
            (ThreadKind.PullRequest, "OPEN") => Flag(subject, "isDraft") ? SubjectState.Draft : SubjectState.Open,
            (ThreadKind.Issue, "OPEN") => Text(subject, "stateReason") == "REOPENED"
                ? SubjectState.Reopened : SubjectState.Open,
            (ThreadKind.Issue, "CLOSED") => Text(subject, "stateReason") switch
            {
                "NOT_PLANNED" => SubjectState.NotPlanned,
                "DUPLICATE" => SubjectState.Duplicate,
                _ => SubjectState.Completed,
            },
            _ => SubjectState.Unknown,
        };
        var head = Field(Nodes(subject, "commits").LastOrDefault(), "commit");
        var checks = Text(Field(head, "statusCheckRollup"), "state") switch
        {
            "SUCCESS" => CheckStatus.Passed,
            "FAILURE" or "ERROR" => CheckStatus.Failed,
            "PENDING" or "EXPECTED" => CheckStatus.Pending,
            _ => CheckStatus.None,
        };
        var comments = Nodes(subject, "comments").Select(c => c.GetProperty("createdAt").GetDateTimeOffset()).ToArray();
        return new SubjectDetails(state, Text(Field(subject, "author"), "login"), Flag(subject, "locked"),
            checks, Field(Field(subject, "comments"), "totalCount") is { ValueKind: JsonValueKind.Number } count
                ? count.GetInt32() : comments.Length, comments, Text(subject, "reviewDecision"), Text(subject, "title"),
            Field(subject, "createdAt") is { ValueKind: JsonValueKind.String } opened ? opened.GetDateTimeOffset() : null,
            ReadLatest(subject));
    }

    private static (string Owner, string Name) SplitRepository(NotificationThread thread)
    {
        var parts = thread.Repository.Split('/');
        return (parts[0], parts[1]);
    }

    private static JsonElement Field(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement parent, string name) =>
        Field(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static bool Flag(JsonElement parent, string name) => Field(parent, name).ValueKind == JsonValueKind.True;

    private static IEnumerable<JsonElement> Nodes(JsonElement parent, string name) =>
        Field(Field(parent, name), "nodes") is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object)
            : [];
}
