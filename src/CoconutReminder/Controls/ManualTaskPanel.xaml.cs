using System.Windows;
using CoconutReminder.Models;
using CoconutReminder.Services;

namespace CoconutReminder.Controls;

public partial class ManualTaskPanel : System.Windows.Controls.UserControl
{
    public bool IsOpen => Visibility == Visibility.Visible;
    public event Action<CreateOrUpsertTaskRequest>? Submitted;

    public ManualTaskPanel() => InitializeComponent();

    public void Open(string selectedRepo, IEnumerable<string> projects, IEnumerable<TagDefinition> tags)
    {
        AddNameBox.Clear();
        AddDetailBox.Clear();
        AddUrlBox.Clear();
        AddStatusCombo.SelectedIndex = 0;
        AddSuspendedCheckBox.IsChecked = false;
        MoreOptions.IsExpanded = false;
        InputError.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        RefreshProjects(projects, selectedRepo == "all" ? "" : selectedRepo);
        RefreshTags(tags, TaskKindNormalizer.General);
        FormScroll.ScrollToTop();
        Dispatcher.BeginInvoke(() => { if (IsOpen) AddNameBox.Focus(); });
    }

    public void RefreshProjects(IEnumerable<string> projects, string? preferred = null)
    {
        var draft = preferred ?? AddRepoCombo.Text;
        AddRepoCombo.ItemsSource = projects.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        AddRepoCombo.Text = draft;
    }

    public void RefreshTags(IEnumerable<TagDefinition> tags, string? preferred = null)
    {
        var draft = preferred ?? AddTagCombo.SelectedValue as string;
        var options = new List<TagDefinition> { new() { Key = TaskKindNormalizer.General, Label = L.Get("Str_Manual_NoTag") } };
        options.AddRange(tags);
        AddTagCombo.ItemsSource = options;
        AddTagCombo.SelectedValue = draft;
        if (AddTagCombo.SelectedIndex < 0) AddTagCombo.SelectedIndex = 0;
    }

    public void Close() => Visibility = Visibility.Collapsed;
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
    private void ConfirmAddTask_Click(object sender, RoutedEventArgs e) => Submit();

    private void AddNameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        Submit();
    }

    private void Submit()
    {
        var name = AddNameBox.Text.Trim();
        if (name.Length == 0)
        {
            AddNameBox.Focus();
            return;
        }

        var url = AddUrlBox.Text.Trim();
        if (url.Length != 0 && !TaskKindNormalizer.TryGetSafeHttpUrl(url, out _))
        {
            MoreOptions.IsExpanded = true;
            InputError.Text = L.Get("Str_Manual_InvalidUrl");
            InputError.Visibility = Visibility.Visible;
            AddUrlBox.Focus();
            InputError.BringIntoView();
            return;
        }

        Submitted?.Invoke(new CreateOrUpsertTaskRequest
        {
            Repo = string.IsNullOrWhiteSpace(AddRepoCombo.Text) ? "other" : AddRepoCombo.Text.Trim(),
            Name = name,
            Kind = AddTagCombo.SelectedValue as string,
            Url = url.Length == 0 ? null : url,
            Detail = string.IsNullOrWhiteSpace(AddDetailBox.Text) ? null : AddDetailBox.Text.Trim(),
            Status = (AddStatusCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string,
            IsSuspended = AddSuspendedCheckBox.IsChecked == true,
            Source = "manual"
        });
        Close();
    }
}
