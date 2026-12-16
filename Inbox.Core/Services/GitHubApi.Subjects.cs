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

    private static string SubjectFields(NotificationThread thread)
    {
        var comments = thread is { Section: InboxSection.Inbox, LastReadAt: not null }
            ? "comments(last: 10) { totalCount nodes { createdAt } }"
            : "comments { totalCount }";
        var state = thread.Kind == ThreadKind.PullRequest
            ? "isDraft reviewDecision commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }"
            : "stateReason";
        return $"title state locked author {{ login }} {comments} {state}";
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
                ? count.GetInt32() : comments.Length, comments, Text(subject, "reviewDecision"), Text(subject, "title"));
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
