using Noesis;

namespace DynamicCampaignMod.UI.Saves
{
    // ((Rework Q4.3) A list read again is made anew and stands at its top: after Overwrite or Delete deep in it, the save kept selected is scrolled back
    // into view. The view's part of SaveLoadViewModel.KeptSelection, for both hosts of SaveLoad.xaml. The list's offset is in rows or in pixels by the
    // scroll's template, so it is taken as a share of the extent.)
    internal static class SaveListScroll
    {
        public static void Attach(FrameworkElement view, SaveLoadViewModel model)
        {
            if (view?.FindName("SaveList") is ItemsControl list)
                model.KeptSelection += index => Show(list, model, index);
        }

        private static void Show(ItemsControl list, SaveLoadViewModel model, int index)
        {
            list.UpdateLayout();
            // ((1.0.1 save-profiles) An index into the list shown: the runs' headers and their unfolded saves.)
            if (Find(list) is ScrollViewer scroll && model.Items.Count > 0 && index >= 0)
                scroll.ScrollToVerticalOffset(index * (scroll.ExtentHeight / model.Items.Count));
        }

        private static ScrollViewer Find(DependencyObject at)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(at, i);
                if ((child as ScrollViewer ?? Find(child)) is ScrollViewer found)
                    return found;
            }
            return null;
        }
    }
}
