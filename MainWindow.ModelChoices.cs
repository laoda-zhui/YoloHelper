using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace YoloStudio;

// These two string selectors use the original ComboBox selection model, but
// their list is a sibling of the training page, outside its scroll viewer.
internal sealed class ModelChoiceBox : ComboBox
{
    private static readonly DependencyPropertyKey ExpandedKey = DependencyProperty.RegisterReadOnly(
        nameof(IsExpanded), typeof(bool), typeof(ModelChoiceBox), new PropertyMetadata(false));
    public static readonly DependencyProperty IsExpandedProperty = ExpandedKey.DependencyProperty;
    public bool IsExpanded => (bool)GetValue(IsExpandedProperty);

    internal void SetExpanded(bool expanded)
    {
        if (IsExpanded == expanded) return;
        SetValue(ExpandedKey, expanded);
        if (UIElementAutomationPeer.FromElement(this) is ChoicePeer peer)
            peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                expanded ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded,
                expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ChoicePeer(this);

    private sealed class ChoicePeer(ModelChoiceBox box) : ComboBoxAutomationPeer(box), IExpandCollapseProvider
    {
        ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState =>
            box.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        void IExpandCollapseProvider.Expand()
        {
            if (!box.IsEnabled) throw new ElementNotEnabledException();
            if (Window.GetWindow(box) is MainWindow window) window.OpenModelChoices(box);
        }
        void IExpandCollapseProvider.Collapse()
        {
            if (box.IsExpanded && Window.GetWindow(box) is MainWindow window) window.CloseModelChoices(true);
        }
    }
}

public partial class MainWindow
{
    private ModelChoiceBox? choiceOwner;
    private (Rect Anchor, Size Area)? choiceLayout;

    private void InitializeModelChoices()
    {
        foreach (var box in new[] { ModelFamily, ModelSize })
        {
            box.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (box.IsExpanded) CloseModelChoices(true);
                else OpenModelChoices(box);
            };
            box.PreviewKeyDown += (_, e) =>
            {
                if (!ChoiceToggle(e)) return;
                e.Handled = true;
                if (!e.IsRepeat) OpenModelChoices(box);
            };
            box.DropDownOpened += (_, _) =>
            {
                box.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                OpenModelChoices(box);
            };
            box.IsEnabledChanged += (_, _) => { if (box.IsExpanded && !box.IsEnabled) CloseModelChoices(); };
            box.IsVisibleChanged += (_, _) => { if (box.IsExpanded && !box.IsVisible) CloseModelChoices(); };
        }
        ChoiceList.PreviewKeyDown += (_, e) =>
        {
            if (choiceOwner is not { } box) return;
            if (e.Key == Key.Enter || ChoiceToggle(e))
            {
                e.Handled = true;
                if (!e.IsRepeat) CommitModelChoice(ChoiceList.SelectedIndex);
            }
            else if (e.Key is Key.Escape or Key.Tab)
            {
                e.Handled = true;
                CloseModelChoices(true);
                if (e.Key == Key.Tab) box.MoveFocus(new TraversalRequest(
                    Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            }
        };
        ChoiceList.PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var hit = ChoiceList.IsMouseCaptured ? ChoiceList.InputHitTest(e.GetPosition(ChoiceList)) : e.OriginalSource;
            if (hit is not DependencyObject node ||
                ItemsControl.ContainerFromElement(ChoiceList, node) is not ListBoxItem item) return;
            e.Handled = true;
            CommitModelChoice(ChoiceList.ItemContainerGenerator.IndexFromContainer(item));
        };
        PreviewMouseDown += (_, e) =>
        {
            if (choiceOwner is not { } box) return;
            if (e.OriginalSource is Visual hit &&
                (hit == box || box.IsAncestorOf(hit) || hit == ChoiceFrame || ChoiceFrame.IsAncestorOf(hit))) return;
            CloseModelChoices();
        };
        PreviewGotKeyboardFocus += (_, e) =>
        {
            if (choiceOwner is { } box && e.NewFocus != box &&
                (e.NewFocus is not Visual next || (next != ChoiceList && !ChoiceList.IsAncestorOf(next))))
                CloseModelChoices();
        };
        Deactivated += (_, _) => CloseModelChoices();
        StateChanged += (_, _) => CloseModelChoices();
    }

