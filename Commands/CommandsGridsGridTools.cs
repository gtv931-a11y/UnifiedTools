using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

// Aliases resolve names that exist in both WPF and the Revit API.
using Grid = Autodesk.Revit.DB.Grid;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Color = System.Windows.Media.Color;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;

namespace UnifiedTools.Commands.Grids
{
    // ------------------------------------------------------------------
    // Commands
    // ------------------------------------------------------------------

    [Transaction(TransactionMode.Manual)]
    public class GridChangesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "No active document.";
                return Result.Failed;
            }
            Document doc = uidoc.Document;

            var dialog = new DarkDialogWindow("Grid Changes", "Rename Grids", new List<FieldSpec>
            {
                new FieldSpec { Key = "start", Label = "Start Grid", DefaultValue = "A" },
                new FieldSpec { Key = "end", Label = "End Grid", DefaultValue = "Z" },
                new FieldSpec { Key = "prefix", Label = "Prefix" },
                new FieldSpec { Key = "seq", Label = "Start Number / Letter", DefaultValue = "1" }
            });
            new WindowInteropHelper(dialog).Owner = commandData.Application.MainWindowHandle;
            if (dialog.ShowDialog() != true || dialog.Values == null)
            {
                return Result.Cancelled;
            }

            string prefix = dialog.Values["prefix"] ?? string.Empty;
            List<Grid> targets = GridRange.Filter(GridRange.Collect(doc), dialog.Values["start"], dialog.Values["end"]);
            if (targets.Count == 0)
            {
                TaskDialog.Show("Grid Changes", "No grids matched the given range.");
                return Result.Cancelled;
            }

            bool isLetter;
            int baseValue;
            GridRange.ParseStartSequence(dialog.Values["seq"], out isLetter, out baseValue);

            using (var tx = new Transaction(doc, "Grid Changes"))
            {
                tx.Start();
                try
                {
                    // Temporary names first, to avoid duplicate-name conflicts.
                    for (int i = 0; i < targets.Count; i++)
                    {
                        targets[i].Name = "temp_" + prefix + (i + 1);
                    }
                    for (int i = 0; i < targets.Count; i++)
                    {
                        targets[i].Name = prefix + (isLetter ? ((char)(baseValue + i)).ToString() : (baseValue + i).ToString());
                    }
                    tx.Commit();
                }
                catch (Exception ex)
                {
                    tx.RollBack();
                    message = ex.Message;
                    return Result.Failed;
                }
            }

            TaskDialog.Show("Grid Changes", "Renamed grids count: " + targets.Count);
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class GridFlipBubbleHeadCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "No active document.";
                return Result.Failed;
            }
            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            // The window stays open; each click on the flip button runs ApplyFlip.
            var window = new FlipBubbleWindow((start, end) => ApplyFlip(doc, activeView, start, end));
            new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;
            window.ShowDialog();
            return Result.Succeeded;
        }

        private static string ApplyFlip(Document doc, View view, string start, string end)
        {
            List<Grid> targets = GridRange.Filter(GridRange.Collect(doc), start, end);
            if (targets.Count == 0)
            {
                return "No grids matched the given range.";
            }

            int updated = 0;
            using (var tx = new Transaction(doc, "Grid Flip Bubble Head"))
            {
                tx.Start();
                foreach (Grid grid in targets)
                {
                    try
                    {
                        bool atEnd0 = grid.IsBubbleVisibleInView(DatumEnds.End0, view);
                        grid.ShowBubbleInView(atEnd0 ? DatumEnds.End1 : DatumEnds.End0, view);
                        grid.HideBubbleInView(atEnd0 ? DatumEnds.End0 : DatumEnds.End1, view);
                        updated++;
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        // Grid not visible or not editable in this view.
                    }
                }
                tx.Commit();
            }
            return "Flipped grids count: " + updated;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class PropagateGridsCommand : IExternalCommand
    {
        private static readonly Dictionary<string, int> DisciplineMap = new Dictionary<string, int>
        {
            { "Architectural", 1 }, { "Structural", 2 }, { "Mechanical", 4 },
            { "Electrical", 8 }, { "Plumbing", 16 }, { "Coordination", 4095 }
        };

        private static readonly HashSet<ViewType> PlanViewTypes = new HashSet<ViewType>
        {
            ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.AreaPlan, ViewType.EngineeringPlan
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "No active document.";
                return Result.Failed;
            }
            Document doc = uidoc.Document;
            View activeView = doc.ActiveView;

            if (activeView == null || !PlanViewTypes.Contains(activeView.ViewType))
            {
                TaskDialog.Show("Propagate Grids", "The active view must be a plan view.");
                return Result.Cancelled;
            }

            var dialog = new DarkDialogWindow("Propagate Grids", "By View Discipline", new List<FieldSpec>
            {
                new FieldSpec
                {
                    Key = "discipline",
                    Label = "View Discipline",
                    Type = FieldType.Dropdown,
                    DefaultValue = "Architectural",
                    Options = new List<string>(DisciplineMap.Keys)
                }
            }, 400);
            new WindowInteropHelper(dialog).Owner = commandData.Application.MainWindowHandle;
            if (dialog.ShowDialog() != true || dialog.Values == null)
            {
                return Result.Cancelled;
            }

            int code;
            if (!DisciplineMap.TryGetValue(dialog.Values["discipline"], out code))
            {
                return Result.Cancelled;
            }

            var targetViews = new List<View>();
            foreach (Element element in new FilteredElementCollector(doc).OfClass(typeof(View)))
            {
                View view = element as View;
                if (view == null || view.IsTemplate || view.Id == activeView.Id || !PlanViewTypes.Contains(view.ViewType))
                {
                    continue;
                }

                Parameter p = view.LookupParameter("Discipline") ?? view.get_Parameter(BuiltInParameter.VIEW_DISCIPLINE);
                if (p != null && p.AsInteger() == code)
                {
                    targetViews.Add(view);
                }
            }

            if (targetViews.Count == 0)
            {
                TaskDialog.Show("Propagate Grids", "No plan views found for the selected discipline.");
                return Result.Cancelled;
            }

            IList<Grid> grids = GridRange.Collect(doc);
            int propagated = 0;

            using (var tx = new Transaction(doc, "Propagate Grids"))
            {
                tx.Start();
                foreach (View view in targetViews)
                {
                    var viewIds = new HashSet<ElementId> { view.Id };
                    bool any = false;
                    foreach (Grid grid in grids)
                    {
                        try
                        {
                            grid.PropagateToViews(activeView, viewIds);
                            any = true;
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException)
                        {
                            // Grid cannot be propagated to this view.
                        }
                    }
                    if (any)
                    {
                        propagated++;
                    }
                }
                tx.Commit();
            }

            TaskDialog.Show("Propagate Grids", "Propagated to views count: " + propagated);
            return Result.Succeeded;
        }
    }

    // ------------------------------------------------------------------
    // Grid range helper
    // ------------------------------------------------------------------

    internal static class GridRange
    {
        private static readonly Regex NotLetters = new Regex("[0-9.]", RegexOptions.Compiled);
        private static readonly Regex NotNumbers = new Regex("[^0-9.]", RegexOptions.Compiled);

        private sealed class Token
        {
            public string Text;
            public double? Number;
        }

        public static IList<Grid> Collect(Document doc)
        {
            var result = new List<Grid>();
            foreach (Element e in new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Grids).WhereElementIsNotElementType())
            {
                Grid grid = e as Grid;
                if (grid != null)
                {
                    result.Add(grid);
                }
            }
            return result;
        }

        public static List<Grid> Filter(IEnumerable<Grid> grids, string startValue, string endValue)
        {
            Token s = Parse(startValue);
            Token e = Parse(endValue);
            var matched = new List<Grid>();

            bool letters = s.Text != null && e.Text != null && !s.Number.HasValue && !e.Number.HasValue;
            bool numbers = s.Number.HasValue && e.Number.HasValue && s.Text == null && e.Text == null;
            bool mixed = s.Text != null && e.Text != null && s.Number.HasValue && e.Number.HasValue;
            if (!letters && !numbers && !mixed)
            {
                return matched;
            }

            foreach (Grid grid in grids)
            {
                if (string.IsNullOrEmpty(grid.Name))
                {
                    continue;
                }

                Token c = Parse(grid.Name);
                bool textOk = c.Text != null && string.CompareOrdinal(s.Text, c.Text) <= 0
                              && string.CompareOrdinal(c.Text, e.Text) <= 0;
                bool numOk = c.Number.HasValue && s.Number <= c.Number && c.Number <= e.Number;

                if ((letters && c.Text != null && !c.Number.HasValue && textOk)
                    || (numbers && c.Text == null && numOk)
                    || (mixed && c.Text != null && c.Number.HasValue && textOk && numOk))
                {
                    matched.Add(grid);
                }
            }
            return matched;
        }

        /// <summary>
        /// Parses the start sequence. Values of 65 or more (or a single letter) are treated as letters.
        /// </summary>
        public static void ParseStartSequence(string raw, out bool isLetter, out int baseValue)
        {
            isLetter = false;
            baseValue = 1;

            string t = raw == null ? string.Empty : raw.Trim();
            if (t.Length == 0)
            {
                return;
            }

            int n;
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                isLetter = n >= 65;
                baseValue = n;
            }
            else if (t.Length == 1 && char.IsLetter(t[0]))
            {
                isLetter = true;
                baseValue = char.ToUpperInvariant(t[0]);
            }
        }

        private static Token Parse(string value)
        {
            var token = new Token();
            string t = value == null ? string.Empty : value.Trim();
            if (t.Length == 0)
            {
                return token;
            }

            string letters = NotLetters.Replace(t, string.Empty);
            string digits = NotNumbers.Replace(t, string.Empty);
            token.Text = letters.Length > 0 ? letters : null;

            double d;
            if (digits.Length > 0 && double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            {
                token.Number = d;
            }
            return token;
        }
    }

    // ------------------------------------------------------------------
    // Dark UI (shared theme, generic dialog, flip window)
    // ------------------------------------------------------------------

    internal static class Theme
    {
        public static readonly Brush Main = Make(0x26, 0x2A, 0x30);
        public static readonly Brush Bar = Make(0x30, 0x35, 0x3C);
        public static readonly Brush Input = Make(0x1C, 0x1F, 0x24);
        public static readonly Brush Secondary = Make(0x3E, 0x44, 0x4D);
        public static readonly Brush Primary = Make(0x34, 0x6E, 0x4A);
        public static readonly Brush Flip = Make(0x5A, 0x61, 0x6C);
        public static readonly Brush Edge = Make(0x48, 0x4E, 0x58);
        public static readonly Brush Accent = Make(0x6A, 0xD6, 0x86);
        public static readonly Brush Light = Make(0xE8, 0xEC, 0xF0);
        public static readonly Brush Muted = Make(0xAF, 0xB6, 0xC0);

        private static Brush Make(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public static Border Header(string text)
        {
            var header = new Border
            {
                Background = Bar,
                BorderBrush = Edge,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(16, 12, 16, 12),
                Child = new TextBlock { Text = text, Foreground = Accent, FontSize = 15, FontWeight = FontWeights.SemiBold }
            };
            DockPanel.SetDock(header, Dock.Top);
            return header;
        }

        public static Border Footer(StackPanel buttons)
        {
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            var footer = new Border
            {
                Background = Bar,
                BorderBrush = Edge,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 10),
                Child = buttons
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            return footer;
        }

        public static void AddLabel(Panel parent, string text)
        {
            parent.Children.Add(new TextBlock
            {
                Text = text,
                Foreground = Light,
                FontSize = 12,
                Margin = new Thickness(0, 8, 0, 4)
            });
        }

        public static TextBox AddTextField(Panel parent, string label, string value)
        {
            AddLabel(parent, label);
            var box = new TextBox
            {
                Height = 28,
                FontSize = 12,
                Background = Input,
                Foreground = Light,
                CaretBrush = Accent,
                BorderBrush = Edge,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 4, 6, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                Text = value ?? string.Empty
            };
            parent.Children.Add(box);
            return box;
        }

        public static void Setup(Window w, string title, double width)
        {
            w.Title = title;
            w.Width = width;
            w.SizeToContent = SizeToContent.Height;
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.ResizeMode = ResizeMode.NoResize;
            w.Background = Main;
            w.FontFamily = new FontFamily("Segoe UI");
        }
    }

    public enum FieldType
    {
        Text,
        Dropdown
    }

    public sealed class FieldSpec
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public FieldType Type { get; set; } = FieldType.Text;
        public string DefaultValue { get; set; } = string.Empty;
        public IList<string> Options { get; set; } = new List<string>();
    }

    /// <summary>Reusable dark dialog. Fields are described with FieldSpec; results are returned by key.</summary>
    public class DarkDialogWindow : Window
    {
        private readonly Dictionary<string, FrameworkElement> _controls = new Dictionary<string, FrameworkElement>();

        public Dictionary<string, string> Values { get; private set; }

        public DarkDialogWindow(string title, string subtitle, IList<FieldSpec> fields, double width = 420)
        {
            Theme.Setup(this, title, width);

            var cancel = new Button
            {
                Content = "Cancel", Width = 88, Height = 30, Margin = new Thickness(0, 0, 10, 0),
                Background = Theme.Secondary, Foreground = Theme.Light, BorderBrush = Theme.Edge, IsCancel = true
            };
            cancel.Click += (s, e) => { Values = null; DialogResult = false; Close(); };

            var run = new Button
            {
                Content = "Run", Width = 88, Height = 30,
                Background = Theme.Primary, Foreground = Theme.Light, BorderBrush = Theme.Edge, IsDefault = true
            };
            run.Click += OnRun;

            var body = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
            foreach (FieldSpec field in fields)
            {
                if (field.Type == FieldType.Dropdown)
                {
                    Theme.AddLabel(body, field.Label);
                    var combo = new ComboBox
                    {
                        Height = 28, FontSize = 12, Background = Theme.Input,
                        Foreground = Brushes.Black, BorderBrush = Theme.Edge
                    };
                    foreach (string option in field.Options)
                    {
                        combo.Items.Add(option);
                    }
                    if (field.Options.Contains(field.DefaultValue))
                    {
                        combo.SelectedItem = field.DefaultValue;
                    }
                    else if (combo.Items.Count > 0)
                    {
                        combo.SelectedIndex = 0;
                    }
                    body.Children.Add(combo);
                    _controls[field.Key] = combo;
                }
                else
                {
                    _controls[field.Key] = Theme.AddTextField(body, field.Label, field.DefaultValue);
                }
            }

            var root = new DockPanel { LastChildFill = true };
            root.Children.Add(Theme.Header(title + " - " + subtitle));
            root.Children.Add(Theme.Footer(new StackPanel { Children = { cancel, run } }));
            root.Children.Add(body);
            Content = root;
        }

        private void OnRun(object sender, RoutedEventArgs e)
        {
            var values = new Dictionary<string, string>();
            foreach (KeyValuePair<string, FrameworkElement> pair in _controls)
            {
                var box = pair.Value as TextBox;
                var combo = pair.Value as ComboBox;
                values[pair.Key] = box != null
                    ? box.Text
                    : (combo != null ? combo.SelectedItem as string ?? string.Empty : string.Empty);
            }

            Values = values;
            DialogResult = true;
            Close();
        }
    }

    /// <summary>Dark window that stays open; a single symbol button flips the grid bubbles on every click.</summary>
    public class FlipBubbleWindow : Window
    {
        private const string ButtonTemplateXaml =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>" +
            "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' " +
            "BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3'>" +
            "<ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border></ControlTemplate>";

        private readonly Func<string, string, string> _onFlip;
        private readonly TextBox _start;
        private readonly TextBox _end;
        private readonly TextBlock _status;

        public FlipBubbleWindow(Func<string, string, string> onFlip)
        {
            _onFlip = onFlip;
            Theme.Setup(this, "Grid Flip Bubble Head", 420);

            // Enter must never close the window or trigger anything.
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) e.Handled = true; };

            Button close = MakeButton(Theme.Secondary);
            close.Content = "Close";
            close.Width = 88;
            close.Height = 30;
            close.Foreground = Theme.Light;
            close.Click += (s, e) => Close();

            Button flip = MakeButton(Theme.Flip);
            flip.Height = 44;
            flip.Margin = new Thickness(0, 16, 0, 0);
            flip.Content = new TextBlock
            {
                Text = "\u21BA",
                FontFamily = new FontFamily("Segoe UI Symbol"),
                FontSize = 24,
                Foreground = Theme.Light,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            flip.Click += (s, e) => OnFlip();

            var body = new StackPanel { Margin = new Thickness(18, 12, 18, 16) };
            _start = Theme.AddTextField(body, "Start Grid", "1");
            _end = Theme.AddTextField(body, "End Grid", "10");
            body.Children.Add(flip);
            _status = new TextBlock
            {
                Text = " ", Foreground = Theme.Muted, FontSize = 11,
                Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap
            };
            body.Children.Add(_status);

            var root = new DockPanel { LastChildFill = true };
            root.Children.Add(Theme.Header("Grid Flip Bubble Head - Active View Bubbles"));
            root.Children.Add(Theme.Footer(new StackPanel { Children = { close } }));
            root.Children.Add(body);
            Content = root;
        }

        private void OnFlip()
        {
            try
            {
                _status.Text = _onFlip(_start.Text, _end.Text);
            }
            catch (Exception ex)
            {
                _status.Text = "Error: " + ex.Message;
            }
        }

        private static Button MakeButton(Brush background)
        {
            return new Button
            {
                Background = background,
                BorderBrush = Theme.Edge,
                BorderThickness = new Thickness(1),
                Focusable = false, // Enter or Space never re-triggers the button.
                Template = (ControlTemplate)XamlReader.Parse(ButtonTemplateXaml)
            };
        }
    }
}