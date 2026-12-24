using System.Windows;
using System.Windows.Media;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Controls;

public partial class AgentBadge : System.Windows.Controls.UserControl
{
    private static readonly Lazy<Dictionary<string, ImageSource>> Icons = new(() =>
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri("/CoconutReminder;component/Assets/HarnessIcons.xaml", UriKind.Relative)
        };
        return resources.Keys.Cast<string>().ToDictionary(key => key, key => (ImageSource)resources[key]);
    });

    private bool _expanded;

    public AgentBadge() => InitializeComponent();

    private static string IconKey(string harness) => harness.Trim().ToLowerInvariant() switch
    {
        "agy" => "antigravity",
        "claude-code" or "claude code" or "claude-agent-teams" => "claude",
        "gemini-cli" => "gemini",
        "opencode2" => "opencode",
        var key => key
    };

    internal static string HarnessName(string harness) => IconKey(harness) switch
    {
        "codex" => "Codex",
        "grok" => "Grok",
        "antigravity" => "Antigravity",
        "claude" => "Claude Code",
        "gemini" => "Gemini",
        "opencode" => "OpenCode",
        _ => harness
    };

    internal static string ModelName(string model)
    {
        var parts = model.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return model;
        var prefix = parts[0] switch
        {
            "gpt" => "GPT-",
            "grok" => "Grok ",
            "gemini" => "Gemini ",
            "claude" => "Claude ",
            _ => null
        };
        if (prefix is null) return model;
        return prefix + string.Join(' ', parts.Skip(1).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    internal void Bind(AgentInfo? agent, RepoTheme theme, bool expanded = false)
    {
        Visibility = agent is null ? Visibility.Collapsed : Visibility.Visible;
        if (agent is null) return;

        _expanded = expanded;
        var harness = HarnessName(agent.Harness);
        Logo.Source = Icons.Value.GetValueOrDefault(IconKey(agent.Harness));
        Logo.Visibility = Logo.Source is null ? Visibility.Collapsed : Visibility.Visible;
        var model = string.IsNullOrWhiteSpace(agent.Model) ? null : ModelName(agent.Model);
        ModelText.Text = model is null ? harness : Logo.Source is null && !expanded ? $"{harness} · {model}" : model;
        ModelText.FontSize = expanded ? 12 : 9.5;
        ModelText.TextWrapping = expanded ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ModelText.ToolTip = agent.Model;
        Logo.ToolTip = harness;
        EffortBadge.Background = theme.CreateBadgeBgBrush();
        EffortBadge.MaxWidth = expanded ? 96 : 50;
        EffortBadge.Padding = new Thickness(expanded ? 5 : 3, 1, expanded ? 5 : 3, 1);
        EffortBadge.Margin = new Thickness(expanded ? 6 : 3, 0, 0, 0);
        EffortBadge.ToolTip = agent.Effort;
        EffortText.Foreground = theme.CreateTextBrush();
        EffortText.FontSize = expanded ? 10.5 : 9;
        var effort = agent.Effort?.Trim();
        var label = effort?.ToLowerInvariant() switch
        {
            "minimal" => L.Get("Str_Effort_Minimal"),
            "low" => L.Get("Str_Effort_Low"),
            "medium" => L.Get(expanded ? "Str_Effort_Medium" : "Str_Effort_MediumShort"),
            "high" => L.Get("Str_Effort_High"),
            "xhigh" => L.Get("Str_Effort_XHigh"),
            "ultra" => L.Get("Str_Effort_Ultra"),
            "persistent" => L.Get("Str_Effort_Persistent"),
            _ => effort
        };
        EffortText.Text = expanded && L.IsChinese && label != effort ? $"{label} {effort}" : label;
        InvalidateMeasure();
    }

    protected override System.Windows.Size MeasureOverride(System.Windows.Size constraint)
    {
        // The title and status measure first. This row gets only the remaining space.
        bool compact = !_expanded && (constraint.Width < 100 || constraint.Height < 20);
        bool fits = !compact || (Logo.Source is not null && constraint.Width >= 13 && constraint.Height >= 14);
        Row.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
        Row.Margin = new Thickness(0, _expanded ? 3 : compact ? 1 : 5, 0, 0);
        Logo.Height = Logo.Width = _expanded ? 17 : 13;
        Logo.Margin = new Thickness(0, 0, compact ? 0 : _expanded ? 6 : 3, 0);
        ModelText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        EffortBadge.Visibility = !compact && !string.IsNullOrEmpty(EffortText.Text)
            ? Visibility.Visible : Visibility.Collapsed;
        return base.MeasureOverride(constraint);
    }
}