    private static bool ChoiceToggle(KeyEventArgs e) => e.Key is Key.F4 or Key.Space ||
        (e.Key == Key.System && e.SystemKey is Key.Down or Key.Up && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));

    internal void OpenModelChoices(ModelChoiceBox box)
    {
        if (box.IsExpanded || !box.IsEnabled || !box.IsVisible || box.Items.Count == 0) return;
        CloseModelChoices();
        box.Focus();
        if (!box.IsVisible || !box.IsEnabled) return;
        choiceOwner = box;
        ChoiceList.ItemsSource = box.Items;
        ChoiceList.SelectedIndex = box.SelectedIndex;
        AutomationProperties.SetName(ChoiceList, AutomationProperties.GetName(box));
        ChoiceFrame.Visibility = Visibility.Visible;
        box.SetExpanded(true);
        PositionModelChoices();
        if (!box.IsExpanded) return;
        box.LayoutUpdated += ModelChoicesLayout;
        ChoiceFrame.UpdateLayout();
        if (choiceOwner != box) return;
        int index = Math.Max(0, box.SelectedIndex);
        ChoiceList.ScrollIntoView(ChoiceList.Items[index]);
        ChoiceList.UpdateLayout();
        (ChoiceList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    private void ModelChoicesLayout(object? sender, EventArgs e) => PositionModelChoices();

    private void PositionModelChoices()
    {
        if (choiceOwner is not { } box) return;
        if (!box.IsVisible || !box.IsLoaded) { CloseModelChoices(); return; }
        var anchor = box.TransformToVisual(ModelOverlay).TransformBounds(new Rect(box.RenderSize));
        var size = ModelOverlay.RenderSize;
        if (anchor.Width <= 0 || !anchor.IntersectsWith(new Rect(size))) { CloseModelChoices(); return; }
        for (DependencyObject? parent = box; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollContentPresenter viewport) continue;
            var clip = viewport.TransformToVisual(ModelOverlay).TransformBounds(new Rect(viewport.RenderSize));
            if (!clip.Contains(new Point(anchor.Left + anchor.Width / 2, anchor.Top + anchor.Height / 2)))
            {
                CloseModelChoices();
                return;
            }
            break;
        }
        if (choiceLayout == (anchor, size)) return;
        choiceLayout = (anchor, size);
        double width = Math.Min(anchor.Width, size.Width);
        double above = anchor.Top - 3, below = size.Height - anchor.Bottom - 3;
        double available = Math.Max(above, below);
        if (available < 40) { CloseModelChoices(); return; }
        ChoiceFrame.Width = width;
        ChoiceFrame.MaxHeight = available;
        ChoiceFrame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double height = ChoiceFrame.DesiredSize.Height;
        Canvas.SetLeft(ChoiceFrame, Math.Clamp(anchor.Left, 0, size.Width - width));
        Canvas.SetTop(ChoiceFrame, height > below && above > below ? above - height : anchor.Bottom + 3);
    }

    private void CommitModelChoice(int index)
    {
        if (choiceOwner is not { } box || index < 0 || index >= ChoiceList.Items.Count) return;
        var item = ChoiceList.Items[index];
        CloseModelChoices(true);
        if (box.IsEnabled && box.Items.Contains(item)) box.SetCurrentValue(Selector.SelectedItemProperty, item);
    }

    internal void CloseModelChoices(bool restoreFocus = false)
    {
        if (choiceOwner is not { } box) return;
        choiceOwner = null;
        choiceLayout = null;
        if (ChoiceList.IsMouseCaptured) ChoiceList.ReleaseMouseCapture();
        box.LayoutUpdated -= ModelChoicesLayout;
        box.SetExpanded(false);
        ChoiceFrame.Visibility = Visibility.Collapsed;
        ChoiceList.ItemsSource = null;
        if (restoreFocus && box.IsVisible && box.IsEnabled) box.Focus();
    }
}
