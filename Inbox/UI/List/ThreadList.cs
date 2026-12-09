using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadListProps(
    IReadOnlyList<NotificationThread> Threads,
    string? SelectedThreadId,
    bool IsNarrowLayout,
    bool IsCompactDensity,
    string TrimmedQuery,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    Action<string> OnSelectThread,
    Action<string, bool> OnToggleMute,
    Action<string, bool> OnToggleArchive);

/// <summary>
/// Virtualized thread list built on Reactor's templated ListView<T>, giving native Windows 11
/// selection indicator styling, keyboard navigation, and per-row context menus with zero manual
/// ContainerContentChanging or Style hacks.
/// </summary>
internal sealed class ThreadList : Component<ThreadListProps>
{
    public override Element Render()
    {
        var p = Props;
        var selectedIdx = -1;
        if (!p.IsNarrowLayout && p.SelectedThreadId is not null)
        {
            for (var i = 0; i < p.Threads.Count; i++)
            {
                if (p.Threads[i].Id == p.SelectedThreadId)
                {
                    selectedIdx = i;
                    break;
                }
            }
        }

        var listView = ListView(
                p.Threads,
                keySelector: t => t.Id,
                viewBuilder: (thread, _) =>
                    ThreadRow.Build(thread, p.Now, p.IsCompactDensity, p.IsNarrowLayout, p.TrimmedQuery)
                        .WithContextFlyout(MenuItems(
                            ThreadActions.BuildContextMenu(thread, p.OnToggleMute, p.OnToggleArchive)))
                        .AutomationName(ThreadRow.AccessibleName(thread, p.Now))) with
            {
                SelectionMode = p.IsNarrowLayout
                    ? ListViewSelectionMode.None
                    : ListViewSelectionMode.Single,
                SelectedIndex = selectedIdx,
                OnSelectedIndexChanged = idx =>
                {
                    if (!p.IsNarrowLayout && idx >= 0 && idx < p.Threads.Count)
                    {
                        var thread = p.Threads[idx];
                        if (thread.Id != p.SelectedThreadId)
                        {
                            p.OnSelectThread(thread.Id);
                        }
                    }
                },
                OnItemClick = thread =>
                {
                    if (p.IsNarrowLayout && thread is not null)
                    {
                        p.OnSelectThread(thread.Id);
                    }
                },
            };

        return listView
            .Ref(p.ListRef)
            .Padding(4, 4, 4, 8)
            .OnMount(el =>
            {
                // Keyboard ContextRequested (Shift+F10 / Menu key) originates on the focused ListViewItem
                // and bubbles upward, skipping the inner row Border's ContextFlyout. Forward it cleanly.
                if (el is ListView lv)
                {
                    lv.ContextRequested += (_, args) =>
                    {
                        if (!args.Handled &&
                            args.OriginalSource is ListViewItem { ContentTemplateRoot: ContentControl { Content: FrameworkElement row } } &&
                            row.ContextFlyout is { } flyout)
                        {
                            flyout.ShowAt(row);
                            args.Handled = true;
                        }
                    };
                }
            })
            .OnPreviewKeyDown((sender, e) =>
            {
                // Resolve the actually focused ListViewItem rather than SelectedIndex so Delete works
                // accurately in narrow mode (SelectionMode.None) and when Ctrl+Arrow moves focus off selection.
                if (e.Key == VirtualKey.Delete &&
                    sender is ListView lv &&
                    e.OriginalSource is ListViewItem lvi &&
                    lv.IndexFromContainer(lvi) is var focusedIdx and >= 0 &&
                    focusedIdx < p.Threads.Count &&
                    !p.Threads[focusedIdx].IsArchived)
                {
                    p.OnToggleArchive(p.Threads[focusedIdx].Id, true);
                    e.Handled = true;
                }
            })
            .AutomationId("NotificationListView")
            .AutomationName("Unified notifications list");
    }
}
