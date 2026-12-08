using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using HarmonyLib;
using TextToShape.Conversion;
using YukkuriMovieMaker.Project.Items;
using YukkuriMovieMaker.ViewModels;
using YukkuriMovieMaker.Views;

namespace TextToShape.Patches;

/// <summary>
/// タイムライン上のテキストアイテムを右クリックしたときのみ、
/// BackgroundContextMenu に「シェイプに変換」項目を追加する Harmony パッチ。
/// テキストアイテム以外の通常アイテムには一切追加しない。
/// </summary>
[HarmonyPatch(typeof(TimelineItemView), "EndDragging")]
internal static class ContextMenuPatch
{
    private const string ConvertMenuItemTag = "TextToShape.ConvertMenuItem";
    private const string ConvertSeparatorTag = "TextToShape.ConvertSeparator";

    private static readonly FieldInfo? ModeField = AccessTools.Field(typeof(TimelineItemView), "_mode");

    [HarmonyPrefix]
    public static void Prefix(TimelineItemView __instance)
    {
        try
        {
            object? modeObj = ModeField?.GetValue(__instance);
            if (modeObj?.ToString() != "ContextMenu")
            {
                return;
            }

            ContextMenu? menu = __instance.BackgroundContextMenu;
            if (menu == null || menu.ItemsSource != null)
            {
                return;
            }

            if (IsTextItemView(__instance))
            {
                EnsureConvertMenuItem(menu);
            }
            else
            {
                // BackgroundContextMenu が複数アイテム間で共有されるため、
                // テキストアイテム以外を右クリックした場合は必ず項目を除去する。
                RemoveConvertMenuItem(menu);
            }
        }
        catch
        {
            // コンテキストメニュー拡張失敗でタイムライン操作全体を中断させない
        }
    }

    private static bool IsTextItemView(object? target)
    {
        return target is TimelineItemView view
            && view.DataContext is TimelineItemViewModel viewModel
            && viewModel.Item is TextItem;
    }

    private static void EnsureConvertMenuItem(ContextMenu menu)
    {
        if (menu.ItemsSource != null)
        {
            return;
        }

        foreach (object? item in menu.Items)
        {
            if (item is FrameworkElement fe && Equals(fe.Tag, ConvertMenuItemTag))
            {
                fe.Visibility = Visibility.Visible;
                return;
            }
        }

        var separator = new Separator
        {
            Tag = ConvertSeparatorTag
        };

        var convertItem = new MenuItem
        {
            Header = "シェイプに変換",
            Tag = ConvertMenuItemTag
        };

        convertItem.Click += (_, _) =>
        {
            try
            {
                if (menu.PlacementTarget is TimelineItemView targetView
                    && targetView.DataContext is TimelineItemViewModel viewModel
                    && viewModel.Item is TextItem)
                {
                    TextToShapeConverter.Convert(viewModel);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"テキストのシェイプ変換に失敗しました:\n{ex.Message}",
                    "TextToShape Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        };

        menu.Opened -= OnContextMenuOpened;
        menu.Opened += OnContextMenuOpened;

        menu.Items.Add(separator);
        menu.Items.Add(convertItem);
    }

    private static void OnContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        if (!IsTextItemView(menu.PlacementTarget))
        {
            RemoveConvertMenuItem(menu);
        }
    }

    private static void RemoveConvertMenuItem(ContextMenu menu)
    {
        if (menu.ItemsSource != null)
        {
            return;
        }

        List<object>? toRemove = null;
        foreach (object? item in menu.Items)
        {
            if (item is FrameworkElement fe
                && (Equals(fe.Tag, ConvertMenuItemTag) || Equals(fe.Tag, ConvertSeparatorTag)))
            {
                toRemove ??= new List<object>();
                toRemove.Add(item);
            }
        }

        if (toRemove != null)
        {
            foreach (object item in toRemove)
            {
                menu.Items.Remove(item);
            }
        }
    }
}
