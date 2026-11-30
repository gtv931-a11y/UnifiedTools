using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using DrawingColor = System.Drawing.Color;
using DrawingPoint = System.Drawing.Point;
using Form = System.Windows.Forms.Form;
using TextBox = System.Windows.Forms.TextBox;
using RevitView = Autodesk.Revit.DB.View;

namespace UnifiedTools.Commands.RemoveDuplicate
{
    [Transaction(TransactionMode.Manual)]
    public class RemoveDuplicateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                MessageBox.Show("There is no active document in Revit.", "Remove Duplicates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return Result.Cancelled;
            }

            var remover = new DuplicateRemover(uidoc.Document, uidoc);
            using (var form = new DuplicateRemoverDarkForm(remover))
            {
                form.ShowDialog();
            }
            return Result.Succeeded;
        }
    }

    internal static class OstCatalog
    {
        public static readonly (string Group, (string Name, string Ost)[] Items)[] Groups =
        {
            ("Structural", new[]
            {
                ("Beams & Braces", "OST_StructuralFraming"),
                ("Structural Columns", "OST_StructuralColumns"),
                ("Foundations", "OST_StructuralFoundation"),
                ("Trusses", "OST_StructuralTruss"),
                ("Structural Connections", "OST_StructConnections"),
                ("Structural Stiffeners", "OST_StructuralStiffener"),
                ("Structural Tendons", "OST_StructuralTendons"),
                ("Rebar", "OST_Rebar"),
                ("Rebar Couplers", "OST_Coupler"),
                ("Area Reinforcement", "OST_AreaRein"),
                ("Path Reinforcement", "OST_PathRein"),
                ("Fabric Reinforcement", "OST_FabricReinforcement"),
                ("Fabric Areas", "OST_FabricAreas"),
            }),
            ("Architecture", new[]
            {
                ("Walls", "OST_Walls"),
                ("Floors", "OST_Floors"),
                ("Roofs", "OST_Roofs"),
                ("Ceilings", "OST_Ceilings"),
                ("Doors", "OST_Doors"),
                ("Windows", "OST_Windows"),
                ("Stairs", "OST_Stairs"),
                ("Railings", "OST_StairsRailing"),
                ("Ramps", "OST_Ramps"),
                ("Architectural Columns", "OST_Columns"),
                ("Curtain Wall Panels", "OST_CurtainWallPanels"),
                ("Curtain Wall Mullions", "OST_CurtainWallMullions"),
                ("Casework", "OST_Casework"),
                ("Furniture", "OST_Furniture"),
                ("Furniture Systems", "OST_FurnitureSystems"),
                ("Shaft Openings", "OST_ShaftOpening"),
                ("Roof Soffits", "OST_RoofSoffit"),
                ("Fascias", "OST_Fascia"),
                ("Gutters", "OST_Gutter"),
                ("Specialty Equipment", "OST_SpecialityEquipment"),
                ("Medical Equipment", "OST_MedicalEquipment"),
                ("Food Service Equipment", "OST_FoodServiceEquipment"),
            }),
            ("Mechanical (HVAC)", new[]
            {
                ("Mechanical Equipment", "OST_MechanicalEquipment"),
                ("Ducts", "OST_DuctCurves"),
                ("Flex Ducts", "OST_FlexDuctCurves"),
                ("Duct Fittings", "OST_DuctFitting"),
                ("Duct Accessories", "OST_DuctAccessory"),
                ("Air Terminals", "OST_DuctTerminal"),
                ("Duct Insulation", "OST_DuctInsulations"),
                ("Duct Lining", "OST_DuctLinings"),
                ("Mechanical Control Devices", "OST_MechanicalControlDevices"),
            }),
            ("Plumbing & Piping", new[]
            {
                ("Pipes", "OST_PipeCurves"),
                ("Flex Pipes", "OST_FlexPipeCurves"),
                ("Pipe Fittings", "OST_PipeFitting"),
                ("Pipe Accessories", "OST_PipeAccessory"),
                ("Pipe Insulation", "OST_PipeInsulations"),
                ("Plumbing Fixtures", "OST_PlumbingFixtures"),
                ("Plumbing Equipment", "OST_PlumbingEquipment"),
            }),
            ("Fire Protection", new[]
            {
                ("Sprinklers", "OST_Sprinklers"),
                ("Fire Protection Equipment", "OST_FireProtection"),
                ("Fire Alarm Devices", "OST_FireAlarmDevices"),
            }),
            ("Electrical", new[]
            {
                ("Electrical Equipment", "OST_ElectricalEquipment"),
                ("Electrical Fixtures", "OST_ElectricalFixtures"),
                ("Lighting Fixtures", "OST_LightingFixtures"),
                ("Lighting Devices", "OST_LightingDevices"),
                ("Cable Trays", "OST_CableTray"),
                ("Cable Tray Fittings", "OST_CableTrayFitting"),
                ("Conduits", "OST_Conduit"),
                ("Conduit Fittings", "OST_ConduitFitting"),
                ("Wires", "OST_Wire"),
                ("Data Devices", "OST_DataDevices"),
                ("Communication Devices", "OST_CommunicationDevices"),
                ("Security Devices", "OST_SecurityDevices"),
                ("Telephone Devices", "OST_TelephoneDevices"),
                ("Nurse Call Devices", "OST_NurseCallDevices"),
                ("Audio Visual Devices", "OST_AudioVisualDevices"),
            }),
            ("Site & Generic", new[]
            {
                ("Generic Models", "OST_GenericModel"),
                ("Mass", "OST_Mass"),
                ("Topography", "OST_Topography"),
                ("Toposolid", "OST_Toposolid"),
                ("Site", "OST_Site"),
                ("Roads", "OST_Roads"),
                ("Hardscape", "OST_Hardscape"),
                ("Parking", "OST_Parking"),
                ("Planting", "OST_Planting"),
                ("Entourage", "OST_Entourage"),
                ("Model Groups", "OST_IOSModelGroups"),
            }),
        };
    }

    internal sealed class ElementBBoxData
    {
        public Element Element { get; set; }
        public ElementId Id { get; set; }
        public long IdNum { get; set; }
        public long CatIdNum { get; set; }
        public XYZ Min { get; set; }
        public XYZ Max { get; set; }
        public double MinX { get; set; }
    }

    internal sealed class DuplicateRemover
    {
        private readonly Document _doc;
        private readonly UIDocument _uidoc;

        public List<ElementId> DetectedDuplicates { get; private set; } = new List<ElementId>();
        public List<(Element Original, Element Duplicate)> DetectedPairs { get; private set; } = new List<(Element, Element)>();
        public Dictionary<string, (BuiltInCategory Bic, long IdValue)> Catalog { get; } = new Dictionary<string, (BuiltInCategory, long)>();
        public List<string> Skipped { get; } = new List<string>();

        public DuplicateRemover(Document doc, UIDocument uidoc)
        {
            _doc = doc;
            _uidoc = uidoc;
            ResolveCatalog();
        }

        private void ResolveCatalog()
        {
            foreach (var (_, items) in OstCatalog.Groups)
            {
                foreach (var (_, ostName) in items)
                {
                    if (Enum.TryParse(ostName, out BuiltInCategory bic))
                        Catalog[ostName] = (bic, (long)bic);
                    else
                        Skipped.Add(ostName);
                }
            }
        }

        private FilteredElementCollector BaseCollector(bool activeViewOnly)
        {
            if (activeViewOnly && _doc.ActiveView != null)
                return new FilteredElementCollector(_doc, _doc.ActiveView.Id).WhereElementIsNotElementType();
            return new FilteredElementCollector(_doc).WhereElementIsNotElementType();
        }

        public Dictionary<long, int> CountByCategory(bool activeViewOnly = false)
        {
            var counts = new Dictionary<long, int>();
            foreach (Element elem in BaseCollector(activeViewOnly))
            {
                Category cat = elem.Category;
                if (cat == null) continue;
                long k = cat.Id.Value;
                counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
            }
            return counts;
        }

        public List<ElementId> DetectDuplicates(List<BuiltInCategory> categories, bool activeViewOnly = false, double tolerance = 0.001)
        {
            DetectedDuplicates = new List<ElementId>();
            DetectedPairs = new List<(Element, Element)>();

            if (categories == null || categories.Count == 0)
                return DetectedDuplicates;

            var collector = BaseCollector(activeViewOnly);
            var filter = new ElementMulticategoryFilter(categories);
            var elements = collector.WherePasses(filter).ToList();
            if (elements.Count == 0)
                return DetectedDuplicates;

            RevitView view = activeViewOnly ? _doc.ActiveView : null;
            var data = new List<ElementBBoxData>(elements.Count);

            foreach (Element elem in elements)
            {
                try
                {
                    BoundingBoxXYZ box = elem.get_BoundingBox(view);
                    if (box == null || box.Min == null || box.Max == null)
                        continue;

                    data.Add(new ElementBBoxData
                    {
                        Element = elem,
                        Id = elem.Id,
                        IdNum = elem.Id.Value,
                        CatIdNum = elem.Category != null ? elem.Category.Id.Value : 0,
                        Min = box.Min,
                        Max = box.Max,
                        MinX = box.Min.X
                    });
                }
                catch { }
            }

            data.Sort((a, b) => a.MinX.CompareTo(b.MinX));

            int total = data.Count;
            var processed = new HashSet<long>();
            var duplicateIds = new List<ElementId>();

            for (int i = 0; i < total; i++)
            {
                var a = data[i];
                if (processed.Contains(a.IdNum))
                    continue;

                for (int j = i + 1; j < total; j++)
                {
                    var b = data[j];

                    if ((b.MinX - a.MinX) > (tolerance + 0.0001))
                        break;
                    if (processed.Contains(b.IdNum))
                        continue;
                    if (a.CatIdNum != b.CatIdNum)
                        continue;

                    if (a.Min.DistanceTo(b.Min) < tolerance && a.Max.DistanceTo(b.Max) < tolerance)
                    {
                        if (a.IdNum > b.IdNum)
                        {
                            duplicateIds.Add(a.Id);
                            processed.Add(a.IdNum);
                            DetectedPairs.Add((b.Element, a.Element));
                            break;
                        }
                        else
                        {
                            duplicateIds.Add(b.Id);
                            processed.Add(b.IdNum);
                            DetectedPairs.Add((a.Element, b.Element));
                        }
                    }
                }
            }

            DetectedDuplicates = duplicateIds;
            return duplicateIds;
        }

        /// <summary>Elements that Revit refused to delete in the last DeleteDuplicates call, with the reason.</summary>
        public List<(ElementId Id, string Reason)> LastSkipped { get; private set; } = new List<(ElementId, string)>();

        /// <summary>
        /// Deletes the detected duplicates. First tries one bulk delete; if Revit rejects it because at least one
        /// element cannot be deleted, falls back to deleting element by element so every deletable duplicate is
        /// removed and only the problematic ones are skipped (they are kept in LastSkipped).
        /// </summary>
        public int DeleteDuplicates(List<ElementId> idsToDelete = null)
        {
            var targets = idsToDelete ?? DetectedDuplicates;
            LastSkipped = new List<(ElementId, string)>();
            if (targets == null || targets.Count == 0)
                return 0;

            // Index the pairs by duplicate id BEFORE deleting; deleted elements can no longer be read.
            var pairByDuplicateId = new Dictionary<long, (Element, Element)>();
            foreach (var pair in DetectedPairs)
                pairByDuplicateId[pair.Item2.Id.Value] = pair;

            int removed = 0;
            using (var t = new Transaction(_doc, "Remove Duplicate Elements"))
            {
                t.Start();
                try
                {
                    // Fast path: everything in a single call.
                    bool bulkOk = false;
                    using (var sub = new SubTransaction(_doc))
                    {
                        sub.Start();
                        try
                        {
                            _doc.Delete(targets);
                            sub.Commit();
                            bulkOk = true;
                            removed = targets.Count;
                        }
                        catch
                        {
                            sub.RollBack();
                        }
                    }

                    // Fallback: one element at a time, skipping the ones that cannot be deleted.
                    if (!bulkOk)
                    {
                        foreach (ElementId id in targets)
                        {
                            // Already removed together with another deleted element (for example a hosted element).
                            if (_doc.GetElement(id) == null)
                            {
                                removed++;
                                continue;
                            }

                            using (var sub = new SubTransaction(_doc))
                            {
                                sub.Start();
                                try
                                {
                                    _doc.Delete(id);
                                    sub.Commit();
                                    removed++;
                                }
                                catch (Exception ex)
                                {
                                    sub.RollBack();
                                    string reason = (ex.Message ?? string.Empty).Split('\n')[0].Trim();
                                    LastSkipped.Add((id, reason));
                                }
                            }
                        }
                    }

                    if (removed == 0)
                        t.RollBack();
                    else
                        t.Commit();
                }
                catch
                {
                    if (t.HasStarted()) t.RollBack();
                    throw;
                }
            }

            // Keep only the elements that could not be deleted as the remaining queue.
            DetectedDuplicates = LastSkipped.Select(s => s.Id).ToList();
            DetectedPairs = new List<(Element, Element)>();
            foreach (var skipped in LastSkipped)
            {
                (Element, Element) pair;
                if (pairByDuplicateId.TryGetValue(skipped.Id.Value, out pair))
                    DetectedPairs.Add(pair);
            }
            return removed;
        }

        public bool SelectInRevit(List<ElementId> ids = null)
        {
            var targets = ids ?? DetectedDuplicates;
            if (targets == null || targets.Count == 0)
                return false;
            try
            {
                _uidoc.Selection.SetElementIds(targets);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    // GroupBox with a thin visible border on a dark background
    internal sealed class DarkGroupBox : GroupBox
    {
        public DrawingColor BorderColor { get; set; } = DrawingColor.FromArgb(78, 86, 104);

        public DarkGroupBox()
        {
            SetStyle(ControlStyles.UserPaint
                   | ControlStyles.AllPaintingInWmPaint
                   | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            string txt = Text ?? "";
            Size sz = string.IsNullOrWhiteSpace(txt)
                ? Size.Empty
                : TextRenderer.MeasureText(g, txt, Font);
            int top = sz.Height / 2;

            using (var pen = new Pen(BorderColor))
                g.DrawRectangle(pen, 0, top, Width - 1, Height - top - 1);

            if (sz.Width > 0)
            {
                using (var br = new SolidBrush(BackColor))
                    g.FillRectangle(br, 8, 0, sz.Width, sz.Height);
                TextRenderer.DrawText(g, txt, Font, new DrawingPoint(8, 0), ForeColor);
            }
        }
    }

    internal sealed class DuplicateRemoverDarkForm : Form
    {
        private const int FormInnerWidth = 585;

        private readonly DuplicateRemover _remover;
        private readonly HashSet<string> _selection = new HashSet<string>();
        private Dictionary<long, int> _counts = new Dictionary<long, int>();
        private bool _expanded = true;
        private bool _busy;

        private DrawingColor _darkBg;
        private DrawingColor _panelBg;
        private DrawingColor _controlBg;
        private DrawingColor _textLight;
        private DrawingColor _textMuted;

        private Button _btnToggle;
        private DarkGroupBox _grpCategories;
        private TreeView _tree;
        private CheckBox _chkOnlyWithElements;
        private DarkGroupBox _grpOptions;
        private CheckBox _chkActiveView;
        private TextBox _txtTolerance;
        private DarkGroupBox _grpResults;
        private Label _lblCount;
        private ListBox _lstDuplicates;
        private Button _btnDelete;
        private Label _lblStatus;

        public DuplicateRemoverDarkForm(DuplicateRemover remover)
        {
            _remover = remover;
            InitializeComponent();
            RefreshCounts();
            Reposition();
        }

        private static void StyleButton(Button b, DrawingColor bg, DrawingColor border, DrawingColor fore, bool bold = true, float size = 9.5f)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = bg;
            b.ForeColor = fore;
            b.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = border;
            b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.15f);
            b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(bg, 0.1f);
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Hand;
        }

        private void InitializeComponent()
        {
            _darkBg = DrawingColor.FromArgb(33, 37, 47);
            _panelBg = DrawingColor.FromArgb(33, 37, 47);
            _controlBg = DrawingColor.FromArgb(27, 30, 39);
            _textLight = DrawingColor.FromArgb(240, 242, 246);
            _textMuted = DrawingColor.FromArgb(150, 156, 170);
            DrawingColor groupBorder = DrawingColor.FromArgb(78, 86, 104);

            // Neutral
            DrawingColor neutralBg = DrawingColor.FromArgb(52, 58, 74);
            DrawingColor neutralBorder = DrawingColor.FromArgb(84, 92, 112);
            // Red
            DrawingColor redBg = DrawingColor.FromArgb(92, 44, 50);
            DrawingColor redBorder = DrawingColor.FromArgb(190, 78, 88);
            DrawingColor redText = DrawingColor.FromArgb(255, 140, 140);
            // Blue
            DrawingColor blueBg = DrawingColor.FromArgb(30, 56, 92);
            DrawingColor blueBorder = DrawingColor.FromArgb(64, 140, 230);
            DrawingColor blueText = DrawingColor.FromArgb(150, 205, 255);

            Text = "Remove Duplicate Elements";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoScaleMode = AutoScaleMode.None;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = _darkBg;
            ForeColor = _textLight;
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(625, 700);

            _btnToggle = new Button
            {
                Size = new Size(FormInnerWidth, 34),
                TextAlign = ContentAlignment.MiddleLeft
            };
            StyleButton(_btnToggle, neutralBg, neutralBorder, _textLight);
            _btnToggle.Click += OnToggleClicked;
            Controls.Add(_btnToggle);

            _grpCategories = new DarkGroupBox
            {
                Text = "Categories",
                Size = new Size(FormInnerWidth, 272),
                BackColor = _panelBg,
                ForeColor = _textLight,
                BorderColor = groupBorder
            };

            _tree = new TreeView
            {
                Location = new DrawingPoint(10, 24),
                Size = new Size(FormInnerWidth - 20, 200),
                CheckBoxes = true,
                BackColor = _controlBg,
                ForeColor = _textLight,
                BorderStyle = BorderStyle.FixedSingle,
                ShowLines = false,
                HideSelection = false
            };
            _tree.AfterCheck += OnAfterCheck;
            _grpCategories.Controls.Add(_tree);

            var btnSelectAll = SmallButton("Select all", new DrawingPoint(10, 232), 110, neutralBg, neutralBorder);
            btnSelectAll.Click += OnSelectAll;
            _grpCategories.Controls.Add(btnSelectAll);

            var btnClear = SmallButton("Clear", new DrawingPoint(128, 232), 90, redBg, redBorder, redText);
            btnClear.Click += OnClearSelection;
            _grpCategories.Controls.Add(btnClear);

            _chkOnlyWithElements = new CheckBox
            {
                Text = "Only categories with elements",
                Location = new DrawingPoint(240, 235),
                Size = new Size(250, 24),
                Checked = true,
                ForeColor = _textLight,
                BackColor = _panelBg
            };
            _chkOnlyWithElements.CheckedChanged += OnCountFilterChanged;
            _grpCategories.Controls.Add(_chkOnlyWithElements);

            Controls.Add(_grpCategories);

            _grpOptions = new DarkGroupBox
            {
                Text = "Options",
                Size = new Size(FormInnerWidth, 62),
                BackColor = _panelBg,
                ForeColor = _textLight,
                BorderColor = groupBorder
            };

            _chkActiveView = new CheckBox
            {
                Text = "Analyze Active View only",
                Location = new DrawingPoint(14, 26),
                Size = new Size(250, 24),
                ForeColor = _textLight,
                BackColor = _panelBg
            };
            _chkActiveView.CheckedChanged += OnScopeChanged;
            _grpOptions.Controls.Add(_chkActiveView);

            var lblTolerance = new Label
            {
                Text = "Tolerance (ft):",
                Location = new DrawingPoint(335, 29),
                Size = new Size(100, 20),
                ForeColor = _textMuted,
                BackColor = _panelBg
            };
            _grpOptions.Controls.Add(lblTolerance);

            _txtTolerance = new TextBox
            {
                Text = "0.001",
                Location = new DrawingPoint(440, 25),
                Size = new Size(130, 26),
                BackColor = _controlBg,
                ForeColor = _textLight,
                BorderStyle = BorderStyle.FixedSingle
            };
            _grpOptions.Controls.Add(_txtTolerance);

            Controls.Add(_grpOptions);

            _grpResults = new DarkGroupBox
            {
                Text = "Duplicate Elements Detected",
                Size = new Size(FormInnerWidth, 282),
                ForeColor = _textLight,
                BackColor = _panelBg,
                BorderColor = groupBorder
            };

            _lblCount = new Label
            {
                Text = "Select categories and click 'Detect Duplicates'.",
                Location = new DrawingPoint(12, 24),
                Size = new Size(555, 22),
                ForeColor = _textMuted,
                BackColor = _panelBg
            };
            _grpResults.Controls.Add(_lblCount);

            _lstDuplicates = new ListBox
            {
                Location = new DrawingPoint(12, 50),
                Size = new Size(561, 170),
                BackColor = _controlBg,
                ForeColor = _textLight,
                BorderStyle = BorderStyle.FixedSingle,
                SelectionMode = SelectionMode.MultiExtended
            };
            _grpResults.Controls.Add(_lstDuplicates);

            var btnDetect = new Button
            {
                Text = "Detect Duplicates",
                Location = new DrawingPoint(12, 232),
                Size = new Size(272, 38)
            };
            StyleButton(btnDetect, blueBg, blueBorder, blueText);
            btnDetect.Click += OnDetectClicked;
            _grpResults.Controls.Add(btnDetect);

            var btnHighlight = new Button
            {
                Text = "Highlight in Revit",
                Location = new DrawingPoint(301, 232),
                Size = new Size(272, 38)
            };
            StyleButton(btnHighlight, neutralBg, neutralBorder, _textLight);
            btnHighlight.Click += OnHighlightClicked;
            _grpResults.Controls.Add(btnHighlight);

            Controls.Add(_grpResults);

            _btnDelete = new Button
            {
                Text = "DELETE DUPLICATE ELEMENTS",
                Size = new Size(FormInnerWidth, 46)
            };
            StyleButton(_btnDelete, redBg, redBorder, redText, true, 11f);
            _btnDelete.Click += OnDeleteClicked;
            Controls.Add(_btnDelete);

            _lblStatus = new Label
            {
                Text = "Ready.",
                Size = new Size(FormInnerWidth, 36),
                ForeColor = _textMuted,
                BackColor = _darkBg
            };
            Controls.Add(_lblStatus);
        }

        private Button SmallButton(string text, DrawingPoint pos, int width, DrawingColor bg, DrawingColor border, DrawingColor? fore = null)
        {
            var b = new Button
            {
                Text = text,
                Location = pos,
                Size = new Size(width, 28)
            };
            StyleButton(b, bg, border, fore ?? _textLight, true, 9f);
            return b;
        }

        private void Reposition()
        {
            int x = 20;
            int y = 15;
            _btnToggle.Location = new DrawingPoint(x, y);
            y += _btnToggle.Height + 4;

            _grpCategories.Visible = _expanded;
            if (_expanded)
            {
                _grpCategories.Location = new DrawingPoint(x, y);
                y += _grpCategories.Height + 8;
            }

            _grpOptions.Location = new DrawingPoint(x, y);
            y += _grpOptions.Height + 10;

            _grpResults.Location = new DrawingPoint(x, y);
            y += _grpResults.Height + 10;

            _btnDelete.Location = new DrawingPoint(x, y);
            y += _btnDelete.Height + 8;

            _lblStatus.Location = new DrawingPoint(x, y);
            y += _lblStatus.Height + 12;

            ClientSize = new Size(625, y);
            UpdateToggleText();
        }

        private void UpdateToggleText()
        {
            string arrow = _expanded ? "▼" : "▶";
            int n = _selection.Count;
            string detail = n == 0 ? "none selected" : $"{n} selected";
            _btnToggle.Text = $"  {arrow}  Categories to analyze  —  {detail}";
        }

        private void RefreshCounts()
        {
            _lblStatus.Text = "Reading model categories...";
            Application.DoEvents();
            _counts = _remover.CountByCategory(_chkActiveView.Checked);
            PopulateTree();
            string msg = "Ready.";
            if (_remover.Skipped.Count > 0)
                msg = $"Ready. ({_remover.Skipped.Count} OST not available in this Revit version were skipped.)";
            _lblStatus.Text = msg;
        }

        private void PopulateTree()
        {
            bool onlyWithElements = _chkOnlyWithElements.Checked;
            _busy = true;
            try
            {
                _tree.BeginUpdate();
                _tree.Nodes.Clear();
                foreach (var (group, items) in OstCatalog.Groups)
                {
                    var groupNode = new TreeNode(group);
                    foreach (var (name, ost) in items)
                    {
                        if (!_remover.Catalog.TryGetValue(ost, out var info))
                            continue;
                        int quantity = _counts.TryGetValue(info.IdValue, out int c) ? c : 0;
                        if (onlyWithElements && quantity == 0 && !_selection.Contains(ost))
                            continue;
                        string label = quantity > 0 ? $"{name}  ({quantity})" : name;
                        var node = new TreeNode(label)
                        {
                            Tag = ost,
                            Checked = _selection.Contains(ost)
                        };
                        groupNode.Nodes.Add(node);
                    }
                    if (groupNode.Nodes.Count > 0)
                    {
                        _tree.Nodes.Add(groupNode);
                        groupNode.Expand();
                    }
                }
                if (_tree.Nodes.Count > 0)
                    _tree.Nodes[0].EnsureVisible();
                _tree.EndUpdate();
            }
            finally
            {
                _busy = false;
            }
            UpdateToggleText();
        }

        private void UpdateSelection(TreeNode node)
        {
            if (node.Tag is string ost)
            {
                if (node.Checked)
                    _selection.Add(ost);
                else
                    _selection.Remove(ost);
            }
        }

        private void OnAfterCheck(object sender, TreeViewEventArgs e)
        {
            if (_busy) return;
            TreeNode node = e.Node;
            _busy = true;
            try
            {
                if (node.Tag == null)
                {
                    foreach (TreeNode child in node.Nodes)
                    {
                        child.Checked = node.Checked;
                        UpdateSelection(child);
                    }
                }
                else
                {
                    UpdateSelection(node);
                }
            }
            finally
            {
                _busy = false;
            }
            UpdateToggleText();
        }

        private void CheckAll(bool value)
        {
            _busy = true;
            try
            {
                foreach (TreeNode group in _tree.Nodes)
                {
                    group.Checked = value;
                    foreach (TreeNode child in group.Nodes)
                    {
                        child.Checked = value;
                        UpdateSelection(child);
                    }
                }
            }
            finally
            {
                _busy = false;
            }
            UpdateToggleText();
        }

        private void OnSelectAll(object sender, EventArgs e) => CheckAll(true);

        private void OnClearSelection(object sender, EventArgs e)
        {
            CheckAll(false);
            _selection.Clear();
            UpdateToggleText();
        }

        private void OnToggleClicked(object sender, EventArgs e)
        {
            _expanded = !_expanded;
            Reposition();
        }

        private void OnCountFilterChanged(object sender, EventArgs e) => PopulateTree();

        private void OnScopeChanged(object sender, EventArgs e) => RefreshCounts();

        private void OnDetectClicked(object sender, EventArgs e)
        {
            if (_selection.Count == 0)
            {
                MessageBox.Show(
                    "Select at least one category in the list first.",
                    "No category selected", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (!_expanded)
                {
                    _expanded = true;
                    Reposition();
                }
                return;
            }

            var categories = _selection
                .Where(o => _remover.Catalog.ContainsKey(o))
                .Select(o => _remover.Catalog[o].Bic)
                .ToList();

            if (!double.TryParse(_txtTolerance.Text.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out double tol))
            {
                tol = 0.001;
                _txtTolerance.Text = "0.001";
            }

            _lblStatus.Text = "Analyzing elements...";
            Application.DoEvents();

            var dups = _remover.DetectDuplicates(
                categories: categories,
                activeViewOnly: _chkActiveView.Checked,
                tolerance: tol);

            _lstDuplicates.Items.Clear();

            if (dups.Count > 0)
            {
                _lblCount.Text = $"{dups.Count} duplicate elements found:";
                foreach (var (orig, dup) in _remover.DetectedPairs)
                {
                    string catName = dup.Category != null ? dup.Category.Name : "Element";
                    _lstDuplicates.Items.Add($"[{catName}] ID: {dup.Id.Value}  (duplicate of ID: {orig.Id.Value})");
                }
                _lblStatus.Text = $"Detection complete: {dups.Count} duplicates found.";
            }
            else
            {
                _lblCount.Text = "No duplicates found with the current criteria.";
                _lblStatus.Text = "Clean model: 0 duplicates found.";
            }
        }

        private void OnHighlightClicked(object sender, EventArgs e)
        {
            if (_remover.DetectedDuplicates.Count == 0)
            {
                MessageBox.Show("Run the duplicate detection first.", "Nothing to highlight",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (_remover.SelectInRevit())
                _lblStatus.Text = $"{_remover.DetectedDuplicates.Count} elements selected in Revit.";
            else
                _lblStatus.Text = "Could not select the elements.";
        }

        private void OnDeleteClicked(object sender, EventArgs e)
        {
            if (_remover.DetectedDuplicates.Count == 0)
            {
                MessageBox.Show("There are no pending duplicates to delete.\nRun 'Detect Duplicates' first.",
                    "Attention", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            int total = _remover.DetectedDuplicates.Count;
            var confirm = MessageBox.Show(
                $"Delete the {total} duplicate elements detected?\n\nThis can be undone in Revit (Ctrl+Z).",
                "Confirm Deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (confirm != DialogResult.Yes)
                return;

            try
            {
                int deleted = _remover.DeleteDuplicates();
                var skipped = _remover.LastSkipped;

                _lstDuplicates.Items.Clear();
                string summary = $"{deleted} duplicate elements were deleted from the model.";

                if (skipped.Count == 0)
                {
                    _lblCount.Text = "No duplicates in queue.";
                    _lblStatus.Text = $"Done! {deleted} duplicate elements deleted.";
                }
                else
                {
                    foreach (var (orig, dup) in _remover.DetectedPairs)
                    {
                        // The original may have been deleted together with another element; never read invalid elements.
                        if (!dup.IsValidObject)
                            continue;
                        string catName = dup.Category != null ? dup.Category.Name : "Element";
                        string origText = orig.IsValidObject ? orig.Id.Value.ToString() : "removed";
                        _lstDuplicates.Items.Add($"[{catName}] ID: {dup.Id.Value}  (duplicate of ID: {origText})");
                    }
                    _lblCount.Text = $"{skipped.Count} duplicate elements could not be deleted:";
                    _lblStatus.Text = $"{deleted} deleted, {skipped.Count} skipped.";

                    summary += $"\n\n{skipped.Count} element(s) could not be deleted by Revit and were skipped:\n"
                        + string.Join("\n", skipped.Take(10).Select(s => $"ID {s.Id.Value}: {s.Reason}"))
                        + (skipped.Count > 10 ? $"\n... and {skipped.Count - 10} more" : string.Empty);
                }

                MessageBox.Show(summary, "Finished", MessageBoxButtons.OK,
                    skipped.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                RefreshCounts();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error deleting elements: " + ex.Message, "Transaction Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
