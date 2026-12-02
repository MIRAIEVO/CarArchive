using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace CarArchive;

public sealed class GroupSelectionList : ListView
{
    protected override DependencyObject GetContainerForItemOverride()=>new GroupItem(this);

    private sealed class GroupItem(GroupSelectionList owner) : ListViewItem
    {
        protected override void OnPointerPressed(PointerRoutedEventArgs args)
        {
            if(args.GetCurrentPoint(this).Properties.PointerUpdateKind==PointerUpdateKind.RightButtonPressed)
            {
                // Set the menu's target before WinUI opens the flyout and captures the selection.
                if(Content is not null && !owner.SelectedItems.Contains(Content))owner.SelectedItem=Content;
                return;
            }
            base.OnPointerPressed(args);
        }

        protected override void OnPointerReleased(PointerRoutedEventArgs args)
        {
            if(args.GetCurrentPoint(this).Properties.PointerUpdateKind!=PointerUpdateKind.RightButtonReleased)
                base.OnPointerReleased(args);
        }

        protected override void OnRightTapped(RightTappedRoutedEventArgs args) { }
    }
}
