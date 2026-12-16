using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Inbox.UI.Detail;

internal static class GitHubLinks
{
    // Keep the text readable when GitHub has no profile for a commit author
    // or no permalink for a particular timeline event.
    public static Inline Text(string text, Uri? target, string? name = null, bool strong = false, bool code = false)
    {
        var run = new Run { Text = text };
        if (strong) run.FontWeight = FontWeights.SemiBold;
        if (code) run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        if (target == null) return run;

        var link = new Hyperlink { NavigateUri = target, UnderlineStyle = UnderlineStyle.None };
        link.Inlines.Add(run);
        AutomationProperties.SetName(link, name ?? text);
        ToolTipService.SetToolTip(link, target.AbsoluteUri);
        return link;
    }
}
