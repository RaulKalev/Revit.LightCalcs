using System;
using System.Collections.Generic;
using LightCalcs.Compute;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report
{
    /// <summary>
    /// A report as a list of blocks: what to show, in order. It has no fonts, sizes or page positions; a painter lays it
    /// out on pages (<c>SkiaReportPainter</c>). Built by <see cref="ReportBuilder"/>, which the harness and tests cover.
    /// </summary>
    public class ReportDocument
    {
        public string Title { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Author { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.Now;
        public ReportPageFormat PageFormat { get; set; } = ReportPageFormat.A4;

        /// <summary>Page header, left (project name and number).</summary>
        public string HeaderLeft { get; set; } = "";

        /// <summary>PNG or JPEG drawn at the top right of every page but the cover; empty = none.</summary>
        public string HeaderLogoPath { get; set; } = "";

        /// <summary>
        /// A notice printed on its own line under the header of every page, never shortened (the synthetic-test-data
        /// notice); empty for none.
        /// </summary>
        public string HeaderNotice { get; set; } = "";

        /// <summary>Page footer, left (report title, revision and date).</summary>
        public string FooterLeft { get; set; } = "";

        /// <summary>Footer page number pattern with {0} = page and {1} = page count.</summary>
        public string PageNumberFormat { get; set; } = "Page {0} of {1}";

        /// <summary>Title of the contents block.</summary>
        public string ContentsTitle { get; set; } = "Contents";

        public List<ReportBlock> Blocks { get; set; } = new List<ReportBlock>();
    }

    public abstract class ReportBlock
    {
    }

    /// <summary>The cover: title, project fields, logo and the areas in the report. Always a page of its own.</summary>
    public class CoverBlock : ReportBlock
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string LogoPath { get; set; } = "";

        /// <summary>A large picture above the title; empty = none.</summary>
        public string ImagePath { get; set; } = "";
        public List<KeyValuePair<string, string>> Fields { get; set; } = new List<KeyValuePair<string, string>>();
        public string ListTitle { get; set; } = "";
        public List<string> ListItems { get; set; } = new List<string>();
        public string Note { get; set; } = "";
    }

    /// <summary>Contents: every heading down to <see cref="Levels"/> with its page (filled in by the painter's layout).</summary>
    public class ContentsBlock : ReportBlock
    {
        public int Levels { get; set; } = 2;
    }

    public class PageBreakBlock : ReportBlock
    {
    }

    public class HeadingBlock : ReportBlock
    {
        /// <summary>1 = section (starts a page, named in the page header), 2 = subsection, 3 = minor heading.</summary>
        public int Level { get; set; } = 1;
        public string Text { get; set; } = "";
        public bool PageBreakBefore { get; set; }

        /// <summary>With <see cref="PageBreakBefore"/>: stays on the page before when all of its section still fits there.</summary>
        public bool StaysIfItFits { get; set; }

        /// <summary>With <see cref="PageBreakBefore"/>: starts on the page before when that is filled to at most this share (0..1)
        /// and goes on over the page; 0 = never.</summary>
        public float FollowsBelow { get; set; }

        /// <summary>Where the section belongs ("Storey 1 · Room 101"), printed small above the heading; empty = nothing.</summary>
        public string Overline { get; set; } = "";

        /// <summary>What the header of the pages from here on says; empty = the last level 1 heading.</summary>
        public string PageSection { get; set; } = "";

        /// <summary>Unique id for contents links; set by the builder.</summary>
        public string Anchor { get; set; } = "";
    }

    public enum ParagraphStyle
    {
        Body,
        Note,
        Caption,
        Warning
    }

    public class ParagraphBlock : ReportBlock
    {
        public string Text { get; set; } = "";
        public ParagraphStyle Style { get; set; } = ParagraphStyle.Body;
    }

    /// <summary>Label/value pairs in one or two columns of pairs.</summary>
    public class KeyValueBlock : ReportBlock
    {
        public List<KeyValuePair<string, string>> Items { get; set; } = new List<KeyValuePair<string, string>>();
        public int Columns { get; set; } = 2;
    }

    public enum CellAlign
    {
        Left,
        Right,
        Center
    }

    public enum CellStatus
    {
        None,
        Pass,
        Fail,
        Muted
    }

    public class TableColumn
    {
        public string Header { get; set; } = "";
        public CellAlign Align { get; set; } = CellAlign.Left;

        /// <summary>Relative width; columns share the table width by weight.</summary>
        public float Weight { get; set; } = 1f;

        public TableColumn() { }

        public TableColumn(string header, float weight, CellAlign align = CellAlign.Left)
        {
            Header = header; Weight = weight; Align = align;
        }
    }

    public class TableRow
    {
        public string[] Cells { get; set; } = new string[0];

        /// <summary>Per-cell status colour (null = none).</summary>
        public CellStatus[] Status { get; set; }

        /// <summary>A group row (e.g. the area name in a multi-area table): bold on a shaded band.</summary>
        public bool IsGroup { get; set; }

        public bool Bold { get; set; }

        public TableRow() { }

        public TableRow(params string[] cells) { Cells = cells; }
    }

    public class TableBlock : ReportBlock
    {
        public string Caption { get; set; } = "";
        public List<TableColumn> Columns { get; set; } = new List<TableColumn>();
        public List<TableRow> Rows { get; set; } = new List<TableRow>();

        /// <summary>Text size relative to body text (wide tables use smaller text).</summary>
        public float TextScale { get; set; } = 1f;

        public TableRow AddRow(params string[] cells)
        {
            var r = new TableRow(cells);
            Rows.Add(r);
            return r;
        }
    }

    /// <summary>A horizontal bar split into coloured shares with a legend (e.g. a category distribution).</summary>
    public class DistributionBlock : ReportBlock
    {
        public string Caption { get; set; } = "";
        public List<DistributionSegment> Segments { get; set; } = new List<DistributionSegment>();
    }

    public class DistributionSegment
    {
        public string Label { get; set; } = "";
        public double Fraction { get; set; }
        public Rgba Color { get; set; }
    }

    /// <summary>A picture from a file, scaled to fit; left out when the file cannot be read.</summary>
    public class ImageBlock : ReportBlock
    {
        public string Path { get; set; } = "";
        public string Caption { get; set; } = "";
        public float MaxHeightFraction { get; set; } = 0.42f;
    }

    /// <summary>A luminaire type: its picture, its polar curve and its data side by side.</summary>
    public class LuminaireBlock : ReportBlock
    {
        public string Title { get; set; } = "";
        public string ImagePath { get; set; } = "";
        public List<KeyValuePair<string, string>> Items { get; set; } = new List<KeyValuePair<string, string>>();
        public PolarFigure Polar { get; set; }
        /// <summary>The whole-page data sheet draws the curve larger.</summary>
        public bool IsLarge { get; set; }
    }

    /// <summary>A luminous intensity curve in polar form: γ = 0 straight down, the C-planes on both sides.</summary>
    public class PolarFigure
    {
        public string Unit { get; set; } = "";
        /// <summary>The value of the outermost ring and how many rings there are.</summary>
        public double RingStep { get; set; }
        public int Rings { get; set; }
        public List<PolarCurve> Curves { get; set; } = new List<PolarCurve>();
    }

    public class PolarCurve
    {
        public string Label { get; set; } = "";
        public bool Dashed { get; set; }
        /// <summary>Angle from straight down in degrees (negative = the left side) and the value.</summary>
        public List<(double AngleDeg, double Value)> Points { get; set; } = new List<(double AngleDeg, double Value)>();
    }

    public class FigureBlock : ReportBlock
    {
        public PlanFigure Figure { get; set; }
        public string Caption { get; set; } = "";

        /// <summary>
        /// Caption used instead when the painter has to thin out grid values to keep them legible; {0} = the step
        /// (every n-th point in each direction). Empty = keep <see cref="Caption"/>.
        /// </summary>
        public string CaptionWhenThinned { get; set; } = "";

        /// <summary>Largest height as a share of the page's content height.</summary>
        public float MaxHeightFraction { get; set; } = 0.62f;

        /// <summary>Facts printed to the right of a narrow plan, and under a wide one; null = none.</summary>
        public KeyValueBlock Beside { get; set; }
    }

    /// <summary>A picture of rooms in three dimensions, drawn from the calculation when the page is painted.</summary>
    public class SceneBlock : ReportBlock
    {
        public SurfaceScene Scene { get; set; }
        public SceneCamera Camera { get; set; }
        public SceneStyle Style { get; set; }

        /// <summary>Width of the picture divided by its height.</summary>
        public double Aspect { get; set; } = 1.6;
        public float MaxHeightFraction { get; set; } = 0.36f;
        public string Caption { get; set; } = "";
        public string LegendTitle { get; set; } = "";
        public List<LegendEntry> Legend { get; set; } = new List<LegendEntry>();
    }

    /// <summary>
    /// A plan drawing: heatmap, walls, rooms, luminaires, contour lines or grid values and a legend, in world metres.
    /// Everything here is decided by <see cref="PlanFigureBuilder"/>; the painter only scales and draws it.
    /// </summary>
    public class PlanFigure
    {
        public ResultQuantity Mode { get; set; }

        /// <summary>Legend header ("E lx", ...).</summary>
        public string LegendTitle { get; set; } = "";

        /// <summary>World rectangle to show (metres); the painter keeps its aspect and puts +Y up.</summary>
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }

        /// <summary>The result as drawn: colours in steps and isolines, one surface per room.</summary>
        public PlanPicture Picture { get; set; }

        /// <summary>Whether the colours are drawn; without them only the isolines and the plan are.</summary>
        public bool ShowColours { get; set; } = true;

        /// <summary>Distance of the calculation points (metres), for thinning out a value chart.</summary>
        public double Spacing { get; set; } = 1;


        public List<FigureWall> Walls { get; set; } = new List<FigureWall>();
        public List<FigureRoom> Rooms { get; set; } = new List<FigureRoom>();
        public List<FigureLuminaire> Luminaires { get; set; } = new List<FigureLuminaire>();
        public List<FigureZone> Zones { get; set; } = new List<FigureZone>();

        /// <summary>The working plane's outline, drawn dashed; empty = not drawn.</summary>
        public List<List<Vec2>> WorkingPlane { get; set; } = new List<List<Vec2>>();

        /// <summary>Origin of the room coordinates, drawn with its X and Y axes; null = none.</summary>
        public Vec2? Origin { get; set; }

        /// <summary>Boxed index marks of the calculation objects.</summary>
        public List<FigureTag> Tags { get; set; } = new List<FigureTag>();
        public List<FigureIsoline> Isolines { get; set; } = new List<FigureIsoline>();
        public List<FigureValue> Values { get; set; } = new List<FigureValue>();

        /// <summary>Legend swatches, highest value first.</summary>
        public List<LegendEntry> Legend { get; set; } = new List<LegendEntry>();

        public double WidthM => MaxX - MinX;
        public double HeightM => MaxY - MinY;
    }

    public class FigureWall
    {
        public Vec2 A { get; set; }
        public Vec2 B { get; set; }
        public bool IsObstacle { get; set; }

        /// <summary>Openings ("Open (No Wall)") are drawn dashed.</summary>
        public bool IsOpening { get; set; }
    }

    public class FigureRoom
    {
        public List<List<Vec2>> Rings { get; set; } = new List<List<Vec2>>();
        public string Label { get; set; } = "";
        public Vec2 LabelAt { get; set; }

        /// <summary>The room a room figure is about (drawn stronger; other rooms are context).</summary>
        public bool Highlight { get; set; }
    }

    /// <summary>An escape route or open area with its EN 1838 verdict.</summary>
    public class FigureZone
    {
        /// <summary>Outlines of the evaluated part.</summary>
        public List<List<Vec2>> Evaluated { get; set; } = new List<List<Vec2>>();

        /// <summary>Centre line of an escape route; empty for areas.</summary>
        public List<Vec2> CentreLine { get; set; } = new List<Vec2>();
        public string Name { get; set; } = "";
        public RoomOutcome Outcome { get; set; } = RoomOutcome.NotAssessed;

        /// <summary>Where the lowest value is, and the value; null and empty without values. A place or equipment always has its position.</summary>
        public Vec2? MinAt { get; set; }
        public string MinText { get; set; } = "";

        /// <summary>The label beside the marker: the name, with the value when there is one.</summary>
        public string Label => string.IsNullOrEmpty(MinText) ? Name : Name + ": " + MinText;

        /// <summary>Points of a judged route that are dark when their strongest luminaire fails.</summary>
        public List<Vec2> Dark { get; set; } = new List<Vec2>();

        /// <summary>Luminaires over their intensity limit.</summary>
        public List<Vec2> Glaring { get; set; } = new List<Vec2>();
    }

    public class FigureLuminaire
    {
        public Vec2 Position { get; set; }

        /// <summary>Unit horizontal aim for wall-mounted luminaires; null for ceiling luminaires (aim down).</summary>
        public Vec2? Aim { get; set; }

        public string Label { get; set; } = "";

        /// <summary>The luminaire's luminous opening in plan, to scale; empty when its size is not known.</summary>
        public List<Vec2> Outline { get; set; } = new List<Vec2>();
    }

    public class FigureTag
    {
        public Vec2 Position { get; set; }
        public string Text { get; set; } = "";
    }

    public class FigureIsoline
    {
        public double Level { get; set; }
        public string Label { get; set; } = "";
        public List<List<Vec2>> Lines { get; set; } = new List<List<Vec2>>();

        /// <summary>In false colours the line runs on a colour too dark for a black one.</summary>
        public bool IsOnDark { get; set; }
    }

    public class FigureValue
    {
        public Vec2 Position { get; set; }
        public string Text { get; set; } = "";

        /// <summary>Grid cell of the value, so the painter can thin out values that would overlap.</summary>
        public int Col { get; set; }
        public int Row { get; set; }

        /// <summary>The room's lowest / highest value: always drawn, and marked.</summary>
        public bool IsMin { get; set; }
        public bool IsMax { get; set; }
    }

    public class LegendEntry
    {
        public Rgba Color { get; set; }
        public string Label { get; set; } = "";
    }
}
