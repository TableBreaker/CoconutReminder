using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using CoconutReminder.Models;
using CoconutReminder.Services;
using static CoconutReminder.Controls.UiHelpers;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace CoconutReminder.Controls;

public partial class SettingsPanel
{
    private string? _editingRepoKey;
    private bool _isUpdatingRepoForm;
    private bool _repoDisplayManuallyEdited;
    private bool _repoRemovedNoticeActive;

    private void ResetRepoForm_Click(object sender, RoutedEventArgs e)
    {
        ResetRepoFormToCreateMode();
        RebuildRepoManagerList();
        RepoKeyBox.Focus();
    }

    private void RefreshRepoFormLabels()
    {
        if (_editingRepoKey is not null)
        {
            RepoFormModeText.Text = L.Get("Str_Settings_RepoEditTitle");
            RepoFormHintText.Text = L.Get("Str_Settings_KeyImmutableHint");
            RepoSaveButton.Content = L.Get("Str_Settings_SaveChangesButton");
        }
        else
        {
            RepoFormModeText.Text = L.Get("Str_Settings_RepoAddTitle");
            RepoFormHintText.Text = _repoRemovedNoticeActive
                ? L.Get("Str_Settings_RepoRemovedHint")
                : L.Get("Str_Settings_SaveHint");
            RepoSaveButton.Content = L.Get("Str_Settings_AddRepoButton");
        }
    }

    private void ResetRepoFormToCreateMode()
    {
        _editingRepoKey = null;
        _repoDisplayManuallyEdited = false;
        _repoRemovedNoticeActive = false;
        _isUpdatingRepoForm = true;
        try
        {
            RefreshRepoFormLabels();
            RepoKeyBox.Text = string.Empty;
            RepoKeyBox.IsReadOnly = false;
            RepoKeyBox.Background = FreezeBrush("#F4EDE0");
            RepoDisplayNameBox.Text = string.Empty;
            RepoAliasesBox.Text = string.Empty;
            RepoColorBox.Text = "#7E93A6";
            RepoPinnedCheckBox.IsChecked = true;
            ClearRepoFormError();
        }
        finally
        {
            _isUpdatingRepoForm = false;
        }

        UpdateRepoFormPreview();
    }

    private void LoadRepoIntoForm(RepoDefinition repo)
    {
        _editingRepoKey = repo.Key;
        _repoDisplayManuallyEdited = true;
        _repoRemovedNoticeActive = false;
        _isUpdatingRepoForm = true;
        try
        {
            RefreshRepoFormLabels();
            RepoKeyBox.Text = repo.Key;
            RepoKeyBox.IsReadOnly = true;
            RepoKeyBox.Background = FreezeBrush("#EDE5D7");
            RepoDisplayNameBox.Text = repo.DisplayName;
            RepoAliasesBox.Text = string.Join(", ", repo.Aliases);
            RepoColorBox.Text = repo.Color;
            RepoPinnedCheckBox.IsChecked = repo.Pinned;
            ClearRepoFormError();
        }
        finally
        {
            _isUpdatingRepoForm = false;
        }

        RebuildRepoManagerList();
        UpdateRepoFormPreview();
    }

    private void RebuildRepoManagerList()
    {
        var repos = _repoStore.GetRepos();

        if (_editingRepoKey is not null && !repos.Any(r => string.Equals(r.Key, _editingRepoKey, StringComparison.OrdinalIgnoreCase)))
        {
            _editingRepoKey = null;
            _repoRemovedNoticeActive = true;
            RepoKeyBox.IsReadOnly = false;
            RepoKeyBox.Background = FreezeBrush("#F4EDE0");
            RefreshRepoFormLabels();
        }

        RepoManagerListControl.Items.Clear();
        foreach (var repo in repos)
        {
            RepoManagerListControl.Items.Add(BuildRepoManagerRow(repo));
        }

        RepoManagerEmptyText.Visibility = repos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildRepoManagerRow(RepoDefinition repo)
    {
        var theme = RepoPalette.FromHex(repo.Key, repo.DisplayName, repo.Color);
        bool isSelected = _editingRepoKey is not null &&
                          string.Equals(_editingRepoKey, repo.Key, StringComparison.OrdinalIgnoreCase);

        var labels = new StackPanel { Orientation = WpfOrientation.Horizontal };
        labels.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = theme.CreateAccentBrush(),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        labels.Children.Add(CreateLabelPill(theme.DisplayName, theme.CreateBadgeBgBrush(),
            theme.CreateSoftBorderBrush(), theme.CreateTextBrush()));
        if (repo.Pinned)
        {
            labels.Children.Add(CreateLabelPill(L.Get("Str_Settings_RepoPinnedPill"), FreezeBrush("#F0E8DA"),
                FreezeBrush("#D8C9B2"), FreezeBrush("#6E5945")));
        }

        string detail = repo.Aliases.Count > 0 ? L.Format("Str_Settings_RepoAliasCount", repo.Key, repo.Aliases.Count) : repo.Key;
        return BuildManagerRow(labels, detail, isSelected, L.Format("Str_Settings_DeleteRepoTooltip", repo.Key),
            () => LoadRepoIntoForm(repo), () =>
            {
                _repoStore.DeleteRepo(repo.Key);
                if (isSelected) ResetRepoFormToCreateMode();
            });
    }

    private void RepoKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        if (_editingRepoKey is null && !_repoDisplayManuallyEdited)
        {
            _isUpdatingRepoForm = true;
            try
            {
                RepoDisplayNameBox.Text = (RepoKeyBox.Text ?? string.Empty).Trim();
            }
            finally
            {
                _isUpdatingRepoForm = false;
            }
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoDisplayNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        if (_editingRepoKey is null)
        {
            _repoDisplayManuallyEdited = !string.IsNullOrWhiteSpace(RepoDisplayNameBox.Text);
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        ClearRepoFormError();
        UpdateRepoFormPreview();
    }

    private void RepoFormPreviewTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingRepoForm)
        {
            return;
        }

        UpdateRepoFormPreview();
    }

