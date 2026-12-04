using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using BeMusicSeeker.Properties;

namespace BeMusicSeeker.Views;

/// <summary>
/// アプリのテーマ resource に従う message box 表示部品です。OS native dialog では表せないテーマ色を通常運用中の確認に使います。
/// </summary>
internal static class ThemedMessageBox
{
    /// <summary>
    /// テーマ付き message box を表示し、legacy message box と同じ結果だけを返します。
    /// </summary>
    /// <param name="owner">owner window。</param>
    /// <param name="messageBoxText">表示する本文。</param>
    /// <param name="caption">dialog title。</param>
    /// <param name="button">表示するボタン。</param>
    /// <param name="icon">表示する icon。</param>
    /// <param name="defaultResult">既定の結果。</param>
    /// <param name="options">WPF message box option。</param>
    /// <returns>legacy message box 互換の結果。</returns>
    public static MessageBoxResult Show(Window owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None, MessageBoxOptions options = MessageBoxOptions.None)
    {
        return ShowWithStatus(owner, messageBoxText, caption, button, icon, defaultResult, options).MessageBoxResult;
    }

    /// <summary>
    /// テーマ付き message box を表示し、ボタン選択と window close を区別できる結果を返します。
    /// </summary>
    /// <param name="owner">owner window。</param>
    /// <param name="messageBoxText">表示する本文。</param>
    /// <param name="caption">dialog title。</param>
    /// <param name="button">表示するボタン。</param>
    /// <param name="icon">表示する icon。</param>
    /// <param name="defaultResult">既定の結果。</param>
    /// <param name="options">WPF message box option。</param>
    /// <param name="warningMessageBoxText">本文とは別に警告色で表示する補助本文。</param>
    /// <param name="modalScopeFactory">表示中の modal window を owner として登録する境界。省略時は scope を追加しません。</param>
    /// <param name="acknowledgmentText">肯定前にチェックを求める文言。省略時はチェック欄を表示しません。</param>
    /// <returns>message box の表示結果。</returns>
    internal static ThemedMessageBoxResponse ShowWithStatus(Window owner, string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon, MessageBoxResult defaultResult = MessageBoxResult.None, MessageBoxOptions options = MessageBoxOptions.None, string warningMessageBoxText = null, Func<Window, IDisposable> modalScopeFactory = null, string acknowledgmentText = null)
    {
        MessageBoxResult result = NormalizeDefaultResult(button, defaultResult);
        bool wasButtonSelected = false;
        Window dialog = BuildDialogForPresentation(owner, messageBoxText, caption, button, icon, result, warningMessageBoxText, delegate (MessageBoxResult selected)
        {
            result = selected;
            wasButtonSelected = true;
        }, acknowledgmentText);

        if ((options & MessageBoxOptions.RightAlign) == MessageBoxOptions.RightAlign)
        {
            dialog.FlowDirection = FlowDirection.RightToLeft;
        }

        IDisposable modalScope = modalScopeFactory?.Invoke(dialog);
        try
        {
            bool? dialogResult = dialog.ShowDialog();
            if (dialogResult == true && wasButtonSelected)
            {
                return new ThemedMessageBoxResponse(result, closedWithoutSelection: false);
            }

            return new ThemedMessageBoxResponse(NormalizeDefaultResult(button, defaultResult), closedWithoutSelection: true);
        }
        finally
        {
            modalScope?.Dispose();
        }
    }

