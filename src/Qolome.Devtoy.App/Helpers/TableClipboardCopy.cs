using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Qolome_Devtoy_App.Helpers;

/// <summary>
/// 表格 ListView：单元格 TextBlock 可选中；Ctrl+C 优先复制选区，否则复制勾选行（制表符分隔）。
/// </summary>
public static class TableClipboardCopy
{
    private static readonly ConditionalWeakTable<ListViewBase, object> Hooked = new();

    public static void Attach(ListViewBase list)
    {
        if (!Hooked.TryAdd(list, null!))
        {
            return;
        }

        list.KeyDown += OnListKeyDown;
        list.ContainerContentChanging += OnContainerContentChanging;
        list.Loaded += OnListLoaded;
        EnableTextSelection(list);
    }

    private static void OnListLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ListViewBase list)
        {
            EnableTextSelection(list);
        }
    }

    private static void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer is not null)
        {
            EnableTextSelection(args.ItemContainer);
        }
    }

    private static void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not ListViewBase list || e.Handled)
        {
            return;
        }

        if (e.Key != VirtualKey.C || !IsCtrlDown())
        {
            return;
        }

        if (TryCopyFocusedTextSelection())
        {
            e.Handled = true;
            AppMessage.Success("已复制选中文本");
            return;
        }

        var tsv = BuildSelectedRowsText(list);
        if (string.IsNullOrWhiteSpace(tsv))
        {
            return;
        }

        e.Handled = true;
        SetClipboardText(tsv);
        var lines = tsv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        AppMessage.Success(lines <= 1 ? "已复制 1 行" : $"已复制 {lines} 行");
    }

    private static bool TryCopyFocusedTextSelection()
    {
        if (FocusManager.GetFocusedElement() is not TextBlock { IsTextSelectionEnabled: true } tb)
        {
            return false;
        }

        var selected = tb.SelectedText;
        if (string.IsNullOrEmpty(selected))
        {
            return false;
        }

        SetClipboardText(selected);
        return true;
    }

    private static string BuildSelectedRowsText(ListViewBase list)
    {
        var containers = new List<DependencyObject>();
        if (list.SelectedItems.Count > 0)
        {
            foreach (var item in list.SelectedItems)
            {
                if (list.ContainerFromItem(item) is { } container)
                {
                    containers.Add(container);
                }
            }
        }
        else if (FocusManager.GetFocusedElement() is DependencyObject focused
                 && FindAncestorListViewItem(focused) is { } focusedItem
                 && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(focusedItem), list))
        {
            containers.Add(focusedItem);
        }

        if (containers.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        for (var i = 0; i < containers.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            AppendRowText(sb, containers[i]);
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendRowText(StringBuilder sb, DependencyObject root)
    {
        var cells = new List<string>();
        CollectCellTexts(root, cells);
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                sb.Append('\t');
            }

            sb.Append(NormalizeCell(cells[i]));
        }
    }

    private static void CollectCellTexts(DependencyObject root, List<string> cells)
    {
        // 优先按行 Grid 的列顺序取文本，跳过纯复选框列
        if (FindRowGrid(root) is { } grid)
        {
            var byCol = new SortedDictionary<int, string>();
            CollectGridCellTexts(grid, byCol);
            foreach (var text in byCol.Values)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                cells.Add(text);
            }

            if (cells.Count > 0)
            {
                return;
            }
        }

        foreach (var tb in EnumerateTextBlocks(root))
        {
            var text = tb.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                continue;
            }

            cells.Add(text);
        }
    }

    private static void CollectGridCellTexts(Grid grid, SortedDictionary<int, string> byCol)
    {
        foreach (var child in grid.Children.OfType<FrameworkElement>())
        {
            var col = Grid.GetColumn(child);
            var text = ExtractElementText(child);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (byCol.TryGetValue(col, out var existing) && existing.Length > 0)
            {
                byCol[col] = existing + " " + text.Trim();
            }
            else
            {
                byCol[col] = text.Trim();
            }
        }
    }

    private static string ExtractElementText(DependencyObject node)
    {
        if (node is CheckBox)
        {
            return "";
        }

        if (node is TextBlock tb)
        {
            return tb.SelectedText.Length > 0 ? tb.SelectedText : (tb.Text ?? "");
        }

        if (node is TextBox box)
        {
            return box.Text ?? "";
        }

        if (node is ButtonBase)
        {
            // 操作列按钮不进剪贴板
            return "";
        }

        var parts = new List<string>();
        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is CheckBox or ButtonBase)
            {
                continue;
            }

            var text = ExtractElementText(child).Trim();
            if (text.Length > 0)
            {
                parts.Add(text);
            }
        }

        return string.Join(" ", parts);
    }

    private static Grid? FindRowGrid(DependencyObject root)
    {
        foreach (var node in EnumerateVisual(root))
        {
            if (node is Grid { ColumnDefinitions.Count: > 1 } grid)
            {
                return grid;
            }
        }

        return null;
    }

    private static IEnumerable<TextBlock> EnumerateTextBlocks(DependencyObject root)
    {
        foreach (var node in EnumerateVisual(root))
        {
            if (node is TextBlock tb)
            {
                yield return tb;
            }
        }
    }

    private static IEnumerable<DependencyObject> EnumerateVisual(DependencyObject root)
    {
        yield return root;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            foreach (var child in EnumerateVisual(VisualTreeHelper.GetChild(root, i)))
            {
                yield return child;
            }
        }
    }

    private static ListViewItem? FindAncestorListViewItem(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ListViewItem item)
            {
                return item;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return null;
    }

    private static void EnableTextSelection(DependencyObject root)
    {
        foreach (var tb in EnumerateTextBlocks(root))
        {
            if (tb.ReadLocalValue(TextBlock.IsTextSelectionEnabledProperty) != DependencyProperty.UnsetValue)
            {
                continue;
            }

            // 表头加粗、过短标签一般仍允许选中；操作区旁的纯图标字除外
            if (tb.FontSize <= 11 && string.IsNullOrWhiteSpace(tb.Text))
            {
                continue;
            }

            tb.IsTextSelectionEnabled = true;
        }
    }

    private static string NormalizeCell(string text) =>
        text.Replace('\t', ' ').Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();

    private static bool IsCtrlDown()
    {
        var state = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        return state.HasFlag(CoreVirtualKeyStates.Down);
    }

    private static void SetClipboardText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
