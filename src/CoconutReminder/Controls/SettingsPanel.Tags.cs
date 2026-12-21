using System.Windows;
using System.Windows.Controls;
using CoconutReminder.Models;
using CoconutReminder.Services;
using static CoconutReminder.Controls.UiHelpers;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace CoconutReminder.Controls;

public partial class SettingsPanel
{
    private string? _editingTagKey;
    private bool _isUpdatingTagForm;
    private bool _tagKeyManuallyEdited;

    private void ResetTagForm_Click(object sender, RoutedEventArgs e)
    {
        ResetTagFormToCreateMode();
        RebuildTagManagerList();
        TagLabelBox.Focus();
    }

    private void UseMrPreset_Click(object sender, RoutedEventArgs e)
    {
        ResetTagFormToCreateMode(TagStore.CreateMrMergePreset());
        RebuildTagManagerList();
        TagLabelBox.Focus();
    }

    private void ResetTagFormToCreateMode(UpsertTagRequest? preset = null)
    {
        _editingTagKey = null;
        _tagKeyManuallyEdited = preset is not null;
        _isUpdatingTagForm = true;
        try
        {
            TagFormModeText.Text = "新增标签";
            TagFormHintText.Text = preset is null ? "保存后生效" : "已填入 MR 模板，保存后生效";
            TagSaveButton.Content = "添加标签";
            TagLabelBox.Text = preset?.Label ?? string.Empty;
            TagKeyBox.Text = preset?.Key ?? string.Empty;
            TagKeyBox.IsReadOnly = false;
            TagKeyBox.Background = FreezeBrush("#F4EDE0");
            TagColorBox.Text = preset?.Color ?? "#C97E6D";
            TagHighlightRingCheckBox.IsChecked = preset?.HighlightRing ?? false;
            ClearTagFormError();
        }
        finally
        {
            _isUpdatingTagForm = false;
        }

        UpdateTagFormPreview();
    }

    private void LoadTagIntoForm(TagDefinition tag)
    {
        _editingTagKey = tag.Key;
        _tagKeyManuallyEdited = true;
        _isUpdatingTagForm = true;
        try
        {
            TagFormModeText.Text = "编辑标签";
            TagFormHintText.Text = "标识不可修改";
            TagSaveButton.Content = "保存修改";
            TagLabelBox.Text = tag.Label;
            TagKeyBox.Text = tag.Key;
            TagKeyBox.IsReadOnly = true;
            TagKeyBox.Background = FreezeBrush("#EDE5D7");
            TagColorBox.Text = tag.Color;
            TagHighlightRingCheckBox.IsChecked = tag.HighlightRing;
            ClearTagFormError();
        }
        finally
        {
            _isUpdatingTagForm = false;
        }

        RebuildTagManagerList();
        UpdateTagFormPreview();
    }

    private void RebuildTagManagerList()
    {
        var tags = _tagStore.GetTags();

        if (_editingTagKey is not null && !tags.Any(t => string.Equals(t.Key, _editingTagKey, StringComparison.OrdinalIgnoreCase)))
        {
            // A remote deletion should not discard a draft currently being edited.
            _editingTagKey = null;
            TagKeyBox.IsReadOnly = false;
            TagKeyBox.Background = FreezeBrush("#F4EDE0");
            TagFormModeText.Text = "新增标签";
            TagFormHintText.Text = "原标签已移除，可重新添加";
            TagSaveButton.Content = "添加标签";
        }

        TagManagerListControl.Items.Clear();
        foreach (var tag in tags)
        {
            TagManagerListControl.Items.Add(BuildTagManagerRow(tag));
        }

        TagManagerEmptyText.Visibility = tags.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MrPresetButton.Visibility = _editingTagKey is null && !tags.Any(t => t.Key == TaskKindNormalizer.MrMerge)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildTagManagerRow(TagDefinition tag)
    {
        var style = TagColorHelper.DeriveVisualStyle(tag.Key, tag.Label, tag.Color, tag.HighlightRing);
        bool isSelected = _editingTagKey is not null &&
                          string.Equals(_editingTagKey, tag.Key, StringComparison.OrdinalIgnoreCase);

        var labels = new StackPanel { Orientation = WpfOrientation.Horizontal };
        labels.Children.Add(CreateLabelPill(style.Label, style.CreateBadgeBackgroundBrush(),
            style.CreateBadgeBorderBrush(), style.CreateBadgeForegroundBrush()));
        if (tag.HighlightRing)
        {
            labels.Children.Add(CreateLabelPill("双环", FreezeBrush("#F0E8DA"),
                style.CreateBadgeBorderBrush(), style.CreateBadgeForegroundBrush()));
        }

        return BuildManagerRow(labels, tag.Key, isSelected, $"删除标签 {tag.Key}",
            () => LoadTagIntoForm(tag), () =>
            {
                _tagStore.DeleteTag(tag.Key);
                if (isSelected) ResetTagFormToCreateMode();
            });
    }

    private void TagLabelBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        if (_editingTagKey is null && !_tagKeyManuallyEdited)
        {
            var suggested = SuggestKeyFromAsciiLabel(TagLabelBox.Text);
            if (!string.IsNullOrEmpty(suggested))
            {
                _isUpdatingTagForm = true;
                try
                {
                    TagKeyBox.Text = suggested;
                }
                finally
                {
                    _isUpdatingTagForm = false;
                }
            }
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagKeyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        if (_editingTagKey is null)
        {
            _tagKeyManuallyEdited = !string.IsNullOrWhiteSpace(TagKeyBox.Text);
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagColorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        ClearTagFormError();
        UpdateTagFormPreview();
    }

    private void TagFormPreviewTrigger_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _isUpdatingTagForm)
        {
            return;
        }

        UpdateTagFormPreview();
    }