    /// <summary>
    /// 表示ボタンで選択できない既定値を、window close 時にも安全に返せる結果へ補正します。
    /// </summary>
    /// <param name="button">表示するボタン構成。</param>
    /// <param name="defaultResult">呼び出し側が指定した既定の結果。</param>
    /// <returns>指定ボタン構成で有効な既定の結果。</returns>
    internal static MessageBoxResult NormalizeDefaultResult(MessageBoxButton button, MessageBoxResult defaultResult)
    {
        if (IsValidResultForButton(button, defaultResult))
        {
            return defaultResult;
        }

        return button switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.None,
        };
    }

    /// <summary>
    /// message box 結果が処理続行を表すかどうかを返します。OK/Yes の違いを上位 route から隠すために使います。
    /// </summary>
    /// <param name="result">message box の結果。</param>
    /// <returns>処理続行を表す結果なら true。</returns>
    internal static bool IsAffirmative(MessageBoxResult result)
    {
        return result == MessageBoxResult.OK || result == MessageBoxResult.Yes;
    }

    /// <summary>
    /// message box 結果を確認応答の nullable bool へ変換します。Cancel/close を明示的な拒否と区別するために使います。
    /// </summary>
    /// <param name="result">message box の結果。</param>
    /// <returns>肯定なら true、否定なら false、キャンセルまたは close なら null。</returns>
    internal static bool? ToConfirmationResponse(MessageBoxResult result)
    {
        return result switch
        {
            MessageBoxResult.OK or MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            MessageBoxResult.Cancel or MessageBoxResult.None => null,
            _ => null,
        };
    }

    /// <summary>
    /// <see cref="ShowWithStatus"/> がモーダル表示する共通ダイアログを構築します。
    /// 本文の余白はスクロール領域、アイコンと操作の余白は固定領域が所有し、本番と表示検証で同じ構造を使います。
    /// </summary>
    /// <param name="owner">owner window, if one exists.</param>
    /// <param name="messageBoxText">message text.</param>
    /// <param name="caption">dialog title.</param>
    /// <param name="button">button configuration.</param>
    /// <param name="icon">message icon.</param>
    /// <param name="initialResult">initial default result used for keyboard defaults.</param>
    /// <param name="warningMessageBoxText">optional warning text shown below the message.</param>
    /// <param name="setResult">callback that receives the selected result.</param>
    /// <param name="acknowledgmentText">肯定前にチェックを求める文言。省略時はチェック欄を表示しません。</param>
    /// <returns>表示前の本番ダイアログ。</returns>
    internal static Window BuildDialogForPresentation(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult initialResult,
        string warningMessageBoxText,
        Action<MessageBoxResult> setResult,
        string acknowledgmentText = null)
    {
        var dialog = new ThemedWindow
        {
            Title = caption ?? string.Empty,
            Width = 460,
            MinWidth = 360,
            MaxWidth = 720,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        if (owner != null)
        {
            dialog.Owner = owner;
        }
        EnsureCanonicalDialogResources(dialog);
        dialog.SetResourceReference(Control.BackgroundProperty, "App.DialogBackgroundBrush");
        dialog.SetResourceReference(Control.ForegroundProperty, "App.TextBrush");

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBlock = new AppFontIcon
        {
            FontSize = 24,
            Width = 32,
            Margin = new Thickness(16, 16, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        iconBlock.SetResourceReference(FrameworkElement.StyleProperty, "App.Canonical.FontIconStyle");
        string iconGlyphKey = GetIconGlyphResourceKey(icon);
        if (iconGlyphKey.Length > 0)
        {
            iconBlock.SetResourceReference(AppFontIcon.GlyphProperty, iconGlyphKey);
        }
        iconBlock.SetResourceReference(AppFontIcon.ForegroundProperty, GetIconBrushKey(icon));
        Grid.SetRow(iconBlock, 0);
        Grid.SetColumn(iconBlock, 0);
        layout.Children.Add(iconBlock);

        var document = new FlowDocument(new Paragraph(new Run(messageBoxText ?? string.Empty)) { Margin = new Thickness(0) })
        {
            PagePadding = new Thickness(8, 16, 16, 16),
            FontSize = dialog.FontSize,
        };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, Models.AppFontService.UiResourceKey);
        document.SetResourceReference(FlowDocument.ForegroundProperty, "App.TextBrush");
        if (!string.IsNullOrWhiteSpace(warningMessageBoxText))
        {
            var warning = new Paragraph(new Run(warningMessageBoxText))
            {
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 16, 0, 0),
            };
            warning.SetResourceReference(TextElement.ForegroundProperty, "App.WarningTextBrush");
            document.Blocks.Add(warning);
        }

        var viewer = new FlowDocumentScrollViewer
        {
            Document = document,
            IsSelectionEnabled = true,
            IsToolBarVisible = false,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(180, Math.Min(360, SystemParameters.WorkArea.Height * 0.55)),
        };
        viewer.SetResourceReference(Control.BackgroundProperty, "App.DialogBackgroundBrush");
        viewer.Resources[typeof(ScrollViewer)] = dialog.FindResource("App.Canonical.ScrollViewerStyle");
        Grid.SetColumn(viewer, 1);
        layout.Children.Add(viewer);

        CheckBox acknowledgment = null;
        if (acknowledgmentText != null)
        {
            acknowledgment = new CheckBox
            {
                Content = acknowledgmentText,
                Margin = new Thickness(8, 0, 16, 16)
            };
            acknowledgment.SetResourceReference(FrameworkElement.StyleProperty, "App.Canonical.CheckBoxStyle");
            Grid.SetRow(acknowledgment, 1);
            Grid.SetColumn(acknowledgment, 1);
            layout.Children.Add(acknowledgment);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 16, 16),
        };
        Grid.SetRow(buttons, 2);
        Grid.SetColumnSpan(buttons, 2);
        layout.Children.Add(buttons);

        foreach (KeyValuePair<MessageBoxResult, string> pair in GetButtons(button))
        {
            var dialogButton = new Button
            {
                Content = pair.Value,
                MinWidth = 72,
                Margin = new Thickness(buttons.Children.Count == 0 ? 0 : 8, 0, 0, 0),
                IsDefault = pair.Key == initialResult || (initialResult == MessageBoxResult.None && IsAffirmative(pair.Key)),
                IsCancel = pair.Key == MessageBoxResult.Cancel || (button == MessageBoxButton.YesNo && pair.Key == MessageBoxResult.No),
            };
            if (acknowledgment != null && IsAffirmative(pair.Key))
            {
                dialogButton.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(CheckBox.IsChecked))
                {
                    Source = acknowledgment,
                    Mode = BindingMode.OneWay
                });
            }
            AutomationProperties.SetAutomationId(dialogButton, $"ThemedMessageBox{pair.Key}");
            dialogButton.SetResourceReference(
                FrameworkElement.StyleProperty,
                GetButtonStyleKey(button, pair.Key));
            dialogButton.Click += delegate
            {
                setResult(pair.Key);
                dialog.DialogResult = true;
            };
            buttons.Children.Add(dialogButton);
        }

        dialog.Content = layout;
        return dialog;
    }

    private static void EnsureCanonicalDialogResources(FrameworkElement element)
    {
        if (element.TryFindResource("App.Canonical.DialogActionStyle") is null)
        {
            element.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(
                    "/BeMusicSeeker;component/Themes/CanonicalDialogStyles.xaml",
                    UriKind.RelativeOrAbsolute),
            });
        }
    }

    private static string GetButtonStyleKey(MessageBoxButton button, MessageBoxResult result)
    {
        if (result == MessageBoxResult.Cancel || (button == MessageBoxButton.YesNo && result == MessageBoxResult.No))
        {
            return "App.Canonical.DialogQuietActionStyle";
        }

        if (IsAffirmative(result))
        {
            return "App.Canonical.DialogPrimaryActionStyle";
        }

        return "App.Canonical.DialogActionStyle";
    }

    private static IEnumerable<KeyValuePair<MessageBoxResult, string>> GetButtons(MessageBoxButton button)
    {
        return button switch
        {
            MessageBoxButton.OKCancel => new[]
            {
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.OK, Resources.DialogButtonOk),
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.Cancel, Resources.Cancel),
            },
            MessageBoxButton.YesNo =>
            [
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.Yes, Resources.DialogButtonYes),
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.No, Resources.DialogButtonNo),
            ],
            MessageBoxButton.YesNoCancel =>
            [
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.Yes, Resources.DialogButtonYes),
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.No, Resources.DialogButtonNo),
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.Cancel, Resources.Cancel),
            ],
            _ =>
            [
                new KeyValuePair<MessageBoxResult, string>(MessageBoxResult.OK, Resources.DialogButtonOk),
            ],
        };
    }

    private static bool IsValidResultForButton(MessageBoxButton button, MessageBoxResult result)
    {
        return button switch
        {
            MessageBoxButton.OK => result is MessageBoxResult.OK,
            MessageBoxButton.OKCancel => result is MessageBoxResult.OK or MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => result is MessageBoxResult.Yes or MessageBoxResult.No,
            MessageBoxButton.YesNoCancel => result is MessageBoxResult.Yes or MessageBoxResult.No or MessageBoxResult.Cancel,
            _ => false,
        };
    }

    private static string GetIconGlyphResourceKey(MessageBoxImage icon)
    {
        return icon switch
        {
            MessageBoxImage.Hand or MessageBoxImage.Stop or MessageBoxImage.Error => "App.IconGlyph.Error",
            MessageBoxImage.Exclamation or MessageBoxImage.Warning => "App.IconGlyph.Warning",
            MessageBoxImage.Question => "App.IconGlyph.Help",
            MessageBoxImage.Asterisk or MessageBoxImage.Information => "App.IconGlyph.Info",
            _ => string.Empty,
        };
    }

    private static string GetIconBrushKey(MessageBoxImage icon)
    {
        return icon switch
        {
            MessageBoxImage.Hand or MessageBoxImage.Stop or MessageBoxImage.Error => "App.ErrorTextBrush",
            MessageBoxImage.Exclamation or MessageBoxImage.Warning => "App.WarningTextBrush",
            MessageBoxImage.Question => "App.AccentSubtleBrush",
            MessageBoxImage.Asterisk or MessageBoxImage.Information => "App.AccentSubtleBrush",
            _ => "App.SubtleTextBrush",
        };
    }
}

/// <summary>
/// <see cref="ThemedMessageBox"/> の結果を表します。coordinator が window close とボタン選択を区別するために使います。
/// </summary>
internal readonly struct ThemedMessageBoxResponse
{
    /// <summary>
    /// message box の結果を初期化します。
    /// </summary>
    /// <param name="messageBoxResult">legacy message box 互換の戻り値。</param>
    /// <param name="closedWithoutSelection">ボタン選択なしで閉じられた場合は true。</param>
    internal ThemedMessageBoxResponse(MessageBoxResult messageBoxResult, bool closedWithoutSelection)
    {
        MessageBoxResult = messageBoxResult;
        ClosedWithoutSelection = closedWithoutSelection;
    }

    /// <summary>
    /// legacy message box 互換の戻り値です。
    /// </summary>
    internal MessageBoxResult MessageBoxResult { get; }

    /// <summary>
    /// ユーザーがボタンを選ばず window close で閉じたかどうかです。
    /// </summary>
    internal bool ClosedWithoutSelection { get; }
}
