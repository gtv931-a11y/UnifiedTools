using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DrawingColor = System.Drawing.Color;
using DrawingPoint = System.Drawing.Point;
using Form = System.Windows.Forms.Form;
using ComboBox = System.Windows.Forms.ComboBox;
using TextBox = System.Windows.Forms.TextBox;
using RevitView = Autodesk.Revit.DB.View;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace UnifiedTools.Commands.OrganizeViews
{
    [Transaction(TransactionMode.Manual)]
    public class OrganizeViewsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                MessageBox.Show("There is no active document in Revit.", "View Manager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return Result.Cancelled;
            }

            var gestor = new GestorVistas(uidoc.Document);
            gestor.EjecutarMenuPrincipal();
            return Result.Succeeded;
        }
    }

    internal sealed class CancelledException : Exception { }

    internal sealed class LevelInfo
    {
        public Level Element { get; }
        public string Name { get; }
        public double ElevationM { get; }

        public LevelInfo(Level element, string name, double elevationM)
        {
            Element = element;
            Name = name;
            ElevationM = elevationM;
        }
    }

    internal sealed class LevelRowDef
    {
        public string Key { get; }
        public string Title { get; }
        public bool Editable { get; }
        public string DefaultPrefix { get; }
        public string DefaultName { get; }

        public LevelRowDef(string key, string title, bool editable, string defaultPrefix, string defaultName)
        {
            Key = key;
            Title = title;
            Editable = editable;
            DefaultPrefix = defaultPrefix;
            DefaultName = defaultName;
        }
    }

    internal sealed class LevelConfig
    {
        public LevelInfo Ground { get; set; }
        public int PbNumber { get; set; }
        public bool UsePrefix { get; set; }
        public bool UseFoundation { get; set; }
        public bool FoundationFromDeepest { get; set; }
        public Dictionary<string, int?> Counts { get; set; }
        public Dictionary<string, (string Prefix, string Name)> Rows { get; set; }
    }

    internal sealed class LevelEvalResult
    {
        public List<(Element Element, string NewName)> Items { get; set; }
        public List<string> Errors { get; set; }
        public List<string> Warnings { get; set; }
        public int LevelCount { get; set; }
        public int BasementCount { get; set; }
        public int FoundationCount { get; set; }
        public LevelInfo Terrain { get; set; }
    }

    internal sealed class DuplicateConfig
    {
        public List<ViewPlan> Targets { get; set; }
        public string Option { get; set; }
        public bool ReplaceCopy { get; set; }
        public string NewText { get; set; }
        public string Separator { get; set; }
        public string Discipline { get; set; }
        public string SubdiscMode { get; set; }
        public string Subdisc { get; set; }
    }

    internal sealed class RenameConfig
    {
        public List<ViewPlan> Targets { get; set; }
        public bool KeepName { get; set; }
        public string Search { get; set; }
        public string Replace { get; set; }
        public string Suffix { get; set; }
        public string Separator { get; set; }
        public bool Numbering { get; set; }
        public NumberSequence Sequence { get; set; }
        public bool AtStart { get; set; }
        public bool NextToSeparator { get; set; }
    }

    internal sealed class RenamePlanItem
    {
        public Element Element { get; set; }
        public string OldName { get; set; }
        public string NewName { get; set; }
        public bool Suffixed { get; set; }
    }

    /// <summary>
    /// Counter used by the "Numbering" option: numbers (0, 1, 01) or letters (A, a, AA).
    /// </summary>
    internal sealed class NumberSequence
    {
        private readonly bool _letters;
        private readonly bool _upper;
        private readonly long _start;
        private readonly int _width;

        private NumberSequence(bool letters, bool upper, long start, int width)
        {
            _letters = letters;
            _upper = upper;
            _start = start;
            _width = width;
        }

        public static bool TryParse(string text, out NumberSequence sequence)
        {
            sequence = null;
            text = (text ?? "").Trim();
            if (text.Length == 0)
                return false;

            if (text.Length <= 9 && text.All(c => c >= '0' && c <= '9'))
            {
                int width = (text.Length > 1 && text[0] == '0') ? text.Length : 0;
                sequence = new NumberSequence(false, false, long.Parse(text), width);
                return true;
            }

            bool allUpper = text.Length <= 3 && text.All(c => c >= 'A' && c <= 'Z');
            bool allLower = text.Length <= 3 && text.All(c => c >= 'a' && c <= 'z');
            if (allUpper || allLower)
            {
                long value = 0;
                foreach (char c in text.ToUpperInvariant())
                    value = value * 26 + (c - 'A' + 1);
                sequence = new NumberSequence(true, allUpper, value, 0);
                return true;
            }

            return false;
        }

        public string Format(int offset)
        {
            long value = _start + offset;
            if (!_letters)
                return _width > 0 ? value.ToString().PadLeft(_width, '0') : value.ToString();

            var sb = new StringBuilder();
            long v = value;
            while (v > 0)
            {
                v--;
                sb.Insert(0, (char)('A' + (int)(v % 26)));
                v /= 26;
            }
            string result = sb.ToString();
            return _upper ? result : result.ToLowerInvariant();
        }
    }

    internal sealed class ViewFilter
    {
        private readonly string _discipline;
        private readonly string _subdisc;
        private readonly string _contains;

        public ViewFilter(string discipline = GestorVistas.ANY, string subdisc = GestorVistas.ANY, string contains = "")
        {
            _discipline = discipline;
            _subdisc = subdisc;
            _contains = contains ?? "";
        }

        public bool Matches(ViewPlan view, ViewQuery query)
        {
            if (_discipline != GestorVistas.ANY && view.Discipline != GestorVistas.DisciplineEnums[_discipline])
                return false;

            if (_subdisc != GestorVistas.ANY)
            {
                string value = query.GetSubdisc(view);
                if (_subdisc == GestorVistas.EMPTY)
                {
                    if (!string.IsNullOrEmpty(value))
                        return false;
                }
                else if (value != _subdisc)
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(_contains) && !(view.Name ?? "").Contains(_contains))
                return false;

            return true;
        }
    }

    internal sealed class ViewQuery
    {
        private readonly Document _doc;

        public ViewQuery(Document doc)
        {
            _doc = doc;
        }

        public List<ViewPlan> GetPlanViews()
        {
            return new FilteredElementCollector(_doc)
                .OfClass(typeof(ViewPlan))
                .WhereElementIsNotElementType()
                .Cast<ViewPlan>()
                .Where(v => GestorVistas.PlanTypes.Contains(v.ViewType) && !v.IsTemplate)
                .ToList();
        }

        public HashSet<string> GetTakenNames(Type elementClass, HashSet<long> excludedIds)
        {
            var elements = new FilteredElementCollector(_doc).OfClass(elementClass);
            var set = new HashSet<string>();
            foreach (Element e in elements)
            {
                if (!excludedIds.Contains(e.Id.Value))
                    set.Add(e.Name);
            }
            return set;
        }

        public string GetSubdisc(RevitView view)
        {
            Parameter parameter = view.LookupParameter(GestorVistas.PARAM_SUBDISC);
            if (parameter == null || !parameter.HasValue || parameter.StorageType != StorageType.String)
                return null;
            return parameter.AsString();
        }

        public List<string> GetDistinctSubdiscs(IEnumerable<ViewPlan> views)
        {
            return views
                .Select(GetSubdisc)
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct()
                .OrderBy(s => s, StringComparer.CurrentCulture)
                .ToList();
        }
    }

    internal sealed class Renamer
    {
        private readonly ViewQuery _query;
        private readonly Document _doc;

        public Renamer(Document doc, ViewQuery query)
        {
            _doc = doc;
            _query = query;
        }

        public string UniqueName(string name, HashSet<string> taken)
        {
            if (!taken.Contains(name))
                return name;
            int counter = 2;
            while (taken.Contains($"{name} ({counter})"))
                counter++;
            return $"{name} ({counter})";
        }

        public List<RenamePlanItem> PlanRenames(List<(Element Element, string NewName)> items, Type elementClass)
        {
            var excludedIds = new HashSet<long>(items.Select(i => i.Element.Id.Value));
            var taken = _query.GetTakenNames(elementClass, excludedIds);
            var plan = new List<RenamePlanItem>();

            foreach (var (element, newName) in items)
            {
                string finalName = UniqueName(newName, taken);
                taken.Add(finalName);
                if (element.Name != finalName)
                {
                    plan.Add(new RenamePlanItem
                    {
                        Element = element,
                        OldName = element.Name,
                        NewName = finalName,
                        Suffixed = finalName != newName
                    });
                }
            }

            return plan;
        }

        public List<(string OldName, string NewName, string Error)> Apply(List<RenamePlanItem> plan, string transactionName)
        {
            var failed = new List<(string, string, string)>();
            using (var t = new Transaction(_doc, transactionName))
            {
                t.Start();
                foreach (var item in plan)
                    item.Element.Name = $"tmpRename{item.Element.Id.Value}";

                foreach (var item in plan)
                {
                    try
                    {
                        item.Element.Name = item.NewName;
                    }
                    catch (Exception error)
                    {
                        failed.Add((item.OldName, item.NewName, error.Message));
                        try { item.Element.Name = item.OldName; } catch { }
                    }
                }
                t.Commit();
            }
            return failed;
        }
    }

    internal sealed class GestorVistas
    {
        public const string TITLE = "View Manager";
        public const string PARAM_SUBDISC = "Sub-Discipline";
        public const string ANY = "<All>";
        public const string EMPTY = "<No value>";
        public const string KEEP = "<Keep>";
        public const string NEW = "<New...>";

        public static readonly Dictionary<string, ViewDiscipline> DisciplineEnums = new Dictionary<string, ViewDiscipline>
        {
            { "Architectural", ViewDiscipline.Architectural },
            { "Structural", ViewDiscipline.Structural },
            { "Mechanical", ViewDiscipline.Mechanical },
            { "Electrical", ViewDiscipline.Electrical },
            { "Plumbing", ViewDiscipline.Plumbing },
            { "Coordination", ViewDiscipline.Coordination }
        };

        public static readonly string[] DisciplineNames = { "Architectural", "Structural", "Mechanical", "Electrical", "Plumbing", "Coordination" };
        public static readonly ViewType[] PlanTypes = { ViewType.FloorPlan, ViewType.EngineeringPlan };

        private static readonly string[] SeparatorNames = { "Space", "-", "_", "None" };
        private static readonly Dictionary<string, string> Separators = new Dictionary<string, string>
        {
            { "Space", " " },
            { "-", "-" },
            { "_", "_" },
            { "None", "" }
        };

        private static readonly (string Label, string Value)[] DuplicateOptions =
        {
            ("Duplicate (no detailing)", "Duplicate"),
            ("WithDetailing (with detailing)", "WithDetailing"),
            ("AsDependent (dependent)", "AsDependent")
        };

        private static readonly string[] FoundationOrders =
        {
            "From deepest (ND-01 = last)",
            "From nearest to basements"
        };

        private const double FeetToMeters = 0.3048;
        private const double ZeroToleranceM = 0.001;
        private const double GroundBandM = 0.30;

        private static readonly LevelRowDef[] LevelRows =
        {
            new LevelRowDef("roof", "Roof", true, "R", "Roof"),
            new LevelRowDef("rooftop", "Rooftop", true, "AZ", "Rooftop"),
            new LevelRowDef("level", "Intermediate levels", false, "", "Level"),
            new LevelRowDef("mezzanine", "Mezzanine", true, "M", "Mezzanine"),
            new LevelRowDef("ground", "Base level (usually Ground floor)", false, "", "Ground Floor"),
            new LevelRowDef("terrain", "Level 0", false, "", "Level 0"),
            new LevelRowDef("halfBasement", "Half basement", true, "-HB", "Half Basement"),
            new LevelRowDef("basement", "Basement", true, "-B", "Basement"),
            new LevelRowDef("foundation", "Foundation (ND)", false, "ND-", "Foundation")
        };

        private static readonly Dictionary<string, string> RowShort = new Dictionary<string, string>
        {
            { "roof", "Roof" }, { "rooftop", "Rooftop" }, { "level", "Level" },
            { "mezzanine", "Mezzanine" }, { "ground", "Base level" }, { "terrain", "Level 0" },
            { "halfBasement", "Half basement" }, { "basement", "Basement" }, { "foundation", "Foundation" }
        };

        // --------------------------------------------------------------------
        // Dark theme (slate / charcoal palette)
        // --------------------------------------------------------------------

        private static readonly DrawingColor ColBg = DrawingColor.FromArgb(33, 38, 50);
        private static readonly DrawingColor ColPanel = DrawingColor.FromArgb(43, 50, 64);
        private static readonly DrawingColor ColPanelDisabled = DrawingColor.FromArgb(36, 41, 54);
        private static readonly DrawingColor ColBorder = DrawingColor.FromArgb(72, 82, 102);
        private static readonly DrawingColor ColText = DrawingColor.FromArgb(228, 232, 240);
        private static readonly DrawingColor ColMuted = DrawingColor.FromArgb(150, 158, 174);
        private static readonly DrawingColor ColHeader = DrawingColor.FromArgb(120, 210, 150);
        private static readonly DrawingColor ColGreen = DrawingColor.FromArgb(32, 88, 54);
        private static readonly DrawingColor ColGreenBorder = DrawingColor.FromArgb(64, 172, 102);
        private static readonly DrawingColor ColSecondary = DrawingColor.FromArgb(55, 63, 82);
        private static readonly DrawingColor ColDanger = DrawingColor.FromArgb(98, 46, 52);
        private static readonly DrawingColor ColDangerBorder = DrawingColor.FromArgb(150, 70, 78);
        private static readonly DrawingColor ColError = DrawingColor.FromArgb(255, 120, 120);
        private static readonly DrawingColor ColWarning = DrawingColor.FromArgb(255, 183, 77);
        private static readonly DrawingColor ColOk = DrawingColor.FromArgb(120, 210, 150);

        private static readonly Font UiFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        private static readonly Font UiFontBold = new Font("Segoe UI", 9.5f, FontStyle.Bold);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private readonly Document _doc;
        private readonly ViewQuery _query;
        private readonly Renamer _renamer;

        public GestorVistas(Document doc)
        {
            _doc = doc;
            _query = new ViewQuery(doc);
            _renamer = new Renamer(doc, _query);
        }

        // --------------------------------------------------------------------
        // Level logic
        // --------------------------------------------------------------------

        private static bool IsAtZero(LevelInfo level) => Math.Abs(level.ElevationM) <= ZeroToleranceM;

        private static (List<LevelInfo> Below, List<LevelInfo> Above) SplitLevels(List<LevelInfo> levels)
        {
            var ordered = levels.OrderBy(l => l.ElevationM).ToList();
            var below = ordered.Where(l => l.ElevationM < -ZeroToleranceM).Reverse().ToList();
            var above = ordered.Where(l => l.ElevationM >= -ZeroToleranceM).ToList();
            return (below, above);
        }

        private static List<LevelInfo> GroundCandidates(List<LevelInfo> above)
        {
            if (above.Count > 1 && IsAtZero(above[0]))
                return new List<LevelInfo> { above[0], above[1] };
            return new List<LevelInfo> { above[0] };
        }

        private static LevelInfo DefaultGround(List<LevelInfo> above)
        {
            var candidates = GroundCandidates(above);
            if (candidates.Count == 2 && candidates[1].ElevationM <= GroundBandM)
                return candidates[1];
            return candidates[0];
        }

        private static LevelInfo FindTerrain(List<LevelInfo> above, LevelInfo ground)
        {
            if (!ReferenceEquals(ground, above[0]) && IsAtZero(above[0]))
                return above[0];
            return null;
        }

        private static string LevelsWord(int count) => count == 1 ? "Level" : "Levels";

        private static string DescribeLevels(List<LevelInfo> below, List<LevelInfo> above, LevelInfo ground)
        {
            var atZero = above.Where(IsAtZero).ToList();
            int aboveCount = above.Count - atZero.Count;
            var lines = new List<string>
            {
                $"Levels detected: {below.Count + above.Count}",
                $"• {below.Count} {LevelsWord(below.Count)} - below \"Level 0\""
            };
            if (atZero.Count > 0)
                lines.Add($"• {atZero.Count} {LevelsWord(atZero.Count)} - at \"Level 0\": {string.Join(", ", atZero.Select(l => $"'{l.Name}'"))}");
            lines.Add($"• {aboveCount} {LevelsWord(aboveCount)} - above \"Level 0\"");
            lines.Add($"Base level: '{ground.Name}' at {ground.ElevationM:+0.00;-0.00;0.00} m");

            return string.Join("\n", lines);
        }

        private static string FormatLevelName(string prefix, int number, string name, bool trailingNumber, bool usePrefix)
        {
            string core = trailingNumber ? $"{name} {number:D2}" : name;
            return usePrefix ? $"{prefix}{number:D2} - {core}" : core;
        }

        private static int? ParseCount(string text)
        {
            if (int.TryParse((text ?? "").Trim(), out int val))
                return val;
            return null;
        }

        private static LevelEvalResult EvaluateLevels(List<LevelInfo> below, List<LevelInfo> above, LevelInfo ground, LevelConfig config)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            var terrain = FindTerrain(above, ground);
            var rest = above.Skip(above.IndexOf(ground) + 1).ToList();
            bool useFoundation = config.UseFoundation;

            var countKeys = new List<string> { "roof", "rooftop", "mezzanine", "halfBasement" };
            if (useFoundation) countKeys.Add("basement");

            var values = new Dictionary<string, int>();
            foreach (string key in countKeys)
            {
                int? val = config.Counts[key];
                if (!val.HasValue || val.Value < 0)
                {
                    errors.Add($"Invalid quantity in '{RowShort[key]}'.");
                    values[key] = 0;
                }
                else
                {
                    values[key] = val.Value;
                }
            }

            int halfCount, basementCount, foundationCount;
            if (useFoundation)
            {
                halfCount = values["halfBasement"];
                basementCount = values["basement"];
                if (halfCount + basementCount > below.Count)
                {
                    errors.Add($"Half basements ({halfCount}) + basements ({basementCount}) exceed the {below.Count} level(s) below 0.");
                    halfCount = Math.Min(halfCount, below.Count);
                    basementCount = Math.Min(basementCount, below.Count - halfCount);
                }
                foundationCount = below.Count - halfCount - basementCount;
            }
            else
            {
                if (values["halfBasement"] > below.Count)
                    errors.Add($"You requested {values["halfBasement"]} half basement(s) but there are only {below.Count} level(s) below 0.");
                halfCount = Math.Min(values["halfBasement"], below.Count);
                basementCount = below.Count - halfCount;
                foundationCount = 0;
            }

            if (values["mezzanine"] + values["roof"] + values["rooftop"] > rest.Count)
                errors.Add($"Mezzanines ({values["mezzanine"]}) + rooftops ({values["rooftop"]}) + roofs ({values["roof"]}) exceed the {rest.Count} level(s) above the base level.");

            int mezzCount = Math.Min(values["mezzanine"], rest.Count);
            int roofCount = Math.Min(values["roof"], rest.Count - mezzCount);
            int rooftopCount = Math.Min(values["rooftop"], rest.Count - mezzCount - roofCount);
            int levelCount = rest.Count - mezzCount - roofCount - rooftopCount;

            var rows = config.Rows;
            bool usePrefix = config.UsePrefix;
            int pbNumber = config.PbNumber;

            var usedKeys = new List<string> { "ground" };
            if (terrain != null) usedKeys.Add("terrain");
            if (halfCount > 0) usedKeys.Add("halfBasement");
            if (basementCount > 0) usedKeys.Add("basement");
            if (foundationCount > 0) usedKeys.Add("foundation");
            if (mezzCount > 0) usedKeys.Add("mezzanine");
            if (levelCount > 0) usedKeys.Add("level");
            if (rooftopCount > 0) usedKeys.Add("rooftop");
            if (roofCount > 0) usedKeys.Add("roof");

            foreach (string key in usedKeys)
            {
                if (string.IsNullOrEmpty(rows[key].Name))
                    errors.Add($"The name of '{RowShort[key]}' cannot be empty.");
            }

            var halfLevels = below.Take(halfCount).ToList();
            var basementLevels = below.Skip(halfCount).Take(basementCount).ToList();
            var foundationLevels = below.Skip(halfCount + basementCount).ToList();
            if (config.FoundationFromDeepest)
                foundationLevels.Reverse();

            var mezzLevels = rest.Take(mezzCount).ToList();
            var middleLevels = rest.Skip(mezzCount).Take(levelCount).ToList();
            var rooftopLevels = rest.Skip(mezzCount + levelCount).Take(rooftopCount).ToList();
            var roofLevels = rest.Skip(mezzCount + levelCount + rooftopCount).ToList();

            var items = new List<(Element, string)>();
            for (int i = 0; i < halfLevels.Count; i++)
                items.Add((halfLevels[i].Element, FormatLevelName(rows["halfBasement"].Prefix, i + 1, rows["halfBasement"].Name, true, usePrefix)));
            for (int i = 0; i < basementLevels.Count; i++)
                items.Add((basementLevels[i].Element, FormatLevelName(rows["basement"].Prefix, i + 1, rows["basement"].Name, true, usePrefix)));
            for (int i = 0; i < foundationLevels.Count; i++)
                items.Add((foundationLevels[i].Element, FormatLevelName(rows["foundation"].Prefix, i + 1, rows["foundation"].Name, true, usePrefix)));
            if (terrain != null)
                items.Add((terrain.Element, FormatLevelName(rows["terrain"].Prefix, 0, rows["terrain"].Name, false, usePrefix)));
            items.Add((ground.Element, FormatLevelName(rows["ground"].Prefix, pbNumber, rows["ground"].Name, false, usePrefix)));
            for (int i = 0; i < mezzLevels.Count; i++)
                items.Add((mezzLevels[i].Element, FormatLevelName(rows["mezzanine"].Prefix, i + 1, rows["mezzanine"].Name, true, usePrefix)));
            for (int i = 0; i < middleLevels.Count; i++)
                items.Add((middleLevels[i].Element, FormatLevelName(rows["level"].Prefix, pbNumber + 1 + i, rows["level"].Name, true, usePrefix)));
            for (int i = 0; i < rooftopLevels.Count; i++)
                items.Add((rooftopLevels[i].Element, FormatLevelName(rows["rooftop"].Prefix, i + 1, rows["rooftop"].Name, true, usePrefix)));
            for (int i = 0; i < roofLevels.Count; i++)
                items.Add((roofLevels[i].Element, FormatLevelName(rows["roof"].Prefix, i + 1, rows["roof"].Name, true, usePrefix)));

            if (usePrefix && terrain != null && pbNumber == 0)
                warnings.Add("Level 0 and the base level will share number 00 (the names remain different).");

            return new LevelEvalResult
            {
                Items = items,
                Errors = errors,
                Warnings = warnings,
                LevelCount = levelCount,
                BasementCount = basementCount,
                FoundationCount = foundationCount,
                Terrain = terrain
            };
        }

        private static string BuildViewName(ViewPlan view, RenameConfig config, int index)
        {
            string name = view.Name ?? "";
            if (!config.KeepName && !string.IsNullOrEmpty(config.Search))
                name = name.Replace(config.Search, config.Replace);
            name = name.Trim();

            string separator = config.Separator;
            string suffix = config.Suffix;
            string body = string.IsNullOrEmpty(suffix) ? name : name + separator + suffix;

            if (config.Numbering && config.Sequence != null)
            {
                string number = config.Sequence.Format(index);
                if (config.NextToSeparator && !string.IsNullOrEmpty(suffix))
                    body = name + separator + number + separator + suffix;
                else if (config.AtStart)
                    body = number + separator + body;
                else
                    body = body + separator + number;
            }

            return body;
        }

        private static string BuildCopyName(string originalName, string autoName, DuplicateConfig config)
        {
            bool hasText = !string.IsNullOrEmpty(config.NewText);

            if (config.ReplaceCopy)
            {
                if (!hasText)
                    return autoName;
                return originalName + config.Separator + config.NewText;
            }

            if (hasText)
                return autoName + config.Separator + config.NewText;

            return autoName;
        }

        private static string ViewDisciplineName(RevitView view)
        {
            foreach (string name in DisciplineNames)
            {
                if (view.Discipline == DisciplineEnums[name])
                    return name;
            }
            return null;
        }

        // --------------------------------------------------------------------
        // UI builders (WinForms, dark theme)
        // --------------------------------------------------------------------

        private static Form BuildForm(int width, int height)
        {
            var form = new Form
            {
                Text = TITLE,
                ClientSize = new Size(width, height),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                AutoScaleMode = AutoScaleMode.None,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true,
                BackColor = ColBg,
                ForeColor = ColText,
                Font = UiFont
            };

            form.HandleCreated += (s, e) =>
            {
                try
                {
                    int enabled = 1;
                    DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
                }
                catch { }
            };

            return form;
        }

        private static Label MakeLabel(Form form, string text, int x, int y, int width, int height = 22, DrawingColor? color = null)
        {
            var label = new Label
            {
                AutoSize = false,
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(width, height),
                BackColor = DrawingColor.Transparent,
                ForeColor = color ?? ColText,
                Font = UiFont
            };
            form.Controls.Add(label);
            return label;
        }

        private static void SetLabelState(Label label, bool enabled)
        {
            label.ForeColor = enabled ? ColText : ColMuted;
        }

        private static Label MakeHeader(Form form, string text, int x, int y, int width)
        {
            var label = MakeLabel(form, text, x, y, width, 24, ColHeader);
            label.Font = UiFontBold;
            return label;
        }

        private static TextBox MakeText(Form form, int x, int y, int width, string text = "", bool enabled = true)
        {
            var textBox = new TextBox
            {
                Location = new DrawingPoint(x, y),
                Size = new Size(width, 24),
                Text = text,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = ColPanel,
                ForeColor = ColText,
                Font = UiFont,
                Enabled = enabled
            };
            textBox.EnabledChanged += (s, e) => textBox.BackColor = textBox.Enabled ? ColPanel : ColPanelDisabled;
            textBox.BackColor = textBox.Enabled ? ColPanel : ColPanelDisabled;
            form.Controls.Add(textBox);
            return textBox;
        }

        private static void FitDropDown(ComboBox combo)
        {
            int width = combo.Width;
            foreach (object item in combo.Items)
            {
                int w = TextRenderer.MeasureText(item.ToString(), combo.Font).Width + SystemInformation.VerticalScrollBarWidth + 12;
                if (w > width) width = w;
            }
            combo.DropDownWidth = width;
        }

        private static ComboBox MakeCombo(Form form, int x, int y, int width, IEnumerable<string> options, int selected = 0)
        {
            var combo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                Location = new DrawingPoint(x, y),
                Size = new Size(width, 24),
                BackColor = ColPanel,
                ForeColor = ColText,
                Font = UiFont
            };
            foreach (string option in options)
                combo.Items.Add(option);
            if (combo.Items.Count > 0)
                combo.SelectedIndex = Math.Max(0, Math.Min(selected, combo.Items.Count - 1));
            combo.EnabledChanged += (s, e) => combo.BackColor = combo.Enabled ? ColPanel : ColPanelDisabled;
            FitDropDown(combo);
            form.Controls.Add(combo);
            return combo;
        }

        private static void FillCombo(ComboBox combo, List<string> options, int selected = 0)
        {
            combo.Items.Clear();
            foreach (string option in options)
                combo.Items.Add(option);
            if (combo.Items.Count > 0)
                combo.SelectedIndex = Math.Max(0, Math.Min(selected, combo.Items.Count - 1));
            FitDropDown(combo);
        }

        private static CheckBox MakeCheck(Form form, string text, int x, int y, int width, bool isChecked = false)
        {
            var check = new CheckBox
            {
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(width, 24),
                Checked = isChecked,
                BackColor = DrawingColor.Transparent,
                ForeColor = ColText,
                Font = UiFont
            };
            form.Controls.Add(check);
            return check;
        }

        private static void StyleButton(Button button, DrawingColor back, DrawingColor border, bool bold)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = back;
            button.ForeColor = DrawingColor.White;
            button.FlatAppearance.BorderColor = border;
            button.FlatAppearance.BorderSize = 1;
            button.UseVisualStyleBackColor = false;
            button.Font = bold ? UiFontBold : UiFont;
        }

        private static void MakeButtons(Form form, int width, int height, string okText, Func<List<string>> validate)
        {
            var okButton = new Button
            {
                Text = okText,
                Size = new Size(120, 30),
                Location = new DrawingPoint(width - 242, height - 42)
            };
            StyleButton(okButton, ColGreen, ColGreenBorder, true);

            var cancelButton = new Button
            {
                Text = "Cancel",
                Size = new Size(100, 30),
                Location = new DrawingPoint(width - 112, height - 42),
                DialogResult = DialogResult.Cancel
            };
            StyleButton(cancelButton, ColDanger, ColDangerBorder, false);

            okButton.Click += (s, e) =>
            {
                var errors = validate();
                if (errors != null && errors.Count > 0)
                    MessageBox.Show(form, string.Join("\n", errors), TITLE);
                else
                    form.DialogResult = DialogResult.OK;
            };

            form.Controls.Add(okButton);
            form.Controls.Add(cancelButton);
            form.AcceptButton = okButton;
            form.CancelButton = cancelButton;
        }

        private static string ShowList(List<string> options, string message, string okText = "OK")
        {
            int width = 600;
            int height = 330;
            using (var form = BuildForm(width, height))
            {
                MakeLabel(form, message, 12, 10, width - 24, 26);
                var listBox = new ListBox
                {
                    Location = new DrawingPoint(12, 42),
                    Size = new Size(width - 24, height - 100),
                    BackColor = ColPanel,
                    ForeColor = ColText,
                    BorderStyle = BorderStyle.FixedSingle,
                    Font = UiFont,
                    ItemHeight = 22
                };
                foreach (string option in options)
                    listBox.Items.Add(option);
                if (listBox.Items.Count > 0)
                    listBox.SelectedIndex = 0;
                form.Controls.Add(listBox);

                MakeButtons(form, width, height, okText, () => new List<string>());
                listBox.DoubleClick += (s, e) => form.DialogResult = DialogResult.OK;

                if (form.ShowDialog() != DialogResult.OK || listBox.SelectedItem == null)
                    return null;
                return listBox.SelectedItem.ToString();
            }
        }

        private static void Notify(string message) => TaskDialog.Show(TITLE, message);

        private static bool AskYesNo(string message)
        {
            var dialog = new TaskDialog(TITLE)
            {
                MainInstruction = message
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Yes");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "No");
            return dialog.Show() == TaskDialogResult.CommandLink1;
        }

        private static bool ShowPreviewConfirm(string title, string[] columns, List<string[]> rows, string question)
        {
            int width = 860;
            int height = 540;
            using (var form = BuildForm(width, height))
            {
                form.Text = $"{TITLE} - {title}";
                MakeHeader(form, title, 12, 10, width - 24);

                var grid = new DataGridView
                {
                    Location = new DrawingPoint(12, 38),
                    Size = new Size(width - 24, height - 118),
                    ReadOnly = true,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    RowHeadersVisible = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                    BackgroundColor = ColBg,
                    GridColor = ColBorder,
                    BorderStyle = BorderStyle.FixedSingle,
                    EnableHeadersVisualStyles = false,
                    ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single,
                    CellBorderStyle = DataGridViewCellBorderStyle.Single,
                    Font = UiFont
                };
                grid.DefaultCellStyle.BackColor = ColPanel;
                grid.DefaultCellStyle.ForeColor = ColText;
                grid.DefaultCellStyle.SelectionBackColor = ColGreen;
                grid.DefaultCellStyle.SelectionForeColor = DrawingColor.White;
                grid.ColumnHeadersDefaultCellStyle.BackColor = ColSecondary;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = ColText;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = ColSecondary;
                grid.ColumnHeadersDefaultCellStyle.Font = UiFontBold;

                foreach (string col in columns)
                    grid.Columns.Add(col, col);
                foreach (var row in rows)
                    grid.Rows.Add(row);
                form.Controls.Add(grid);

                MakeLabel(form, question, 12, height - 66, width - 270, 26);
                var btnYes = new Button
                {
                    Text = "Yes, apply",
                    Size = new Size(130, 30),
                    Location = new DrawingPoint(width - 252, height - 42),
                    DialogResult = DialogResult.Yes
                };
                StyleButton(btnYes, ColGreen, ColGreenBorder, true);
                var btnNo = new Button
                {
                    Text = "No",
                    Size = new Size(100, 30),
                    Location = new DrawingPoint(width - 112, height - 42),
                    DialogResult = DialogResult.No
                };
                StyleButton(btnNo, ColDanger, ColDangerBorder, false);
                form.Controls.Add(btnYes);
                form.Controls.Add(btnNo);
                form.AcceptButton = btnYes;
                form.CancelButton = btnNo;

                return form.ShowDialog() == DialogResult.Yes;
            }
        }

        private static void ShowReportDialog(string title, List<(string Section, List<string> Lines)> sections)
        {
            var sb = new StringBuilder();
            foreach (var (section, lines) in sections)
            {
                sb.AppendLine($"=== {section} ===");
                if (lines.Count == 0)
                    sb.AppendLine("(none)");
                else
                {
                    foreach (string line in lines)
                        sb.AppendLine(line);
                }
                sb.AppendLine();
            }

            int width = 720;
            int height = 500;
            using (var form = BuildForm(width, height))
            {
                form.Text = $"{TITLE} - {title}";
                var txt = new TextBox
                {
                    Location = new DrawingPoint(12, 12),
                    Size = new Size(width - 24, height - 68),
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    BorderStyle = BorderStyle.FixedSingle,
                    BackColor = ColPanel,
                    ForeColor = ColText,
                    Font = new Font("Consolas", 9.5f),
                    Text = sb.ToString()
                };
                form.Controls.Add(txt);

                var btnOk = new Button
                {
                    Text = "Close",
                    Size = new Size(110, 30),
                    Location = new DrawingPoint(width - 122, height - 42),
                    DialogResult = DialogResult.OK
                };
                StyleButton(btnOk, ColSecondary, ColBorder, false);
                form.Controls.Add(btnOk);
                form.AcceptButton = btnOk;
                txt.Select(0, 0);
                form.ShowDialog();
            }
        }

        // --------------------------------------------------------------------
        // Main dialogs
        // --------------------------------------------------------------------

        private (Func<List<ViewPlan>> Matched, int Bottom) AddFilterBlock(
            Form form, List<ViewPlan> views, ViewQuery query, int y, int width, string containsLabel, Action onChange)
        {
            MakeHeader(form, "Views to process (filter)", 12, y, width - 24);
            int controlX = 360;
            int controlWidth = width - controlX - 12;
            MakeLabel(form, "Discipline:", 12, y + 32, 340);
            var disciplineCombo = MakeCombo(form, controlX, y + 28, controlWidth, new[] { ANY }.Concat(DisciplineNames));
            MakeLabel(form, "Sub-discipline:", 12, y + 67, 340);
            var subdiscCombo = MakeCombo(form, controlX, y + 63, controlWidth, new[] { ANY, EMPTY });
            MakeLabel(form, containsLabel, 12, y + 102, 340);
            var containsBox = MakeText(form, controlX, y + 98, controlWidth);
            var countLabel = MakeLabel(form, "", 12, y + 134, width - 24, 24, ColMuted);

            bool busy = false;

            List<ViewPlan> Matched()
            {
                string disc = disciplineCombo.SelectedItem?.ToString() ?? ANY;
                string sub = subdiscCombo.SelectedItem?.ToString() ?? ANY;
                var filter = new ViewFilter(disc, sub, containsBox.Text);
                return views.Where(v => filter.Matches(v, query)).ToList();
            }

            void RefreshCount(bool notifyParent)
            {
                countLabel.Text = $"Views matching the filter: {Matched().Count}";
                if (notifyParent) onChange?.Invoke();
            }

            void RebuildSubdiscs()
            {
                busy = true;
                try
                {
                    string choice = disciplineCombo.SelectedItem?.ToString() ?? ANY;
                    var pool = views.Where(v => choice == ANY || ViewDisciplineName(v) == choice);
                    string previous = subdiscCombo.SelectedItem?.ToString() ?? ANY;
                    var options = new List<string> { ANY, EMPTY };
                    options.AddRange(query.GetDistinctSubdiscs(pool));
                    int idx = options.IndexOf(previous);
                    FillCombo(subdiscCombo, options, idx >= 0 ? idx : 0);
                }
                finally
                {
                    busy = false;
                }
            }

            RebuildSubdiscs();
            RefreshCount(false);

            disciplineCombo.SelectedIndexChanged += (s, e) =>
            {
                RebuildSubdiscs();
                RefreshCount(true);
            };
            subdiscCombo.SelectedIndexChanged += (s, e) => { if (!busy) RefreshCount(true); };
            containsBox.TextChanged += (s, e) => { if (!busy) RefreshCount(true); };

            return (Matched, y + 168);
        }

        private LevelConfig ShowLevelsDialog(List<LevelInfo> below, List<LevelInfo> above)
        {
            var candidates = GroundCandidates(above);
            var initialGround = DefaultGround(above);
            int initialRest = above.Count - above.IndexOf(initialGround) - 1;
            int width = 880;
            int height = 660;

            using (var form = BuildForm(width, height))
            {
                var summary = MakeLabel(form, "", 12, 10, width - 24, 108);
                MakeLabel(form, "Base level:", 12, 126, 120);
                var groundCombo = MakeCombo(
                    form, 136, 122, 400,
                    candidates.Select(l => $"{l.Name}  ({l.ElevationM:+0.00;-0.00;0.00} m)"),
                    candidates.IndexOf(initialGround));
                MakeLabel(form, "Base number:", 560, 126, 120);
                var numberCombo = MakeCombo(form, 684, 122, 90, new[] { "00", "01" }, 0);

                var prefixCheck = MakeCheck(form, "Use prefix (helps sort views)", 12, 160, 380, true);
                var foundationCheck = MakeCheck(form, "Foundation levels (ND) below basements", 12, 192, 400);
                MakeLabel(form, "Numbering foundation:", 430, 196, 170);
                var orderCombo = MakeCombo(form, 606, 192, 262, FoundationOrders, 0);

                MakeLabel(form, "Type", 12, 232, 320);
                MakeLabel(form, "Quantity", 340, 232, 80);
                MakeLabel(form, "Prefix", 430, 232, 90);
                MakeLabel(form, "Name", 530, 232, 200);

                var qtyControls = new Dictionary<string, System.Windows.Forms.Control>();
                var prefixBoxes = new Dictionary<string, TextBox>();
                var nameBoxes = new Dictionary<string, TextBox>();
                var editableMap = new Dictionary<string, bool>();

                int y = 258;
                foreach (var row in LevelRows)
                {
                    MakeLabel(form, row.Title, 12, y + 3, 320);
                    System.Windows.Forms.Control qty;
                    if (row.Editable)
                    {
                        string def = (row.Key == "roof" && initialRest >= 1) ? "1" : "0";
                        qty = MakeText(form, 340, y, 80, def);
                    }
                    else
                    {
                        qty = MakeLabel(form, "", 340, y + 3, 80);
                    }
                    qtyControls[row.Key] = qty;
                    prefixBoxes[row.Key] = MakeText(form, 430, y, 90, row.DefaultPrefix);
                    nameBoxes[row.Key] = MakeText(form, 530, y, width - 542, row.DefaultName);
                    editableMap[row.Key] = row.Editable;
                    y += 30;
                }

                var status = MakeLabel(form, "", 12, y + 8, width - 24, 64);
                LevelInfo lastGround = null;
                bool busy = false;
                bool lastFoundation = false;

                LevelConfig ReadConfig()
                {
                    var counts = new Dictionary<string, int?>();
                    foreach (string key in new[] { "roof", "rooftop", "mezzanine", "halfBasement", "basement" })
                        counts[key] = ParseCount(qtyControls[key].Text);

                    var rows = new Dictionary<string, (string, string)>();
                    foreach (var row in LevelRows)
                        rows[row.Key] = (prefixBoxes[row.Key].Text.Trim(), nameBoxes[row.Key].Text.Trim());

                    return new LevelConfig
                    {
                        Ground = candidates[groundCombo.SelectedIndex],
                        PbNumber = int.Parse(numberCombo.SelectedItem.ToString()),
                        UsePrefix = prefixCheck.Checked,
                        UseFoundation = foundationCheck.Checked,
                        FoundationFromDeepest = orderCombo.SelectedIndex == 0,
                        Counts = counts,
                        Rows = rows
                    };
                }

                void Refresh()
                {
                    if (busy) return;
                    busy = true;
                    try
                    {
                        var ground = candidates[groundCombo.SelectedIndex];
                        var terrain = FindTerrain(above, ground);
                        if (!ReferenceEquals(lastGround, ground))
                        {
                            lastGround = ground;
                            numberCombo.SelectedIndex = terrain != null ? 1 : 0;
                        }
                        if (lastFoundation != foundationCheck.Checked)
                        {
                            lastFoundation = foundationCheck.Checked;
                            if (foundationCheck.Checked)
                                qtyControls["basement"].Text = "0";
                        }

                        var config = ReadConfig();
                        var result = EvaluateLevels(below, above, ground, config);
                        summary.Text = DescribeLevels(below, above, ground);

                        bool hasBelow = below.Count > 0;
                        bool useFoundation = config.UseFoundation;
                        var rowEnabled = new Dictionary<string, bool>
                        {
                            { "terrain", terrain != null },
                            { "halfBasement", hasBelow },
                            { "basement", hasBelow },
                            { "foundation", hasBelow && useFoundation }
                        };

                        foreach (var row in LevelRows)
                        {
                            bool enabled = !rowEnabled.TryGetValue(row.Key, out bool en) || en;
                            nameBoxes[row.Key].Enabled = enabled;
                            prefixBoxes[row.Key].Enabled = enabled && config.UsePrefix;
                            if (editableMap[row.Key])
                                qtyControls[row.Key].Enabled = enabled;
                        }
                        qtyControls["basement"].Enabled = hasBelow && useFoundation;
                        orderCombo.Enabled = useFoundation;
                        if (!hasBelow && qtyControls["halfBasement"].Text != "0")
                            qtyControls["halfBasement"].Text = "0";

                        qtyControls["level"].Text = result.LevelCount.ToString();
                        if (!useFoundation)
                            qtyControls["basement"].Text = result.BasementCount.ToString();
                        qtyControls["foundation"].Text = result.FoundationCount.ToString();
                        qtyControls["ground"].Text = "1";
                        qtyControls["terrain"].Text = terrain != null ? "1" : "-";

                        if (result.Errors.Count > 0)
                        {
                            status.ForeColor = ColError;
                            status.Text = string.Join("\n", result.Errors.Select(e => "• " + e));
                        }
                        else if (result.Warnings.Count > 0)
                        {
                            status.ForeColor = ColWarning;
                            status.Text = string.Join("\n", result.Warnings.Select(w => "• " + w));
                        }
                        else
                        {
                            status.ForeColor = ColOk;
                            status.Text = "All good. You will review the final names in the preview.";
                        }
                    }
                    finally
                    {
                        busy = false;
                    }
                }

                groundCombo.SelectedIndexChanged += (s, e) => Refresh();
                numberCombo.SelectedIndexChanged += (s, e) => Refresh();
                orderCombo.SelectedIndexChanged += (s, e) => Refresh();
                prefixCheck.CheckedChanged += (s, e) => Refresh();
                foundationCheck.CheckedChanged += (s, e) => Refresh();
                foreach (var row in LevelRows)
                {
                    prefixBoxes[row.Key].TextChanged += (s, e) => Refresh();
                    nameBoxes[row.Key].TextChanged += (s, e) => Refresh();
                    if (editableMap[row.Key])
                        qtyControls[row.Key].TextChanged += (s, e) => Refresh();
                }

                MakeButtons(form, width, height, "Next", () =>
                {
                    var cfg = ReadConfig();
                    return EvaluateLevels(below, above, cfg.Ground, cfg).Errors;
                });

                Refresh();
                if (form.ShowDialog() != DialogResult.OK)
                    return null;
                return ReadConfig();
            }
        }

        private DuplicateConfig ShowDuplicateDialog(List<ViewPlan> views)
        {
            int width = 820;
            int height = 610;
            using (var form = BuildForm(width, height))
            {
                Action refreshCopySubdiscsAction = null;
                var block = AddFilterBlock(form, views, _query, 10, width, "View name contains:", () => refreshCopySubdiscsAction?.Invoke());
                int y = block.Bottom;

                MakeHeader(form, "Copy names", 12, y, width - 24);
                MakeLabel(form, "Duplicate type:", 12, y + 32, 340);
                var optionCombo = MakeCombo(form, 360, y + 28, width - 372, DuplicateOptions.Select(o => o.Label));
                var replaceCheck = MakeCheck(form, "(Recommended) Replace \"Copy N\" in the copy name with my text", 12, y + 62, width - 24, true);
                MakeLabel(form, "New text:", 12, y + 98, 340);
                var textBox = MakeText(form, 360, y + 94, width - 372);
                MakeLabel(form, "Separator:", 12, y + 134, 340);
                var separatorCombo = MakeCombo(form, 360, y + 130, 160, SeparatorNames);
                MakeLabel(form, "Note: the final name cannot match another view's name (Revit does not allow it). If it does, (2) is appended and it is flagged in the preview.", 12, y + 170, width - 24, 44, ColWarning);

                int y2 = y + 228;
                MakeHeader(form, "Discipline and sub-discipline of the copies", 12, y2, width - 24);
                MakeLabel(form, "Copy discipline:", 12, y2 + 32, 340);
                var disciplineCombo = MakeCombo(form, 360, y2 + 28, width - 372, new[] { KEEP }.Concat(DisciplineNames));
                MakeLabel(form, "Copy sub-discipline:", 12, y2 + 67, 340);
                var subdiscCombo = MakeCombo(form, 360, y2 + 63, width - 372, new[] { KEEP, NEW });
                MakeLabel(form, "New sub-discipline:", 12, y2 + 102, 340);
                var newBox = MakeText(form, 360, y2 + 98, width - 372, "", false);

                void RefreshNew()
                {
                    newBox.Enabled = subdiscCombo.SelectedItem?.ToString() == NEW;
                }

                void RefreshCopySubdiscs()
                {
                    string previous = subdiscCombo.SelectedItem?.ToString() ?? KEEP;
                    var options = new List<string> { KEEP };
                    options.AddRange(SubdiscsForDiscipline(disciplineCombo.SelectedItem?.ToString() ?? KEEP, block.Matched()));
                    options.Add(NEW);
                    int idx = options.IndexOf(previous);
                    FillCombo(subdiscCombo, options, idx >= 0 ? idx : 0);
                    RefreshNew();
                }

                refreshCopySubdiscsAction = RefreshCopySubdiscs;

                DuplicateConfig ReadConfig()
                {
                    string subChoice = subdiscCombo.SelectedItem?.ToString() ?? KEEP;
                    string subMode = subChoice == KEEP ? "keep" : "value";
                    string subVal = subChoice == KEEP ? "" : (subChoice == NEW ? newBox.Text.Trim() : subChoice);
                    return new DuplicateConfig
                    {
                        Targets = block.Matched(),
                        Option = DuplicateOptions[optionCombo.SelectedIndex].Value,
                        ReplaceCopy = replaceCheck.Checked,
                        NewText = textBox.Text.Trim(),
                        Separator = Separators[separatorCombo.SelectedItem.ToString()],
                        Discipline = disciplineCombo.SelectedItem.ToString(),
                        SubdiscMode = subMode,
                        Subdisc = subVal
                    };
                }

                disciplineCombo.SelectedIndexChanged += (s, e) => RefreshCopySubdiscs();
                subdiscCombo.SelectedIndexChanged += (s, e) => RefreshNew();
                RefreshCopySubdiscs();

                MakeButtons(form, width, height, "Duplicate", () =>
                {
                    var cfg = ReadConfig();
                    var errors = new List<string>();
                    if (cfg.Targets.Count == 0)
                        errors.Add("No views match the filter.");
                    if (cfg.SubdiscMode == "value" && string.IsNullOrEmpty(cfg.Subdisc))
                        errors.Add("Enter the name of the new sub-discipline.");
                    return errors;
                });

                form.ActiveControl = textBox;
                if (form.ShowDialog() != DialogResult.OK)
                    return null;
                return ReadConfig();
            }
        }

        private RenameConfig ShowRenameDialog(List<ViewPlan> views)
        {
            int width = 820;
            int height = 640;
            using (var form = BuildForm(width, height))
            {
                Action refreshAction = null;
                var block = AddFilterBlock(form, views, _query, 10, width, "View name contains (empty = all):", () => refreshAction?.Invoke());
                int y = block.Bottom;

                MakeHeader(form, "How to rename", 12, y, width - 24);
                var keepCheck = MakeCheck(form, "Keep current name", 12, y + 30, width - 24);
                var searchLabel = MakeLabel(form, "Find and replace in name", 12, y + 64, width - 24);
                var searchBox = MakeText(form, 12, y + 88, width - 24);
                var replaceLabel = MakeLabel(form, "Replace with", 12, y + 122, width - 24);
                var replaceBox = MakeText(form, 12, y + 146, width - 24, "", false);

                var suffixLabel = MakeLabel(form, "Suffix", 12, y + 182, 340);
                var suffixBox = MakeText(form, 12, y + 206, 340, "", false);
                var separatorLabel = MakeLabel(form, "Separator", 380, y + 182, 200);
                var separatorCombo = MakeCombo(form, 380, y + 206, 180, SeparatorNames);
                separatorCombo.Enabled = false;

                var numberingCheck = MakeCheck(form, "Numbering", 12, y + 246, 200);
                var startLabel = MakeLabel(form, "Start:", 12, y + 280, 50);
                var startBox = MakeText(form, 66, y + 276, 90, "1", false);
                var positionLabel = MakeLabel(form, "Position:", 180, y + 280, 70);
                var positionCombo = MakeCombo(form, 254, y + 276, 130, new[] { "At start", "At end" }, 1);
                positionCombo.Enabled = false;
                var nextCheck = MakeCheck(form, "Next to separator", 410, y + 276, 220);
                nextCheck.Enabled = false;
                var hintLabel = MakeLabel(form, "Start examples: 0, 1, 01, A, a", 12, y + 310, width - 24, 22, ColMuted);

                var exampleLabel = MakeLabel(form, "", 12, y + 342, width - 24, 48, ColMuted);

                RenameConfig ReadConfig()
                {
                    bool keep = keepCheck.Checked;
                    bool numbering = numberingCheck.Checked;
                    string search = keep ? "" : searchBox.Text;
                    NumberSequence.TryParse(startBox.Text, out NumberSequence sequence);

                    return new RenameConfig
                    {
                        Targets = block.Matched(),
                        KeepName = keep,
                        Search = search,
                        Replace = !string.IsNullOrEmpty(search) ? replaceBox.Text : "",
                        Suffix = suffixBox.Enabled ? suffixBox.Text.Trim() : "",
                        Separator = Separators[separatorCombo.SelectedItem.ToString()],
                        Numbering = numbering && sequence != null,
                        Sequence = sequence,
                        AtStart = positionCombo.SelectedIndex == 0,
                        NextToSeparator = numbering && nextCheck.Checked
                    };
                }

                void Refresh()
                {
                    bool keep = keepCheck.Checked;
                    bool numbering = numberingCheck.Checked;

                    searchBox.Enabled = !keep;
                    SetLabelState(searchLabel, !keep);
                    replaceBox.Enabled = !keep && !string.IsNullOrEmpty(searchBox.Text);
                    SetLabelState(replaceLabel, replaceBox.Enabled);

                    bool suffixEnabled = keep || numbering;
                    suffixBox.Enabled = suffixEnabled;
                    separatorCombo.Enabled = suffixEnabled;
                    SetLabelState(suffixLabel, suffixEnabled);
                    SetLabelState(separatorLabel, suffixEnabled);

                    startBox.Enabled = numbering;
                    nextCheck.Enabled = numbering;
                    positionCombo.Enabled = numbering && !nextCheck.Checked;
                    SetLabelState(startLabel, numbering);
                    SetLabelState(positionLabel, positionCombo.Enabled);

                    var cfg = ReadConfig();
                    if (cfg.Targets.Count > 0)
                    {
                        var first = cfg.Targets[0];
                        exampleLabel.Text = $"Example (first view):\n'{first.Name}'  →  '{BuildViewName(first, cfg, 0)}'";
                    }
                    else
                    {
                        exampleLabel.Text = "No views match the filter.";
                    }
                }

                refreshAction = Refresh;
                keepCheck.CheckedChanged += (s, e) => Refresh();
                numberingCheck.CheckedChanged += (s, e) => Refresh();
                nextCheck.CheckedChanged += (s, e) => Refresh();
                searchBox.TextChanged += (s, e) => Refresh();
                replaceBox.TextChanged += (s, e) => Refresh();
                suffixBox.TextChanged += (s, e) => Refresh();
                startBox.TextChanged += (s, e) => Refresh();
                separatorCombo.SelectedIndexChanged += (s, e) => Refresh();
                positionCombo.SelectedIndexChanged += (s, e) => Refresh();
                Refresh();

                MakeButtons(form, width, height, "Continue", () =>
                {
                    var cfg = ReadConfig();
                    var errors = new List<string>();
                    if (cfg.Targets.Count == 0)
                        errors.Add("No views match the filter.");
                    if (numberingCheck.Checked && !NumberSequence.TryParse(startBox.Text, out _))
                        errors.Add("Numbering start must be a number (0, 1, 01) or letters (A, a).");
                    bool hasWork = (!cfg.KeepName && !string.IsNullOrEmpty(cfg.Search))
                                   || !string.IsNullOrEmpty(cfg.Suffix)
                                   || cfg.Numbering;
                    if (errors.Count == 0 && !hasWork)
                        errors.Add("Nothing to apply: enter text to find, a suffix, or enable Numbering.");
                    return errors;
                });

                if (form.ShowDialog() != DialogResult.OK)
                    return null;
                return ReadConfig();
            }
        }

        // --------------------------------------------------------------------
        // Menu actions
        // --------------------------------------------------------------------

        private void PreviewAndApply(List<RenamePlanItem> plan, string transactionName)
        {
            if (plan.Count == 0)
            {
                Notify("There are no changes to apply.");
                return;
            }

            var rows = plan.Select(p => new[] { p.OldName, p.NewName, p.Suffixed ? "yes" : "" }).ToList();
            if (!ShowPreviewConfirm(transactionName, new[] { "Current", "New", "Duplicate suffix" }, rows, $"Apply {plan.Count} change(s)?"))
                return;

            var failed = _renamer.Apply(plan, transactionName);
            var failedNames = new HashSet<string>(failed.Select(f => f.NewName));

            ShowReportDialog(transactionName, new List<(string, List<string>)>
            {
                ($"{transactionName}: renamed", plan.Where(p => !failedNames.Contains(p.NewName)).Select(p => p.NewName).ToList()),
                ("With duplicate suffix", plan.Where(p => p.Suffixed).Select(p => p.NewName).ToList()),
                ("Failures", failed.Select(f => $"{f.OldName} -> {f.NewName}: {f.Error}").ToList())
            });
        }

        private void CambiarNiveles()
        {
            var levels = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var infos = levels.Select(l => new LevelInfo(l, l.Name, l.Elevation * FeetToMeters)).ToList();
            var (below, above) = SplitLevels(infos);

            if (above.Count == 0)
            {
                Notify("There are no levels with elevation >= 0.");
                return;
            }

            var config = ShowLevelsDialog(below, above);
            if (config == null) throw new CancelledException();

            var result = EvaluateLevels(below, above, config.Ground, config);
            var plan = _renamer.PlanRenames(result.Items, typeof(Level));
            PreviewAndApply(plan, "Rename levels");
        }

        private List<string> SubdiscsForDiscipline(string choice, List<ViewPlan> targets)
        {
            var views = _query.GetPlanViews();
            var names = choice == KEEP
                ? new HashSet<string>(targets.Select(ViewDisciplineName).Where(n => n != null))
                : new HashSet<string> { choice };

            return _query.GetDistinctSubdiscs(views.Where(v => names.Contains(ViewDisciplineName(v))));
        }

        private void ReleaseTemplateParameter(RevitView view, ElementId parameterId)
        {
            var template = _doc.GetElement(view.ViewTemplateId) as RevitView;
            if (template == null) return;
            var nonControlled = new List<ElementId>(template.GetNonControlledTemplateParameterIds());
            if (!nonControlled.Contains(parameterId))
            {
                nonControlled.Add(parameterId);
                template.SetNonControlledTemplateParameterIds(nonControlled);
            }
        }

        private void AssignDiscipline(RevitView view, ViewDiscipline discipline)
        {
            try
            {
                view.Discipline = discipline;
            }
            catch
            {
                if (view.ViewTemplateId == ElementId.InvalidElementId)
                    throw;
                ReleaseTemplateParameter(view, new ElementId(BuiltInParameter.VIEW_DISCIPLINE));
                view.Discipline = discipline;
            }
        }

        private void AssignSubdisc(RevitView view, Parameter parameter, string value)
        {
            if (parameter.IsReadOnly && view.ViewTemplateId != ElementId.InvalidElementId)
                ReleaseTemplateParameter(view, parameter.Id);
            parameter.Set(value);
        }

        private void DuplicarVistas()
        {
            var views = _query.GetPlanViews();
            var config = ShowDuplicateDialog(views);
            if (config == null) throw new CancelledException();

            var option = Enum.Parse<ViewDuplicateOption>(config.Option);
            var taken = _query.GetTakenNames(typeof(RevitView), new HashSet<long>());
            var created = new List<RevitView>();
            var skipped = new List<string>();
            var errors = new List<string>();
            var rows = new List<string[]>();

            using (var transaction = new Transaction(_doc, "Duplicate views"))
            {
                transaction.Start();
                try
                {
                    foreach (var view in config.Targets)
                    {
                        string originalName = view.Name;
                        if (!view.CanViewBeDuplicated(option))
                        {
                            skipped.Add(originalName);
                            continue;
                        }

                        var copy = _doc.GetElement(view.Duplicate(option)) as RevitView;
                        string autoName = copy.Name;
                        string candidate = BuildCopyName(originalName, autoName, config);
                        string finalName = autoName;
                        bool suffixed = false;

                        if (candidate != autoName)
                        {
                            finalName = _renamer.UniqueName(candidate, taken);
                            suffixed = finalName != candidate;
                            try
                            {
                                copy.Name = finalName;
                            }
                            catch (Exception error)
                            {
                                errors.Add($"{originalName}: could not rename to '{finalName}' -> {error.Message}");
                                finalName = autoName;
                            }
                        }

                        taken.Add(finalName);

                        try
                        {
                            if (config.Discipline != KEEP)
                                AssignDiscipline(copy, DisciplineEnums[config.Discipline]);

                            if (config.SubdiscMode == "value")
                            {
                                Parameter parameter = copy.LookupParameter(PARAM_SUBDISC);
                                if (parameter == null)
                                    errors.Add($"{finalName}: the parameter {PARAM_SUBDISC} does not exist");
                                else
                                    AssignSubdisc(copy, parameter, config.Subdisc);
                            }
                        }
                        catch (Exception error)
                        {
                            errors.Add($"{finalName}: {error.Message}");
                        }

                        created.Add(copy);
                        rows.Add(new[]
                        {
                            originalName,
                            finalName,
                            ViewDisciplineName(copy) ?? "-",
                            _query.GetSubdisc(copy) ?? "-",
                            suffixed ? "yes" : ""
                        });
                    }

                    if (created.Count == 0)
                    {
                        transaction.RollBack();
                        ShowReportDialog("Duplicate views", new List<(string, List<string>)> { ("Could not be duplicated", skipped) });
                        return;
                    }

                    if (ShowPreviewConfirm(
                        "Copies preview",
                        new[] { "Original", "Copy", "Discipline", "Sub-discipline", "Duplicate suffix" },
                        rows,
                        $"{created.Count} copy(ies) created. Confirm the changes?"))
                    {
                        transaction.Commit();
                    }
                    else
                    {
                        transaction.RollBack();
                        Notify("Changes discarded.");
                        return;
                    }
                }
                catch
                {
                    if (transaction.HasStarted()) transaction.RollBack();
                    throw;
                }
            }

            ShowReportDialog("Duplicate views", new List<(string, List<string>)>
            {
                ("Copies created", created.Select(v => v.Name).ToList()),
                ("Could not be duplicated", skipped),
                ("Errors", errors)
            });
        }

        private void RenombrarVistas()
        {
            var views = _query.GetPlanViews();
            var config = ShowRenameDialog(views);
            if (config == null) throw new CancelledException();

            var items = config.Targets.Select((v, i) => ((Element)v, BuildViewName(v, config, i))).ToList();
            var plan = _renamer.PlanRenames(items, typeof(RevitView));
            PreviewAndApply(plan, "Rename views");
        }

        public void EjecutarMenuPrincipal()
        {
            var opciones = new List<(string Label, Action Action)>
            {
                ("1.0 - Rename levels", CambiarNiveles),
                ("2.0 - Duplicate views and assign discipline / sub-discipline", DuplicarVistas),
                ("3.0 - Rename views", RenombrarVistas)
            };
            var acciones = opciones.ToDictionary(o => o.Label, o => o.Action);

            while (true)
            {
                string seleccion = ShowList(opciones.Select(o => o.Label).ToList(), "Select an option.", "Run");
                if (string.IsNullOrEmpty(seleccion))
                    break;
                try
                {
                    acciones[seleccion]();
                }
                catch (CancelledException) { }
            }
        }
    }
}