    private void RepoColorPickerButton_Click(object sender, RoutedEventArgs e)
    {
        var picked = PickColorWithDialog(RepoColorBox.Text);
        if (picked is not null)
        {
            RepoColorBox.Text = picked;
            ClearRepoFormError();
        }
    }

    private void SaveRepoButton_Click(object sender, RoutedEventArgs e)
    {
        var rawKey = _editingRepoKey ?? RepoKeyBox.Text;
        if (!RepoStore.TryNormalizeRepoKey(rawKey, out var normalizedKey, out var keyError))
        {
            ShowRepoFormError(keyError);
            RepoKeyBox.Focus();
            return;
        }

        if (!TagColorHelper.TryNormalizeHex(RepoColorBox.Text, out var normalizedColor, out _))
        {
            ShowRepoFormError(L.Format("Str_Settings_InvalidHexColor", "#7E93A6"));
            RepoColorBox.Focus();
            return;
        }

        var displayName = (RepoDisplayNameBox.Text ?? string.Empty).Trim();
        var aliases = RepoStore.ParseAliasesText(RepoAliasesBox.Text);
        bool pinned = RepoPinnedCheckBox.IsChecked == true;

        try
        {
            var saved = _repoStore.UpsertRepo(new UpsertRepoRequest
            {
                Key = normalizedKey,
                DisplayName = displayName,
                Color = normalizedColor,
                Aliases = aliases,
                Pinned = pinned
            });

            if (_editingRepoKey is null)
            {
                ResetRepoFormToCreateMode();
            }
            else
            {
                LoadRepoIntoForm(saved);
            }
        }
        catch (ArgumentException ex)
        {
            ShowRepoFormError(ex.Message);
        }
    }

    private void UpdateRepoFormPreview()
    {
        if (RepoPreviewBadge is null || RepoPresetColorsPanel is null || RepoColorSwatchPreview is null)
        {
            return;
        }

        var keyText = (RepoKeyBox.Text ?? string.Empty).Trim();
        var displayText = (RepoDisplayNameBox.Text ?? string.Empty).Trim();
        var previewLabel = !string.IsNullOrEmpty(displayText)
            ? displayText
            : (!string.IsNullOrEmpty(keyText) ? keyText : "web-app");

        bool pinned = RepoPinnedCheckBox.IsChecked == true;
        bool validColor = TagColorHelper.TryNormalizeHex(RepoColorBox.Text, out var normalizedHex, out _);
        string effectiveHex = validColor ? normalizedHex : RepoPalette.DefaultAccentHex;

        var theme = RepoPalette.FromHex(
            string.IsNullOrEmpty(keyText) ? "preview" : keyText,
            previewLabel,
            effectiveHex);

        RepoColorSwatchPreview.Background = theme.CreateAccentBrush();
        RepoColorSwatchPreview.BorderBrush = validColor ? FreezeBrush("#D6C8B4") : FreezeBrush("#BC6C5E");

        RepoPreviewDisc.Fill = BuildMiniBubbleGradient(theme.GradientTopColor, theme.GradientMidColor, theme.GradientEdgeColor);
        RepoPreviewDisc.Stroke = theme.CreateAccentBrush();
        RepoPreviewGlow.Fill = BuildPreviewHaloBrush(theme.AccentColor);

        RepoPreviewBadgeText.Text = theme.DisplayName;
        RepoPreviewBadgeText.Foreground = theme.CreateTextBrush();
        RepoPreviewBadge.Background = theme.CreateBadgeBgBrush();
        RepoPreviewBadge.BorderBrush = theme.CreateSoftBorderBrush();
        RepoPreviewPinnedText.Text = pinned
            ? L.Get("Str_Settings_RepoPinnedPreview")
            : L.Get("Str_Settings_RepoDynamicPreview");

        RebuildPresetColorDots(
            RepoPresetColorsPanel,
            RepoPalette.MorandiPresets,
            validColor ? normalizedHex : null,
            hex =>
            {
                RepoColorBox.Text = hex;
                ClearRepoFormError();
            });

        if (!validColor && !string.IsNullOrWhiteSpace(RepoColorBox.Text))
        {
            ShowRepoFormError(L.Format("Str_Settings_InvalidColorFormat", "#7E93A6"));
        }
    }

    private void ShowRepoFormError(string message)
    {
        RepoFormErrorText.Text = message;
        RepoFormErrorText.Visibility = Visibility.Visible;
    }

    private void ClearRepoFormError()
    {
        RepoFormErrorText.Text = string.Empty;
        RepoFormErrorText.Visibility = Visibility.Collapsed;
    }
}
