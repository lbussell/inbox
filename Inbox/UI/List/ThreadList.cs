using Inbox.Models;
using Inbox.State;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadListProps(
    IReadOnlyList<NotificationThread> Threads,
    string? SelectedThreadId,
    bool IsNarrowLayout,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    InboxActions Actions);

internal sealed class ThreadList : Component<ThreadListProps>
{
    public override Element Render()
    {
        var p = Props;
        var selectedIndex = -1;
        if (!p.IsNarrowLayout && p.SelectedThreadId != null)
        {
            for (var i = 0; i < p.Threads.Count; i++)
            {
                if (p.Threads[i].Id != p.SelectedThreadId) continue;
                selectedIndex = i;
                break;
            }
        }

        var listView = ListView(
                p.Threads,
                keySelector: t => t.Id,
                viewBuilder: (thread, _) => ThreadRow.Build(thread, p.Now, p.Actions)) with
            {
                SelectionMode = p.IsNarrowLayout ? ListViewSelectionMode.None : ListViewSelectionMode.Single,
                SelectedIndex = selectedIndex,
                OnSelectedIndexChanged = idx =>
                {
                    if (!p.IsNarrowLayout && idx >= 0 && idx < p.Threads.Count &&
                        p.Threads[idx].Id != p.SelectedThreadId)
                        p.Actions.SelectThread(p.Threads[idx].Id);
                },
                OnItemClick = thread =>
                {
                    if (p.IsNarrowLayout && thread != null) p.Actions.SelectThread(thread.Id);
                },
            };

        return listView.Ref(p.ListRef)
            .Padding(4, 4, 4, 8)
            .AutomationId("NotificationListView")
            .AutomationName("GitHub notifications");
    }
}
