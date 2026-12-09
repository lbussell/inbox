using Inbox.Models;

namespace Inbox.Services;

/// <summary>
/// In-memory mock implementation of <see cref="INotificationService"/> demonstrating
/// cross-source aggregation and deduplication across Email, GitHub, Teams, Calendar, and SharePoint.
/// </summary>
public sealed class MockNotificationService : INotificationService
{
    private readonly object _sync = new();
    private readonly List<NotificationThread> _threads;

    public event Action? ThreadsChanged;

    public MockNotificationService()
    {
        _threads = BuildSeedThreads(DateTimeOffset.Now);
    }

    public Task<IReadOnlyList<NotificationThread>> GetThreadsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            IReadOnlyList<NotificationThread> snapshot = _threads
                .OrderByDescending(t => t.LastActivityAt)
                .ToList();
            return Task.FromResult(snapshot);
        }
    }

    public Task SetArchivedAsync(string threadId, bool isArchived, CancellationToken cancellationToken = default)
    {
        UpdateThread(threadId, thread => thread with { IsArchived = isArchived });
        return Task.CompletedTask;
    }

    public Task SetMutedAsync(string threadId, bool isMuted, CancellationToken cancellationToken = default)
    {
        UpdateThread(threadId, thread => thread with { IsMuted = isMuted });
        return Task.CompletedTask;
    }

    private void UpdateThread(string threadId, Func<NotificationThread, NotificationThread> updater)
    {
        var changed = false;
        lock (_sync)
        {
            var index = _threads.FindIndex(t => t.Id == threadId);
            if (index >= 0)
            {
                _threads[index] = updater(_threads[index]);
                changed = true;
            }
        }

        if (changed)
        {
            ThreadsChanged?.Invoke();
        }
    }

    private static List<NotificationThread> BuildSeedThreads(DateTimeOffset now)
    {
        var maya = new Participant("Maya Patel", "@mpatel");
        var alex = new Participant("Alex Rivera", "@arivera");
        var priya = new Participant("Priya Nair", "@pnair");
        var sam = new Participant("Sam Chen", "@schen");
        var jordan = new Participant("Jordan Kim", "@jkim");
        var elena = new Participant("Elena Rostova", "@erostova");
        var ciBot = new Participant("GitHub Actions", "@github-actions");

        return
        [
            new(
                Id: "thread-mica-dpi",
                Title: "Fix Mica backdrop flicker on multi-monitor DPI switch",
                Sources: [NotificationSource.GitHub, NotificationSource.Teams, NotificationSource.Email],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-482-1",
                        Source: NotificationSource.GitHub,
                        Actor: sam,
                        Timestamp: now.AddHours(-5).AddMinutes(-22),
                        Headline: "opened pull request #482",
                        Body: "Re-binds the DesktopAcrylic/Mica controller target when WM_DPICHANGED fires across monitors with mismatched scale factors. Eliminates the 1-frame white flash during drag transitions."),
                    new ActivityEvent(
                        Id: "e-482-2",
                        Source: NotificationSource.GitHub,
                        Actor: sam,
                        Timestamp: now.AddHours(-5).AddMinutes(-18),
                        Headline: "requested your review",
                        Body: "Could you double-check the DispatcherQueue deferral inside BackdropHost? I want to be sure we don't leak the composition target on rapid window closes."),
                    new ActivityEvent(
                        Id: "e-482-3",
                        Source: NotificationSource.GitHub,
                        Actor: ciBot,
                        Timestamp: now.AddHours(-4).AddMinutes(-45),
                        Headline: "reported failing workflow Build & UI Tests (x64)",
                        Body: "1 test failed in BackdropTests.WindowMoveAcrossDpi_PreservesMicaController: expected non-null SystemBackdropConfiguration after WM_DPICHANGED.",
                        Kind: ActivityEventKind.CheckFailed),
                    new ActivityEvent(
                        Id: "e-482-4",
                        Source: NotificationSource.Email,
                        Actor: maya,
                        Timestamp: now.AddHours(-2).AddMinutes(-10),
                        Headline: "replied on Re: Multi-monitor Mica flicker customer report",
                        Body: "Looping in the design QA notes here — we reproduced this on Surface Laptop Studio docked to a 4K Dell monitor. Once PR #482 merges, we can sign off on the 0.9 visual polish gate."),
                    new ActivityEvent(
                        Id: "e-482-5",
                        Source: NotificationSource.GitHub,
                        Actor: sam,
                        Timestamp: now.AddMinutes(-34),
                        Headline: "pushed 2 commits and all 14 checks passed",
                        Body: "Fixed the configuration teardown ordering on window move and added a regression test covering 100% ↔ 175% DPI hops.",
                        Kind: ActivityEventKind.CheckPassed),
                    new ActivityEvent(
                        Id: "e-482-6",
                        Source: NotificationSource.Teams,
                        Actor: alex,
                        Timestamp: now.AddMinutes(-6),
                        Headline: "mentioned you in #winui-shell",
                        Body: "@Logan Just verified Sam's latest push on 150% + 100% dual monitors — zero flicker now! Ready for your final approval on #482 whenever you have 5 minutes."),
                ],
                LastActivityAt: now.AddMinutes(-6),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-gateway-503",
                Title: "API Gateway 503 spike in West US 2",
                Sources: [NotificationSource.Teams, NotificationSource.Email, NotificationSource.GitHub],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-904-1",
                        Source: NotificationSource.Email,
                        Actor: jordan,
                        Timestamp: now.AddHours(-1).AddMinutes(-40),
                        Headline: "opened Sev2 incident #904",
                        Body: "Elevated HTTP 503 responses (4.8% of sync requests) detected on notification-sync-westus2 ingress pool following connection pool exhaustion."),
                    new ActivityEvent(
                        Id: "e-904-2",
                        Source: NotificationSource.Teams,
                        Actor: priya,
                        Timestamp: now.AddHours(-1).AddMinutes(-12),
                        Headline: "posted triage summary in #inc-response",
                        Body: "Root cause narrowed to unbounded retry backoff on the webhook fan-out worker. Jordan is preparing a circuit-breaker cap; no data loss observed."),
                    new ActivityEvent(
                        Id: "e-904-3",
                        Source: NotificationSource.GitHub,
                        Actor: jordan,
                        Timestamp: now.AddMinutes(-42),
                        Headline: "merged pull request #489 into release/0.9",
                        Body: "Cap webhook retry concurrency to 64 in-flight connections per node and add jittered exponential backoff."),
                    new ActivityEvent(
                        Id: "e-904-4",
                        Source: NotificationSource.Teams,
                        Actor: jordan,
                        Timestamp: now.AddMinutes(-18),
                        Headline: "updated status in #inc-response",
                        Body: "Mitigation PR #489 deployed to canary and West US 2 ring 1 — 503 error rate is back below 0.1%. Monitoring for 30 more minutes before closing #904."),
                ],
                LastActivityAt: now.AddMinutes(-18),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-q3-design",
                Title: "Q3 Unified Inbox Design Sign-off",
                Sources: [NotificationSource.Email, NotificationSource.Calendar, NotificationSource.SharePoint, NotificationSource.Teams],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-des-1",
                        Source: NotificationSource.Email,
                        Actor: maya,
                        Timestamp: now.AddDays(-1).AddHours(-3),
                        Headline: "sent Unified Inbox detail pane exploration",
                        Body: "Sharing the updated master-detail proportions (380px list rail + elevated LayerFill timeline canvas) along with Light, Dark, and High Contrast token mappings for review before Thursday."),
                    new ActivityEvent(
                        Id: "e-des-2",
                        Source: NotificationSource.SharePoint,
                        Actor: maya,
                        Timestamp: now.AddHours(-3).AddMinutes(-15),
                        Headline: "edited Unified-Inbox-Fluent2-Spec.docx",
                        Body: "Added section 4.2 covering chronological activity grouping, cross-source deduplication, and responsive <860px single-pane navigation."),
                    new ActivityEvent(
                        Id: "e-des-3",
                        Source: NotificationSource.Calendar,
                        Actor: priya,
                        Timestamp: now.AddHours(-1).AddMinutes(-50),
                        Headline: "rescheduled Q3 Unified Inbox Design Sign-off",
                        Body: "Moved from 1:00 PM to 2:30 PM – 3:15 PM PT today so Sam can join after the WinUI platform sync. Conference Room: Studio B / Teams link attached."),
                    new ActivityEvent(
                        Id: "e-des-4",
                        Source: NotificationSource.Teams,
                        Actor: maya,
                        Timestamp: now.AddMinutes(-52),
                        Headline: "sent a message in Design Sign-off chat",
                        Body: "Heads up — I added a quick comparison of chronological vs. newest-first timeline sorting in the deck so we can finalize the default today."),
                ],
                LastActivityAt: now.AddMinutes(-52),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-sqlite-wal",
                Title: "Migrate notification store to SQLite WAL mode",
                Sources: [NotificationSource.GitHub, NotificationSource.Teams],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-476-1",
                        Source: NotificationSource.GitHub,
                        Actor: alex,
                        Timestamp: now.AddHours(-3).AddMinutes(-5),
                        Headline: "approved pull request #476",
                        Body: "Enabling WAL mode plus read-only snapshot connections cuts cold-start inbox load time from 190ms down to 34ms in my local benchmark. Clean migration path.",
                        Kind: ActivityEventKind.Approved),
                    new ActivityEvent(
                        Id: "e-476-2",
                        Source: NotificationSource.Teams,
                        Actor: alex,
                        Timestamp: now.AddHours(-2).AddMinutes(-44),
                        Headline: "messaged you directly",
                        Body: "Quick follow-up on #476: should we run PRAGMA wal_checkpoint(PASSIVE) on app suspend or rely on the default 1000-page auto-checkpoint?"),
                ],
                LastActivityAt: now.AddHours(-2).AddMinutes(-44),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-release-09",
                Title: "v0.9.0-preview Release Checklist & Sign-off",
                Sources: [NotificationSource.GitHub, NotificationSource.Email, NotificationSource.Teams],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-rel-1",
                        Source: NotificationSource.GitHub,
                        Actor: ciBot,
                        Timestamp: now.AddDays(-1).AddHours(-6),
                        Headline: "completed Release MSIX Packaging (x64 & ARM64)",
                        Body: "Built and signed Inbox_0.9.0.0_x64_arm64.msixbundle. All binary validation and WinAppSDK manifest checks passed.",
                        Kind: ActivityEventKind.CheckPassed),
                    new ActivityEvent(
                        Id: "e-rel-2",
                        Source: NotificationSource.Email,
                        Actor: priya,
                        Timestamp: now.AddDays(-1).AddHours(-4),
                        Headline: "requested release sign-off for v0.9.0-preview",
                        Body: "Security and accessibility scans are green. Once PR #482 lands in the release branch, please reply here or drop a thumbs-up in #releases to publish to the Insider ring."),
                    new ActivityEvent(
                        Id: "e-rel-3",
                        Source: NotificationSource.Teams,
                        Actor: elena,
                        Timestamp: now.AddHours(-6),
                        Headline: "posted security sign-off in #releases",
                        Body: "Completed threat-model delta review for local notification cache encryption. Security sign-off is green for v0.9.0-preview."),
                ],
                LastActivityAt: now.AddHours(-6),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-weekly-sync",
                Title: "Weekly WinUI Platform Sync — Notes & Action Items",
                Sources: [NotificationSource.Calendar, NotificationSource.SharePoint, NotificationSource.Email],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-sync-1",
                        Source: NotificationSource.Calendar,
                        Actor: priya,
                        Timestamp: now.AddDays(-1).AddHours(-2),
                        Headline: "shared recap for Weekly WinUI Platform Sync",
                        Body: "45 min meeting · 4 attendees. Key decision: standardize all preview builds on Windows App SDK 2.2.1 and keep pure-C# Reactor components aligned with Fluent 2 theme tokens."),
                    new ActivityEvent(
                        Id: "e-sync-2",
                        Source: NotificationSource.SharePoint,
                        Actor: priya,
                        Timestamp: now.AddDays(-1).AddHours(-1).AddMinutes(-40),
                        Headline: "assigned 2 tasks to you in Sync-Notes-W49.md",
                        Body: "1. Prototype unified inbox DI service layer with mock chronological data.\n2. Run accessibility & High Contrast verification across Light/Dark themes."),
                ],
                LastActivityAt: now.AddDays(-1).AddHours(-1).AddMinutes(-40),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-security-json",
                Title: "Dependabot: Upgrade System.Text.Json to 9.0.4",
                Sources: [NotificationSource.GitHub],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-sec-1",
                        Source: NotificationSource.GitHub,
                        Actor: ciBot,
                        Timestamp: now.AddDays(-2).AddHours(-5),
                        Headline: "opened pull request #471 bumping System.Text.Json",
                        Body: "Bumps System.Text.Json from 9.0.2 to 9.0.4 to address a recursion depth edge case when deserializing untrusted webhook payloads."),
                    new ActivityEvent(
                        Id: "e-sec-2",
                        Source: NotificationSource.GitHub,
                        Actor: elena,
                        Timestamp: now.AddDays(-2).AddHours(-1),
                        Headline: "approved pull request #471",
                        Body: "Desktop client isn't exposed, and server CI is already green on #471. Safe to batch-merge with the next maintenance train.",
                        Kind: ActivityEventKind.Approved),
                ],
                LastActivityAt: now.AddDays(-2).AddHours(-1),
                IsArchived: false,
                IsMuted: false),

            new(
                Id: "thread-hardware-refresh",
                Title: "FY27 Dev Workstation Refresh — Approved",
                Sources: [NotificationSource.Email, NotificationSource.Teams],
                Activities:
                [
                    new ActivityEvent(
                        Id: "e-hw-1",
                        Source: NotificationSource.Email,
                        Actor: priya,
                        Timestamp: now.AddDays(-4).AddHours(-3),
                        Headline: "approved request REQ-40918",
                        Body: "Approved Snapdragon X Elite test laptop for ARM64 WinUI testing. Tracking details will follow from Hardware Fulfillment."),
                    new ActivityEvent(
                        Id: "e-hw-2",
                        Source: NotificationSource.Teams,
                        Actor: priya,
                        Timestamp: now.AddDays(-3).AddHours(-5),
                        Headline: "forwarded shipment update",
                        Body: "Looks like the ARM64 device shipped today and is scheduled to arrive at Building 25 on Friday morning."),
                ],
                LastActivityAt: now.AddDays(-3).AddHours(-5),
                IsArchived: true,
                IsMuted: false),
        ];
    }
}
