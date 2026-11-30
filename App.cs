using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.UI;
using UnifiedTools.Commands.Grids;
using UnifiedTools.Commands.OrganizeViews;
using UnifiedTools.Commands.RemoveDuplicate;
using UnifiedTools.Helpers;

namespace UnifiedTools
{
    public class App : IExternalApplication
    {
        private const string PanelName = "Unified Tools";

        public Result OnStartup(UIControlledApplication application)
        {
            string assemblyPath = Assembly.GetExecutingAssembly().Location;

            // No tab name: the panel is created in the default "Add-Ins" tab.
            RibbonPanel panel = application.CreateRibbonPanel(PanelName);

            // 1. Grids split button.
            var gridsSplitData = new SplitButtonData("UnifiedTools.Grids", "Grids");

            // 2. Organize Views.
            var organizeData = new PushButtonData(
                "UnifiedTools.OrganizeViews",
                "Organize Views",
                assemblyPath,
                typeof(OrganizeViewsCommand).FullName)
            {
                ToolTip = "Interactive tool to rename levels, duplicate views and rename views."
            };
            IconLoader.Apply(organizeData, "organize_views.png");

            // 3. Remove Duplicate.
            var removeDuplicateData = new PushButtonData(
                "UnifiedTools.RemoveDuplicate",
                "Remove Duplicate",
                assemblyPath,
                typeof(RemoveDuplicateCommand).FullName)
            {
                ToolTip = "Detects and removes duplicate elements, choosing the category by its common name."
            };
            IconLoader.Apply(removeDuplicateData, "remove_duplicate.png");

            // Stack in strict order: Grids -> Organize Views -> Remove Duplicate.
            IList<RibbonItem> stacked = panel.AddStackedItems(gridsSplitData, organizeData, removeDuplicateData);

            var gridsSplit = stacked[0] as SplitButton;
            if (gridsSplit == null)
            {
                return Result.Failed;
            }
            IconLoader.Apply(gridsSplit, "grids.png");

            AddSubCommand(gridsSplit, "UnifiedTools.GridChanges", "Grid Changes", assemblyPath,
                typeof(GridChangesCommand).FullName, "Rename a range of grids.", "grid_changes.png");

            AddSubCommand(gridsSplit, "UnifiedTools.GridFlipBubbleHead", "Grid Flip Bubble Head", assemblyPath,
                typeof(GridFlipBubbleHeadCommand).FullName, "Flip grid bubble heads in the active view.", "grid_flip.png");

            AddSubCommand(gridsSplit, "UnifiedTools.PropagateGrids", "Propagate Grids", assemblyPath,
                typeof(PropagateGridsCommand).FullName,
                "Propagate grids from the active plan view to plan views of a discipline.", "grid_propagate.png");

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            return Result.Succeeded;
        }

        private static void AddSubCommand(SplitButton split, string internalName, string text,
            string assemblyPath, string className, string tooltip, string iconFileName)
        {
            var data = new PushButtonData(internalName, text, assemblyPath, className) { ToolTip = tooltip };
            IconLoader.Apply(data, iconFileName);

            PushButton button = split.AddPushButton(data);
            if (split.CurrentButton == null)
            {
                split.CurrentButton = button;
            }
        }
    }
}