    private void TagColorPickerButton_Click(object sender, RoutedEventArgs e)
    {
        var picked = PickColorWithDialog(TagColorBox.Text);
        if (picked is not null)
        {
            TagColorBox.Text = picked;
            ClearTagFormError();
        }
    }

    private void SaveTagButton_Click(object sender, RoutedEventArgs e)
    {
        var rawKey = _editingTagKey ?? TagKeyBox.Text;
        if (!TagStore.TryNormalizeTagKey(rawKey, out var normalizedKey, out var keyError))
        {
            ShowTagFormError(keyError);
            TagKeyBox.Focus();
            return;
        }

        if (!TagColorHelper.TryNormalizeHex(TagColorBox.Text, out var normalizedColor, out _))
        {
            ShowTagFormError("请输入合法的 #RGB 或 #RRGGBB Hex 颜色（例如 #C97E6D）");
            TagColorBox.Focus();
            return;
        }

        var rawLabel = (TagLabelBox.Text ?? string.Empty).Trim();
        bool highlightRing = TagHighlightRingCheckBox.IsChecked == true;

        try
        {
            var saved = _tagStore.UpsertTag(new UpsertTagRequest
            {
                Key = normalizedKey,
                Label = rawLabel,
                Color = normalizedColor,
                HighlightRing = highlightRing
            });

            if (_editingTagKey is null)
            {
                ResetTagFormToCreateMode();
            }
            else
            {
                LoadTagIntoForm(saved);
            }
        }
        catch (ArgumentException ex)
        {
            ShowTagFormError(ex.Message);
        }
    }

    private void UpdateTagFormPreview()
    {
        if (TagPreviewBadge is null || TagPresetColorsPanel is null || TagColorSwatchPreview is null)
        {
            return;
        }

        var labelText = (TagLabelBox.Text ?? string.Empty).Trim();
        var keyText = (TagKeyBox.Text ?? string.Empty).Trim();
        var previewLabel = !string.IsNullOrEmpty(labelText)
            ? labelText
            : (!string.IsNullOrEmpty(keyText) ? keyText : "预览");

        bool highlight = TagHighlightRingCheckBox.IsChecked == true;
        bool validColor = TagColorHelper.TryNormalizeHex(TagColorBox.Text, out var normalizedHex, out _);

        string effectiveHex = validColor ? normalizedHex : TagColorHelper.FallbackAccentHex;
        var style = TagColorHelper.DeriveVisualStyle(
            string.IsNullOrEmpty(keyText) ? "preview" : keyText,
            previewLabel,
            effectiveHex,
            highlight);

        TagColorSwatchPreview.Background = style.CreateAccentBrush();
        TagColorSwatchPreview.BorderBrush = validColor ? FreezeBrush("#D6C8B4") : FreezeBrush("#BC6C5E");

        TagPreviewBadgeText.Text = style.Label;
        TagPreviewBadgeText.Foreground = style.CreateBadgeForegroundBrush();
        TagPreviewBadge.Background = style.CreateBadgeBackgroundBrush();
        TagPreviewBadge.BorderBrush = style.CreateBadgeBorderBrush();

        if (highlight)
        {
            TagPreviewDoubleRing.Stroke = style.CreateAccentBrush();
            TagPreviewDoubleRing.Visibility = Visibility.Visible;
            TagPreviewGlowRing.Fill = BuildPreviewHaloBrush(style.AccentColor);
            TagPreviewGlowRing.Visibility = Visibility.Visible;
            TagPreviewRingText.Text = "双环已开";
        }
        else
        {
            TagPreviewDoubleRing.Visibility = Visibility.Collapsed;
            TagPreviewGlowRing.Visibility = Visibility.Collapsed;
            TagPreviewRingText.Text = "仅胶囊";
        }

        RebuildPresetColorDots(
            TagPresetColorsPanel,
            TagColorHelper.MorandiPresets,
            validColor ? normalizedHex : null,
            hex =>
            {
                TagColorBox.Text = hex;
                ClearTagFormError();
            });

        if (!validColor && !string.IsNullOrWhiteSpace(TagColorBox.Text))
        {
            ShowTagFormError("颜色格式应为 #RGB 或 #RRGGBB（例如 #C97E6D）");
        }
    }

    private void ShowTagFormError(string message)
    {
        TagFormErrorText.Text = message;
        TagFormErrorText.Visibility = Visibility.Visible;
    }

    private void ClearTagFormError()
    {
        TagFormErrorText.Text = string.Empty;
        TagFormErrorText.Visibility = Visibility.Collapsed;
    }

    private static string SuggestKeyFromAsciiLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return string.Empty;
        }

        var chars = new List<char>(label.Length);
        bool lastUnderscore = false;
        foreach (char c in label.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                chars.Add(c);
                lastUnderscore = false;
            }
            else if ((c == '_' || c == '-' || c == ' ') && chars.Count > 0 && !lastUnderscore)
            {
                chars.Add('_');
                lastUnderscore = true;
            }
        }

        while (chars.Count > 0 && chars[^1] == '_')
        {
            chars.RemoveAt(chars.Count - 1);
        }

        return new string(chars.ToArray());
    }
}
