using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SkiaSharp;
using LightCalcs.Domain;
using LightCalcs.Visualization;

namespace LightCalcs.Report.Pdf
{
    /// <summary>
    /// Lays a <see cref="ReportDocument"/> out on portrait pages and paints them on any <see cref="SKCanvas"/>: a PDF page
    /// (<see cref="PdfReportWriter"/>) or a bitmap (the report dialog's preview, the harness PNGs). Units are PDF points.
    /// </summary>
    public sealed class SkiaReportPainter : IDisposable
    {
        // ------------------------------------------------------------------ style

        const float Margin = 48f, HeaderY = 30f, ContentTop = 62f, ContentBottomGap = 58f;
        const float BodySize = 9.5f, NoteSize = 8.5f, CaptionSize = 7.8f;

        static readonly SKColor Ink = new SKColor(0x1F, 0x23, 0x28);
        static readonly SKColor Muted = new SKColor(0x5F, 0x66, 0x6D);
        static readonly SKColor Faint = new SKColor(0x8A, 0x91, 0x99);
        static readonly SKColor Rule = new SKColor(0xD5, 0xD9, 0xDE);
        static readonly SKColor RuleStrong = new SKColor(0x9A, 0xA1, 0xA9);
        static readonly SKColor Accent = new SKColor(0x0F, 0x6C, 0xBD);
        static readonly SKColor HeaderFill = new SKColor(0xEE, 0xF1, 0xF5);
        static readonly SKColor GroupFill = new SKColor(0xE2, 0xE7, 0xED);
        static readonly SKColor PassInk = new SKColor(0x10, 0x7C, 0x10);
        static readonly SKColor PassFill = new SKColor(0xE6, 0xF4, 0xE6);
        static readonly SKColor FailInk = new SKColor(0xC4, 0x2B, 0x1C);
        static readonly SKColor FailFill = new SKColor(0xFB, 0xE9, 0xE7);
        static readonly SKColor WarnFill = new SKColor(0xFF, 0xF4, 0xCE);
        static readonly SKColor WarnInk = new SKColor(0x6B, 0x4E, 0x00);
        static readonly SKColor WallInk = new SKColor(0x2B, 0x2F, 0x33);

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly ReportDocument _doc;
        readonly SKTypeface _regular, _bold;
        readonly float _pageW, _pageH;
        readonly List<Page> _pages = new List<Page>();
        readonly Dictionary<string, int> _anchorPages = new Dictionary<string, int>();
        readonly List<HeadingBlock> _contentsEntries = new List<HeadingBlock>();
        readonly Dictionary<string, SKImage> _pictures = new Dictionary<string, SKImage>();
        readonly Dictionary<SceneBlock, SKImage> _scenes = new Dictionary<SceneBlock, SKImage>();
        bool _laidOut;

        // Flow state while laying out
        Page _page;
        float _y;
        string _section = "";

        class Page
        {
            public readonly List<Action<SKCanvas>> Ops = new List<Action<SKCanvas>>();
            public string Section = "";
            public bool Plain;       // cover: no header or footer
            public bool Closed;      // contents: nothing follows on it
            public float Bottom;     // where its content ends
            public bool Empty = true;
        }

        public SkiaReportPainter(ReportDocument doc)
        {
            _doc = doc;
            (_pageW, _pageH) = ReportOptions.PageSizePt(doc.PageFormat);
            _regular = ResolveTypeface(SKFontStyle.Normal);
            _bold = ResolveTypeface(SKFontStyle.Bold);
        }

        public float PageWidth => _pageW;
        public float PageHeight => _pageH;

        public int PageCount
        {
            get { EnsureLayout(); return _pages.Count; }
        }

        /// <summary>Page index (0-based) of each heading anchor, after layout.</summary>
        public IReadOnlyDictionary<string, int> AnchorPages
        {
            get { EnsureLayout(); return _anchorPages; }
        }

        /// <summary>How far down page <paramref name="index"/> is filled, 0..1; the cover counts as full.</summary>
        public float FilledShare(int index)
        {
            EnsureLayout();
            return _pages[index].Plain ? 1 : Math.Min(1, (_pages[index].Bottom - ContentTop) / ContentH);
        }

        float ContentW => _pageW - 2 * Margin;
        float ContentBottom => _pageH - ContentBottomGap;
        float ContentH => ContentBottom - ContentTop;

        /// <summary>The first installed family of a list that reads well in a report (Segoe UI on Windows).</summary>
        internal static SKTypeface ResolveTypeface(SKFontStyle style)
        {
            foreach (string family in new[] { "Segoe UI", "Inter", "DejaVu Sans", "Arial", "Liberation Sans", "Helvetica" })
            {
                SKTypeface tf = SKTypeface.FromFamilyName(family, style);
                if (tf != null && string.Equals(tf.FamilyName, family, StringComparison.OrdinalIgnoreCase)) return tf;
                tf?.Dispose();
            }
            return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
        }

        public void Dispose()
        {
            _regular?.Dispose();
            _bold?.Dispose();
            lock (_pictures)
            {
                foreach (SKImage b in _pictures.Values.Concat(_scenes.Values)) b?.Dispose();
                _pictures.Clear();
            }
        }

        // ------------------------------------------------------------------ painting

        /// <summary>Paints page <paramref name="index"/> (0-based) in points; scale the canvas for other resolutions.</summary>
        public void PaintPage(SKCanvas canvas, int index)
        {
            EnsureLayout();
            Page page = _pages[index];
            canvas.Save();
            using (var white = new SKPaint { Color = SKColors.White })
                canvas.DrawRect(0, 0, _pageW, _pageH, white);
            foreach (Action<SKCanvas> op in page.Ops) op(canvas);
            if (!page.Plain) PaintHeaderFooter(canvas, page, index);
            canvas.Restore();
        }

        void PaintHeaderFooter(SKCanvas c, Page page, int index)
        {
            float logoW = DrawPicture(c, _doc.HeaderLogoPath, SKRect.Create(_pageW - Margin - 84, HeaderY - 18, 84, 20), 1f);
            if (logoW > 0) logoW += 10;
            using (SKPaint p = Text(_regular, 7.6f, Muted))
            {
                c.DrawText(Fit(_doc.HeaderLeft, p, ContentW * 0.55f), Margin, HeaderY, p);
                string right = Fit(page.Section, p, ContentW * 0.42f - logoW);
                c.DrawText(right, _pageW - Margin - logoW - p.MeasureText(right), HeaderY, p);
                float fy = _pageH - 30f;
                c.DrawText(Fit(_doc.FooterLeft, p, ContentW * 0.7f), Margin, fy, p);
                string num = string.Format(Inv, _doc.PageNumberFormat, index + 1, _pages.Count);
                c.DrawText(num, _pageW - Margin - p.MeasureText(num), fy, p);
            }
            // The notice (synthetic test data) gets its own line under the rule and is never shortened: it is drawn
            // smaller rather than cut when it is wider than the page
            if (!string.IsNullOrEmpty(_doc.HeaderNotice))
                using (SKPaint n = Text(_bold, 7.6f, WarnInk))
                {
                    float w = n.MeasureText(_doc.HeaderNotice);
                    if (w > ContentW) n.TextSize *= ContentW / w;
                    c.DrawText(_doc.HeaderNotice, Margin, HeaderY + 19, n);
                }
            using (var rule = new SKPaint { Color = Rule, StrokeWidth = 0.6f, IsAntialias = true })
            {
                c.DrawLine(Margin, HeaderY + 6, _pageW - Margin, HeaderY + 6, rule);
                c.DrawLine(Margin, _pageH - 42f, _pageW - Margin, _pageH - 42f, rule);
            }
        }

        /// <summary>
        /// Draws a picture file inside <paramref name="box"/>, keeping its shape; <paramref name="alignX"/> 0 = left, 0.5 = centred, 1 = right.
        /// Returns the width drawn, 0 when the file cannot be read.
        /// </summary>
        float DrawPicture(SKCanvas c, string path, SKRect box, float alignX)
        {
            SKImage bmp = Picture(path);
            if (bmp == null) return 0;
            float s = Math.Min(box.Width / bmp.Width, box.Height / bmp.Height), w = bmp.Width * s, h = bmp.Height * s;
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true })
                c.DrawImage(bmp, SKRect.Create(box.Left + (box.Width - w) * alignX, box.Top + (box.Height - h) / 2, w, h), paint);
            return w;
        }

        /// <summary>A picture file, read once; null when it is missing or cannot be read. Large photos are scaled down, so the PDF stays small.</summary>
        SKImage Picture(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            lock (_pictures)
            {
                if (_pictures.TryGetValue(path, out SKImage known)) return known;
                SKImage image = null;
                try { if (File.Exists(path)) image = ReadPicture(path); }
                catch { }        // an unreadable picture is left out
                _pictures[path] = image;
                return image;
            }
        }

        static SKImage ReadPicture(string path)
        {
            const int most = 1800;
            using (SKBitmap bmp = SKBitmap.Decode(path))
            {
                if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0) return null;
                float k = Math.Min(1f, (float)most / Math.Max(bmp.Width, bmp.Height));
                using (SKBitmap small = k < 1 ? bmp.Resize(new SKImageInfo(Math.Max(1, (int)(bmp.Width * k)), Math.Max(1, (int)(bmp.Height * k))), SKFilterQuality.High) : null)
                {
                    SKBitmap use = small ?? bmp;
                    // Photos go into the PDF as JPEG; pictures with transparent parts keep them
                    if (use.AlphaType != SKAlphaType.Opaque) return SKImage.FromBitmap(use);
                    using (SKImage plain = SKImage.FromBitmap(use))
                    using (SKData jpeg = plain.Encode(SKEncodedImageFormat.Jpeg, 88))
                        return SKImage.FromEncodedData(jpeg);
                }
            }
        }

        // ------------------------------------------------------------------ layout

        void EnsureLayout()
        {
            if (_laidOut) return;
            _laidOut = true;
            // The parts of a section are listed only when that takes no second page
            int levels = _doc.Blocks.OfType<ContentsBlock>().FirstOrDefault()?.Levels ?? 2;
            List<HeadingBlock> Entries() => _doc.Blocks.OfType<HeadingBlock>().Where(h => h.Level <= levels).ToList();
            while (levels > 2 && ContentsTitleH + Entries().Sum(ContentsLineHeight) > ContentH) levels--;
            _contentsEntries.AddRange(Entries());
            LayoutBlocks(0, _doc.Blocks.Count, false);
            if (_pages.Count == 0) NewPage();
            _page.Bottom = _y;
        }

        /// <summary>Where the section of the heading at <paramref name="index"/> ends: at the next page break or heading of its level.</summary>
        int EndOfSection(int index)
        {
            int level = ((HeadingBlock)_doc.Blocks[index]).Level, end = index + 1;
            while (end < _doc.Blocks.Count && !(_doc.Blocks[end] is PageBreakBlock) && !(_doc.Blocks[end] is HeadingBlock h && (h.PageBreakBefore || h.Level <= level))) end++;
            return end;
        }

        /// <summary>Lays a section out on the rest of the page; when it does not fit there, everything is as before and the answer is false.</summary>
        bool FitsHere(int from, int to)
        {
            if (_page == null || _page.Plain || _page.Empty || _page.Closed) return false;
            Page page = _page;
            int pages = _pages.Count, ops = page.Ops.Count;
            float y = _y;
            string section = _section, title = page.Section;
            LayoutBlocks(from, to, true);
            if (_pages.Count == pages) return true;
            _pages.RemoveRange(pages, _pages.Count - pages);
            page.Ops.RemoveRange(ops, page.Ops.Count - ops);
            page.Section = title;
            _page = page;
            _y = y;
            _section = section;
            return false;
        }

        /// <summary>Whether so little stands on the page that the section starts on it. A heading whose first part does not fit still moves on.</summary>
        bool HasRoomFor(HeadingBlock h) =>
            _page != null && !_page.Plain && !_page.Empty && !_page.Closed && (_y - ContentTop) / ContentH <= h.FollowsBelow;

        /// <param name="stay">Whether the first block, a heading, leaves out its page break.</param>
        void LayoutBlocks(int from, int to, bool stay)
        {
            for (int i = from; i < to; i++)
            {
                ReportBlock block = _doc.Blocks[i];
                ReportBlock next = i + 1 < _doc.Blocks.Count ? _doc.Blocks[i + 1] : null;
                bool stays = stay && i == from;
                if (!stays && block is HeadingBlock { PageBreakBefore: true, StaysIfItFits: true })
                {
                    int end = EndOfSection(i);
                    if (FitsHere(i, end)) { i = end - 1; continue; }
                }
                if (!stays && block is HeadingBlock { PageBreakBefore: true } section) stays = HasRoomFor(section);
                if (block is FigureBlock one && next is FigureBlock two && i + 1 < to && ArePair(one, two))
                {
                    LayoutPair(one, two);
                    i++;
                    continue;
                }
                switch (block)
                {
                    case CoverBlock cover: LayoutCover(cover); break;
                    case ContentsBlock _: LayoutContents(); break;
                    case PageBreakBlock _: NewPage(); break;
                    case HeadingBlock h: LayoutHeading(h, next, h.PageBreakBefore && !stays); break;
                    case ParagraphBlock p: LayoutParagraph(p); break;
                    case KeyValueBlock kv: LayoutKeyValue(kv); break;
                    case TableBlock t: LayoutTable(t); break;
                    case DistributionBlock d: LayoutDistribution(d); break;
                    case FigureBlock f: LayoutFigure(f); break;
                    case SceneBlock sc: LayoutScene(sc); break;
                    case ImageBlock im: LayoutImage(im); break;
                    case LuminaireBlock l: LayoutLuminaire(l); break;
                }
            }
        }

        void NewPage()
        {
            if (_page != null) _page.Bottom = _y;
            _page = new Page { Section = _section };
            _pages.Add(_page);
            _y = ContentTop;
        }

        Page CurrentPage()
        {
            if (_page == null || _page.Plain) NewPage();
            return _page;
        }

        /// <summary>Starts a new page unless <paramref name="height"/> still fits on this one.</summary>
        void EnsureSpace(float height)
        {
            Page p = CurrentPage();
            if (!p.Empty && _y + height > ContentBottom) NewPage();
        }

        void Emit(Action<SKCanvas> op)
        {
            Page p = CurrentPage();
            p.Ops.Add(op);
            p.Empty = false;
        }

        // ------------------------------------------------------------------ cover

        void LayoutCover(CoverBlock cover)
        {
            var page = new Page { Plain = true, Empty = false };
            _pages.Add(page);
            _page = page;
            float x = Margin + 8, w = ContentW - 16;

            page.Ops.Add(c =>
            {
                using (var band = new SKPaint { Color = Accent })
                    c.DrawRect(0, 0, 10, _pageH, band);

                bool logo = DrawPicture(c, cover.LogoPath, SKRect.Create(x, Margin + 10, 170, 64), 0f) > 0;
                float y = Math.Max((logo ? Margin + 74 : Margin + 10) + 90, _pageH * 0.30f);
                // A picture stands between the logo and the title
                float top = Margin + (logo ? 92 : 10);
                if (Picture(cover.ImagePath) != null)
                {
                    float room = Math.Min(_pageH * 0.36f, _pageH - top - 130 - 18 * cover.Fields.Count - 14 * Math.Min(24, cover.ListItems.Count) - 165);
                    if (room > 80 && DrawPicture(c, cover.ImagePath, SKRect.Create(x, top, w, room), 0f) > 0) y = top + room + 34;
                }
                using (SKPaint p = Text(_regular, 13f, Muted))
                    c.DrawText(cover.Title, x, y, p);
                y += 14;
                using (SKPaint p = Text(_bold, 26f, Ink))
                    foreach (string line in Wrap(cover.Subtitle, p, w))
                    {
                        y += 31;
                        c.DrawText(line, x, y, p);
                    }
                y += 16;
                using (var bar = new SKPaint { Color = Accent })
                    c.DrawRect(x, y, 56, 3, bar);
                y += 30;

                using (SKPaint k = Text(_regular, 9.5f, Muted))
                using (SKPaint v = Text(_bold, 10f, Ink))
                {
                    foreach (var f in cover.Fields)
                    {
                        c.DrawText(f.Key, x, y, k);
                        float vy = y;
                        foreach (string line in Wrap(f.Value, v, w - 130))
                        {
                            c.DrawText(line, x + 130, vy, v);
                            vy += 14;
                        }
                        y = Math.Max(y + 18, vy + 4);
                    }
                }

                if (cover.ListItems.Count > 0)
                {
                    y += 16;
                    using (SKPaint h = Text(_bold, 10f, Ink))
                        c.DrawText(cover.ListTitle, x, y, h);
                    y += 16;
                    using (SKPaint p = Text(_regular, 9.5f, Ink))
                        foreach (string item in cover.ListItems.Take(24))
                        {
                            c.DrawText("•  " + Fit(item, p, w - 10), x, y, p);
                            y += 14;
                        }
                }

                using (SKPaint p = Text(_regular, 8f, Faint))
                {
                    var lines = Wrap(cover.Note, p, w);
                    float ny = _pageH - Margin - lines.Count * 11;
                    foreach (string line in lines)
                    {
                        c.DrawText(line, x, ny, p);
                        ny += 11;
                    }
                }
            });
        }

        // ------------------------------------------------------------------ contents

        const float ContentsTitleH = 30f;

        static float ContentsLineHeight(HeadingBlock h) => h.Level == 1 ? 17f : h.Level == 2 ? 14.5f : 12.5f;

        void LayoutContents()
        {
            if (_contentsEntries.Count == 0) return;
            NewPage();
            Emit(c => { using (SKPaint p = Text(_bold, 18f, Ink)) c.DrawText(_doc.ContentsTitle, Margin, ContentTop + 18, p); });
            _y += ContentsTitleH;
            foreach (HeadingBlock h in _contentsEntries)
            {
                float lh = ContentsLineHeight(h);
                if (_y + lh > ContentBottom) NewPage();
                float y = _y + lh - 4;
                HeadingBlock entry = h;
                Emit(c =>
                {
                    float indent = (entry.Level - 1) * 14;
                    using (SKPaint p = Text(entry.Level == 1 ? _bold : _regular, entry.Level == 1 ? 10f : entry.Level == 2 ? 9.2f : 8.4f, entry.Level > 2 ? Muted : Ink))
                    using (SKPaint dots = Text(_regular, 9f, Faint))
                    {
                        string num = _anchorPages.TryGetValue(entry.Anchor, out int pg) ? (pg + 1).ToString(Inv) : "";
                        float numW = p.MeasureText(num);
                        string text = Fit(entry.Text, p, ContentW - indent - numW - 30);
                        float tx = Margin + indent, tw = p.MeasureText(text);
                        c.DrawText(text, tx, y, p);
                        c.DrawText(num, _pageW - Margin - numW, y, p);
                        // Dotted leader
                        float dotW = dots.MeasureText(". ");
                        for (float dx = tx + tw + 6; dx < _pageW - Margin - numW - 6 - dotW; dx += dotW)
                            c.DrawText(".", dx, y, dots);
                        c.DrawLinkDestinationAnnotation(SKRect.Create(tx, y - 11, ContentW - indent, 14), entry.Anchor);
                    }
                });
                _y += lh;
            }
            _page.Closed = true;
        }

        // ------------------------------------------------------------------ headings and text

        static float HeadingSize(int level) => level == 1 ? 17f : level == 2 ? 13f : level == 3 ? 10.8f : 9.8f;
        static float HeadingBefore(int level) => level == 1 ? 20f : level == 2 ? 14f : level == 3 ? 10f : 8f;
        static float HeadingAfter(int level) => level == 1 ? 12f : level == 2 ? 6f : 4f;

        static float OverlineH(HeadingBlock h) => string.IsNullOrEmpty(h.Overline) ? 0 : 12f;

        float HeadingHeight(HeadingBlock h)
        {
            using (SKPaint p = Text(_bold, HeadingSize(h.Level), Ink))
                return OverlineH(h) + HeadingBefore(h.Level) + Wrap(h.Text, p, ContentW).Count * HeadingSize(h.Level) * 1.25f + HeadingAfter(h.Level);
        }

        ReportBlock After(ReportBlock block)
        {
            int i = _doc.Blocks.IndexOf(block);
            return i >= 0 && i + 1 < _doc.Blocks.Count ? _doc.Blocks[i + 1] : null;
        }

        void LayoutHeading(HeadingBlock h, ReportBlock next, bool pageBreak)
        {
            if (pageBreak && (_page == null || _page.Plain || !_page.Empty)) NewPage();
            float height = HeadingHeight(h);
            EnsureSpace(height + (next is HeadingBlock nh && !nh.PageBreakBefore ? HeadingHeight(nh) + MinHeight(After(nh)) : MinHeight(next)));
            Page page = CurrentPage();
            if (h.Level == 1)
            {
                _section = h.Text;
                if (page.Empty) page.Section = h.Text;      // a page is named after what it starts with
            }
            if (!string.IsNullOrEmpty(h.PageSection))
            {
                _section = h.PageSection;
                if (page.Empty) page.Section = h.PageSection;
            }
            _anchorPages[h.Anchor] = _pages.IndexOf(page);
            bool atTop = page.Empty;
            float y = _y + (atTop ? 0 : HeadingBefore(h.Level));
            float size = HeadingSize(h.Level);
            HeadingBlock hb = h;
            Emit(c =>
            {
                if (OverlineH(hb) > 0)
                    using (SKPaint o = Text(_regular, 8.5f, Muted)) c.DrawText(Fit(hb.Overline, o, ContentW), Margin, y + 8, o);
                using (SKPaint p = Text(_bold, size, Ink))
                {
                    float ly = y + OverlineH(hb);
                    foreach (string line in Wrap(hb.Text, p, ContentW))
                    {
                        ly += size * 1.25f;
                        c.DrawText(line, Margin, ly - size * 0.25f, p);
                    }
                    c.DrawNamedDestinationAnnotation(new SKPoint(Margin, y), hb.Anchor);
                    if (hb.Level == 1)
                        using (var bar = new SKPaint { Color = Accent })
                            c.DrawRect(Margin, ly + 3, 40, 2.5f, bar);
                }
            });
            _y = y + height - HeadingBefore(h.Level);
        }

        /// <summary>The least of a block that has to follow a heading on the same page.</summary>
        float MinHeight(ReportBlock next)
        {
            switch (next)
            {
                case null: return 0;
                case ParagraphBlock p: return ParagraphLineHeight(p.Style) * 2 + 6;
                case KeyValueBlock kv: return After(kv) is TableBlock kt ? (kv.Items.Count + 1) / 2 * 18 + MinHeight(kt) + 12 + FirstRowExtra(kt) : kv.Items.Count <= 14 ? 10 + KeyValueRows(kv).Sum(r => r.H) : 30;
                case TableBlock t: return t.Rows.Count <= ShortTable ? 6 + TableHeight(t) + CaptionHeight(After(t))
                    : TableHeaderHeight(t) + 18 * t.TextScale + (string.IsNullOrEmpty(t.Caption) ? 0 : 16);
                case FigureBlock f: return After(f) is FigureBlock g && ArePair(f, g) ? PairHeight(f, g) : f.Beside != null && FitsHalf(f) ? BesideHeight(f) : FigureHeight(f, ContentW).Height;
                case SceneBlock sc: return SceneHeight(sc, out _, out _, out _);
                case DistributionBlock d: return DistributionHeight(d);
                case HeadingBlock h: return HeadingHeight(h) + 30;
                case ImageBlock im: return Math.Min(ContentH * 0.6f, ImageHeight(im, out _));
                case LuminaireBlock l: return LuminaireHeight(l);
                default: return 0;
            }
        }

        static float ParagraphSize(ParagraphStyle s) => s == ParagraphStyle.Body ? BodySize : s == ParagraphStyle.Caption ? CaptionSize : s == ParagraphStyle.Warning ? 9f : NoteSize;
        static float ParagraphLineHeight(ParagraphStyle s) => ParagraphSize(s) * 1.38f;

        /// <summary>Height of the small print under a table; 0 when something else follows.</summary>
        float CaptionHeight(ReportBlock block)
        {
            if (!(block is ParagraphBlock p) || p.Style != ParagraphStyle.Caption || string.IsNullOrWhiteSpace(p.Text)) return 0;
            using (SKPaint paint = Text(_regular, CaptionSize, Muted)) return 10 + Wrap(p.Text, paint, ContentW).Count * ParagraphLineHeight(p.Style);
        }

        void LayoutParagraph(ParagraphBlock para)
        {
            if (string.IsNullOrWhiteSpace(para.Text)) return;
            float size = ParagraphSize(para.Style), lh = ParagraphLineHeight(para.Style);
            bool box = para.Style == ParagraphStyle.Warning;
            float pad = box ? 6f : 0f;
            SKColor color = para.Style == ParagraphStyle.Body ? Ink : box ? WarnInk : Muted;
            List<string> lines;
            using (SKPaint p = Text(_regular, size, color)) lines = Wrap(para.Text, p, ContentW - 2 * pad);
            float gapBefore = para.Style == ParagraphStyle.Caption ? 2f : 4f;
            _y += CurrentPage().Empty ? 0 : gapBefore;

            int i = 0;
            while (i < lines.Count)
            {
                if (_y + lh + 2 * pad > ContentBottom && !CurrentPage().Empty) NewPage();
                int n = Math.Max(1, (int)Math.Floor((ContentBottom - _y - 2 * pad) / lh));
                n = Math.Min(n, lines.Count - i);
                var chunk = lines.GetRange(i, n);
                float y0 = _y;
                Emit(c =>
                {
                    if (box)
                        using (var fill = new SKPaint { Color = WarnFill, IsAntialias = true })
                            c.DrawRoundRect(SKRect.Create(Margin, y0, ContentW, chunk.Count * lh + 2 * pad), 3, 3, fill);
                    using (SKPaint p = Text(_regular, size, color))
                    {
                        float y = y0 + pad;
                        foreach (string line in chunk)
                        {
                            y += lh;
                            c.DrawText(line, Margin + pad, y - lh * 0.28f, p);
                        }
                    }
                });
                _y += chunk.Count * lh + 2 * pad;
                i += n;
            }
            _y += 3;
        }

        // ------------------------------------------------------------------ key/value

        const float FactSize = 9f, FactLine = FactSize * 1.38f;

        /// <summary>The rows of a key/value block, wrapped, with their heights.</summary>
        List<(List<(List<string> Key, List<string> Value)> Cells, float H)> KeyValueRows(KeyValueBlock kv)
        {
            int cols = Math.Max(1, Math.Min(2, kv.Columns));
            float colW = ContentW / cols, keyW = colW * 0.42f, valW = colW - keyW - 10;
            var rows = new List<(List<(List<string>, List<string>)>, float)>();
            using (SKPaint kp = Text(_regular, FactSize, Muted))
            using (SKPaint vp = Text(_bold, FactSize, Ink))
                for (int r = 0; r * cols < kv.Items.Count; r++)
                {
                    var cells = kv.Items.Skip(r * cols).Take(cols).Select(cell => (Key: Wrap(cell.Key, kp, keyW - 4), Value: Wrap(cell.Value, vp, valW))).ToList();
                    rows.Add((cells, cells.Max(w => Math.Max(w.Key.Count, w.Value.Count)) * FactLine + 3));
                }
            return rows;
        }

        void LayoutKeyValue(KeyValueBlock kv)
        {
            if (kv.Items.Count == 0) return;
            float colW = ContentW / Math.Max(1, Math.Min(2, kv.Columns)), keyW = colW * 0.42f, size = FactSize, lh = FactLine;
            _y += CurrentPage().Empty ? 0 : 4;
            foreach (var (wrapped, h) in KeyValueRows(kv))
            {
                EnsureSpace(h);
                float y0 = _y;
                Emit(c =>
                {
                    using (SKPaint k = Text(_regular, size, Muted))
                    using (SKPaint v = Text(_bold, size, Ink))
                    using (var rule = new SKPaint { Color = Rule, StrokeWidth = 0.5f })
                    {
                        for (int i = 0; i < wrapped.Count; i++)
                        {
                            float x = Margin + i * colW;
                            float y = y0;
                            foreach (string line in wrapped[i].Key) { y += lh; c.DrawText(line, x, y - lh * 0.28f, k); }
                            y = y0;
                            foreach (string line in wrapped[i].Value) { y += lh; c.DrawText(line, x + keyW, y - lh * 0.28f, v); }
                            c.DrawLine(x, y0 + h - 0.5f, x + colW - 10, y0 + h - 0.5f, rule);
                        }
                    }
                });
                _y += h;
            }
            _y += 6;
        }

        // ------------------------------------------------------------------ tables

        /// <summary>
        /// Column widths by weight, widened where a header word would not fit (so headers wrap between words only);
        /// the extra width comes from the columns that have room to spare.
        /// </summary>
        float[] ColumnWidths(TableBlock t)
        {
            float total = t.Columns.Sum(c => Math.Max(0.01f, c.Weight));
            float[] w = t.Columns.Select(c => ContentW * Math.Max(0.01f, c.Weight) / total).ToArray();
            float[] min;
            using (SKPaint p = Text(_bold, 8.6f * t.TextScale, Ink))
                min = t.Columns.Select(c => (c.Header ?? "").Split(' ').Select(word => p.MeasureText(word)).DefaultIfEmpty(0).Max() + 2 * CellPadX + 1).ToArray();
            for (int pass = 0; pass < 4; pass++)
            {
                float need = 0, spare = 0;
                for (int i = 0; i < w.Length; i++)
                {
                    if (w[i] < min[i]) need += min[i] - w[i];
                    else spare += w[i] - min[i];
                }
                if (need <= 0.01f || spare <= 0.01f) break;
                float k = Math.Min(1f, need / spare);
                for (int i = 0; i < w.Length; i++)
                    w[i] = w[i] < min[i] ? min[i] : w[i] - (w[i] - min[i]) * k;
            }
            return w;
        }

        const float CellPadX = 4f, CellPadY = 3f;

        float TableHeaderHeight(TableBlock t)
        {
            float size = 8.6f * t.TextScale, lh = size * 1.3f;
            float[] w = ColumnWidths(t);
            using (SKPaint p = Text(_bold, size, Ink))
                return t.Columns.Select((c, i) => Wrap(c.Header, p, w[i] - 2 * CellPadX).Count).DefaultIfEmpty(1).Max() * lh + 2 * CellPadY;
        }

        /// <summary>What the first row needs beyond one line of text.</summary>
        float FirstRowExtra(TableBlock t)
        {
            if (t.Rows.Count == 0 || t.Rows[0].IsGroup) return 0;
            float size = 8.6f * t.TextScale;
            float[] w = ColumnWidths(t);
            using (SKPaint p = Text(_regular, size, Ink))
                return (t.Rows[0].Cells.Take(w.Length).Select((c, i) => Wrap(c, p, w[i] - 2 * CellPadX).Count).DefaultIfEmpty(1).Max() - 1) * size * 1.3f;
        }

        /// <summary>A table of up to this many rows is not split.</summary>
        const int ShortTable = 4;

        float TableHeight(TableBlock t) => (string.IsNullOrEmpty(t.Caption) ? 0 : 15f) + TableHeaderHeight(t) + WrapRows(t, ColumnWidths(t)).Sum(r => r.H);

        List<(TableRow Row, List<string>[] Lines, float H)> WrapRows(TableBlock t, float[] w)
        {
            float size = 9f * t.TextScale, lh = size * 1.3f;
            var rows = new List<(TableRow Row, List<string>[] Lines, float H)>();
            using (SKPaint rp = Text(_regular, size, Ink))
            using (SKPaint bp = Text(_bold, size, Ink))
            {
                foreach (TableRow row in t.Rows)
                {
                    var lines = new List<string>[t.Columns.Count];
                    if (row.IsGroup)
                    {
                        lines[0] = Wrap(row.Cells.Length > 0 ? row.Cells[0] : "", bp, ContentW - 2 * CellPadX);
                        for (int i = 1; i < lines.Length; i++) lines[i] = new List<string>();
                    }
                    else
                        for (int i = 0; i < t.Columns.Count; i++)
                        {
                            string text = i < row.Cells.Length ? row.Cells[i] ?? "" : "";
                            bool bold = row.Bold || (row.Status != null && i < row.Status.Length && (row.Status[i] == CellStatus.Pass || row.Status[i] == CellStatus.Fail));
                            lines[i] = Wrap(text, bold ? bp : rp, w[i] - 2 * CellPadX);
                        }
                    rows.Add((row, lines, lines.Max(l => Math.Max(1, l.Count)) * lh + 2 * CellPadY));
                }
            }
            return rows;
        }

        void LayoutTable(TableBlock t)
        {
            if (t.Columns.Count == 0) return;
            float size = 9f * t.TextScale, headSize = 8.6f * t.TextScale;
            float lh = size * 1.3f, headLh = headSize * 1.3f;
            float[] w = ColumnWidths(t);
            float headerH = TableHeaderHeight(t);
            float captionH = string.IsNullOrEmpty(t.Caption) ? 0 : 15f, under = CaptionHeight(After(t));
            var rows = WrapRows(t, w);

            _y += CurrentPage().Empty ? 0 : 6;
            if (rows.Count <= ShortTable) EnsureSpace(captionH + headerH + rows.Sum(r => r.H) + under);
            int index = 0;
            bool first = true;
            while (index < rows.Count || first)
            {
                float firstRowH = index < rows.Count ? rows[index].H : 0;
                EnsureSpace(captionH + headerH + firstRowH);
                float y0 = _y;
                float y = y0 + captionH + headerH;
                int start = index;
                while (index < rows.Count && (y + rows[index].H <= ContentBottom || index == start))
                {
                    y += rows[index].H;
                    index++;
                }
                // The small print never stands on the next page alone: the last rows go with it
                if (index == rows.Count && y + under > ContentBottom)
                    for (int k = 0; k < 2 && index - start > 2; k++) y -= rows[--index].H;
                var slice = rows.GetRange(start, index - start);
                bool isFirst = first;
                Emit(c => PaintTable(c, t, w, y0, captionH, headerH, headSize, headLh, size, lh, slice, isFirst));
                _y = y;
                first = false;
                if (index < rows.Count) NewPage();
            }
            _y += 8;
        }

        void PaintTable(SKCanvas c, TableBlock t, float[] w, float y0, float captionH, float headerH, float headSize,
            float headLh, float size, float lh, List<(TableRow Row, List<string>[] Lines, float H)> rows, bool first)
        {
            float x0 = Margin;
            if (captionH > 0)
                using (SKPaint p = Text(_bold, 9f, Ink))
                    c.DrawText(t.Caption, x0, y0 + 10, p);
            float y = y0 + captionH;

            using (var fill = new SKPaint { Color = HeaderFill })
                c.DrawRect(x0, y, ContentW, headerH, fill);
            using (SKPaint p = Text(_bold, headSize, Ink))
            {
                float x = x0;
                for (int i = 0; i < t.Columns.Count; i++)
                {
                    float ly = y + CellPadY;
                    foreach (string line in Wrap(t.Columns[i].Header, p, w[i] - 2 * CellPadX))
                    {
                        ly += headLh;
                        DrawAligned(c, line, p, x, w[i], ly - headLh * 0.26f, t.Columns[i].Align);
                    }
                    x += w[i];
                }
            }
            using (var strong = new SKPaint { Color = RuleStrong, StrokeWidth = 0.8f })
                c.DrawLine(x0, y, x0 + ContentW, y, strong);
            y += headerH;

            using (SKPaint rp = Text(_regular, size, Ink))
            using (SKPaint bp = Text(_bold, size, Ink))
            using (var rule = new SKPaint { Color = Rule, StrokeWidth = 0.5f })
            {
                foreach (var (row, lines, h) in rows)
                {
                    if (row.IsGroup)
                    {
                        using (var fill = new SKPaint { Color = GroupFill })
                            c.DrawRect(x0, y, ContentW, h, fill);
                        float ly = y + CellPadY;
                        foreach (string line in lines[0]) { ly += lh; c.DrawText(line, x0 + CellPadX, ly - lh * 0.26f, bp); }
                    }
                    else
                    {
                        float x = x0;
                        for (int i = 0; i < t.Columns.Count; i++)
                        {
                            CellStatus st = row.Status != null && i < row.Status.Length ? row.Status[i] : CellStatus.None;
                            SKPaint p = row.Bold || st == CellStatus.Pass || st == CellStatus.Fail ? bp : rp;
                            SKColor ink = st == CellStatus.Pass ? PassInk : st == CellStatus.Fail ? FailInk : st == CellStatus.Muted ? Muted : Ink;
                            if (st == CellStatus.Pass || st == CellStatus.Fail)
                                using (var fill = new SKPaint { Color = st == CellStatus.Pass ? PassFill : FailFill })
                                    c.DrawRect(x + 1, y + 1, w[i] - 2, h - 2, fill);
                            p.Color = ink;
                            float ly = y + CellPadY;
                            foreach (string line in lines[i])
                            {
                                ly += lh;
                                DrawAligned(c, line, p, x, w[i], ly - lh * 0.26f, t.Columns[i].Align);
                            }
                            p.Color = Ink;
                            x += w[i];
                        }
                    }
                    y += h;
                    c.DrawLine(x0, y, x0 + ContentW, y, rule);
                }
            }
        }

        static void DrawAligned(SKCanvas c, string text, SKPaint p, float x, float w, float y, CellAlign align)
        {
            float tw = p.MeasureText(text);
            float tx = align == CellAlign.Right ? x + w - CellPadX - tw : align == CellAlign.Center ? x + (w - tw) / 2 : x + CellPadX;
            c.DrawText(text, tx, y, p);
        }

        // ------------------------------------------------------------------ distribution bar

        float DistributionHeight(DistributionBlock d) => 14 + 12 + 6 + 12 * Math.Max(1, (int)Math.Ceiling(d.Segments.Count / 5.0)) + 8;

        void LayoutDistribution(DistributionBlock d)
        {
            float h = DistributionHeight(d);
            _y += CurrentPage().Empty ? 0 : 4;
            EnsureSpace(h);
            float y0 = _y;
            Emit(c =>
            {
                using (SKPaint p = Text(_bold, 9f, Ink)) c.DrawText(d.Caption, Margin, y0 + 10, p);
                float x = Margin, by = y0 + 14;
                using (var fill = new SKPaint { IsAntialias = true })
                {
                    foreach (DistributionSegment s in d.Segments)
                    {
                        float sw = (float)(ContentW * Math.Max(0, s.Fraction));
                        if (sw <= 0) continue;
                        fill.Color = Sk(s.Color);
                        c.DrawRect(x, by, sw, 12, fill);
                        x += sw;
                    }
                }
                using (var border = new SKPaint { Color = RuleStrong, Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f })
                    c.DrawRect(Margin, by, ContentW, 12, border);
                float lx = Margin, ly = by + 12 + 6 + 9;
                using (SKPaint p = Text(_regular, 8f, Ink))
                using (var sw = new SKPaint())
                {
                    float itemW = ContentW / 5;
                    for (int i = 0; i < d.Segments.Count; i++)
                    {
                        float ix = lx + (i % 5) * itemW, iy = ly + (i / 5) * 12;
                        sw.Color = Sk(d.Segments[i].Color);
                        c.DrawRect(ix, iy - 7.5f, 8, 8, sw);
                        c.DrawText(d.Segments[i].Label, ix + 11, iy, p);
                    }
                }
            });
            _y += h;
        }

        // ------------------------------------------------------------------ figures

        const float LegendW = 96f, NarrowLegendW = 68f, LegendGap = 10f, ScaleBarH = 20f, LegendTitleLineH = 10f;

        /// <summary>Offset of the first legend swatch below the figure top: under the (wrapped) legend title.</summary>
        float LegendTop(string title, float width = LegendW)
        {
            using (SKPaint head = Text(_bold, 8f, Ink))
                return 16 + (Wrap(title ?? "", head, width).Count - 1) * LegendTitleLineH;
        }

        /// <summary>How a figure block goes into a width: its plan (scale in points per metre), caption and whole height.</summary>
        class FigureLayout
        {
            public float PlanW, PlanH, Scale, Height, LegendW;
            public int Step;
            public List<string> Caption;
        }

        const float ColumnGap = 18f;
        float ColumnW => (ContentW - ColumnGap) / 2;

        /// <summary>Whether a plan is narrow enough to stand in half the width: not much smaller, and with all its numbers.</summary>
        bool FitsHalf(FigureBlock f)
        {
            const float least = 0.65f;
            FigureLayout whole = FigureHeight(f, ContentW), half = FigureHeight(f, ColumnW);
            return half.Scale >= least * whole.Scale && half.Step == whole.Step;
        }

        bool ArePair(FigureBlock a, FigureBlock b) => a.Figure != null && b.Figure != null && a.Beside == null && b.Beside == null && FitsHalf(a) && FitsHalf(b);

        float PairHeight(FigureBlock a, FigureBlock b) => Math.Max(FigureHeight(a, ColumnW).Height, FigureHeight(b, ColumnW).Height);

        void LayoutPair(FigureBlock a, FigureBlock b)
        {
            float h = PairHeight(a, b);
            _y += CurrentPage().Empty ? 0 : 6;
            EnsureSpace(h);
            EmitFigure(a, FigureHeight(a, ColumnW), Margin);
            EmitFigure(b, FigureHeight(b, ColumnW), Margin + ColumnW + ColumnGap);
            _y += h;
        }

        void EmitFigure(FigureBlock f, FigureLayout l, float x)
        {
            float y0 = _y;
            Emit(c => PaintFigure(c, f.Figure, x, y0, l));
        }

        /// <summary>The facts beside a figure, one under the other, wrapped to the column.</summary>
        List<(List<string> Key, List<string> Value, float H)> FactsBeside(KeyValueBlock kv)
        {
            using (SKPaint k = Text(_regular, FactSize, Muted))
            using (SKPaint v = Text(_bold, FactSize, Ink))
                return kv.Items.Select(i =>
                {
                    List<string> key = Wrap(i.Key, k, ColumnW * 0.5f - 6), value = Wrap(i.Value, v, ColumnW * 0.5f);
                    return (key, value, Math.Max(key.Count, value.Count) * FactLine + 3);
                }).ToList();
        }

        float BesideHeight(FigureBlock f) => Math.Max(FigureHeight(f, ColumnW).Height, FactsBeside(f.Beside).Sum(i => i.H) + 6);

        void LayoutBeside(FigureBlock f)
        {
            float h = BesideHeight(f);
            _y += CurrentPage().Empty ? 0 : 6;
            EnsureSpace(h);
            EmitFigure(f, FigureHeight(f, ColumnW), Margin);
            var facts = FactsBeside(f.Beside);
            float y0 = _y, x = Margin + ColumnW + ColumnGap;
            Emit(c =>
            {
                using (SKPaint k = Text(_regular, FactSize, Muted))
                using (SKPaint v = Text(_bold, FactSize, Ink))
                using (var rule = new SKPaint { Color = Rule, StrokeWidth = 0.5f })
                {
                    float y = y0;
                    foreach (var (key, value, height) in facts)
                    {
                        for (int i = 0; i < key.Count; i++) c.DrawText(key[i], x, y + FactLine * (i + 0.72f), k);
                        for (int i = 0; i < value.Count; i++) c.DrawText(value[i], x + ColumnW * 0.5f, y + FactLine * (i + 0.72f), v);
                        y += height;
                        c.DrawLine(x, y - 0.5f, x + ColumnW, y - 0.5f, rule);
                    }
                }
            });
            _y += h;
        }

        FigureLayout FigureHeight(FigureBlock f, float width)
        {
            PlanFigure fig = f.Figure;
            // A plan without a legend may use the whole width
            bool legend = fig.Legend.Count > 0 || !string.IsNullOrEmpty(fig.LegendTitle);
            float legendW = width < ContentW ? NarrowLegendW : LegendW, maxW = legend ? width - legendW - LegendGap : width;
            float maxH = ContentH * f.MaxHeightFraction;
            double wm = Math.Max(0.1, fig.WidthM), hm = Math.Max(0.1, fig.HeightM);
            float scale = (float)Math.Min(maxW / wm, maxH / hm), planW = (float)(wm * scale), planH = (float)(hm * scale);
            float legendH = legend ? LegendTop(fig.LegendTitle, legendW) + fig.Legend.Count * 14 + 6 : 0;
            string text = f.Caption;
            List<string> caption;
            int step = ValueStep(fig, scale);
            if (!string.IsNullOrEmpty(f.CaptionWhenThinned) && fig.Values.Count > 0)
            {
                if (step > 1) text = string.Format(Inv, f.CaptionWhenThinned, step);
            }
            using (SKPaint p = Text(_regular, CaptionSize, Muted)) caption = Wrap(text, p, width);
            return new FigureLayout
            {
                LegendW = legendW, PlanW = planW, PlanH = planH, Scale = scale, Step = step, Caption = caption,
                Height = Math.Max(planH, legendH) + ScaleBarH + caption.Count * CaptionSize * 1.38f + 8
            };
        }

        /// <summary>Every how many grid points a value is printed so the numbers do not overlap.</summary>
        int ValueStep(PlanFigure fig, float scale)
        {
            if (fig.Values.Count == 0) return 1;
            float cell = (float)(fig.Spacing * scale);
            using (SKPaint p = Text(_regular, ValueTextSize, Ink))
            {
                float needW = fig.Values.Max(v => p.MeasureText(v.Text)) + 3f;
                float needH = ValueTextSize * 1.25f;
                return Math.Max(1, (int)Math.Ceiling(Math.Max(needW / cell, needH / cell) - 1e-3));
            }
        }

        const float ValueTextSize = 6.2f;

        /// <summary>Points for a pixel of the plan viewer: lines and the values on them are this much smaller.</summary>
        const float FigurePixel = 0.7f;

        static SKColor ZoneInk(RoomOutcome o) => o == RoomOutcome.Pass ? PassInk : o == RoomOutcome.Fail ? FailInk : Ink;

        void LayoutFigure(FigureBlock f)
        {
            if (f.Figure == null) return;
            if (f.Beside != null && FitsHalf(f)) { LayoutBeside(f); return; }
            FigureLayout l = FigureHeight(f, ContentW);
            _y += CurrentPage().Empty ? 0 : 6;
            EnsureSpace(l.Height);
            EmitFigure(f, l, Margin);
            _y += l.Height;
            if (f.Beside != null) LayoutKeyValue(f.Beside);
        }

        void PaintFigure(SKCanvas c, PlanFigure fig, float x0, float y0, FigureLayout layout)
        {
            float planW = layout.PlanW, planH = layout.PlanH, s = layout.Scale;
            int step = layout.Step;
            var view = new PlanView(s, x0 - fig.MinX * s, y0 + fig.MaxY * s);
            SKPoint P(Vec2 v) => view.At(v);
            var planRect = SKRect.Create(x0, y0, planW, planH);

            using (var frame = new SKPaint { Color = new SKColor(0xFA, 0xFB, 0xFC) })
                c.DrawRect(planRect, frame);

            c.Save();
            c.ClipRect(planRect);

            // Places labels must keep clear of: luminaires and room names (contour labels go around them)
            var occupied = new List<SKRect>();
            bool singleRoom = fig.Rooms.Any(r => r.Highlight);
            foreach (FigureLuminaire sp in fig.Luminaires)
            {
                SKPoint at = P(sp.Position);
                occupied.Add(new SKRect(at.X - 5, at.Y - 10, at.X + 16, at.Y + 5));
            }
            if (fig.Values.Count == 0)
                using (SKPaint p = Text(_bold, 7f, Ink))
                    foreach (FigureRoom r in fig.Rooms)
                    {
                        if (singleRoom && !r.Highlight) continue;
                        SKPoint at = P(r.LabelAt);
                        float tw = p.MeasureText(Fit(r.Label, p, Math.Max(40, planW * 0.4f)));
                        occupied.Add(new SKRect(at.X - tw / 2 - 2, at.Y - 8, at.X + tw / 2 + 2, at.Y + 3));
                    }

            // The lowest value of each zone, beside its marker
            var zoneLabels = new List<(SKPoint At, string Text, float X, float Y, SKColor Ink)>();
            using (SKPaint p = Text(_bold, 6.6f, Ink))
                foreach (FigureZone z in fig.Zones.Where(z => z.MinAt.HasValue))
                {
                    SKPoint at = P(z.MinAt.Value);
                    string text = z.Label;
                    float tw = p.MeasureText(text);
                    occupied.Add(new SKRect(at.X - 3, at.Y - 3, at.X + 3, at.Y + 3));
                    // Right, left, above or below the marker, wherever there is room, a row further when several share it; else kept inside the plan
                    var spots = new[] { (at.X + 5, at.Y + 2.4f), (at.X - 5 - tw, at.Y + 2.4f), (at.X - tw / 2, at.Y - 6), (at.X - tw / 2, at.Y + 11), (at.X + 5, at.Y - 7), (at.X + 5, at.Y + 12), (at.X + 5, at.Y + 21), (at.X - 5 - tw, at.Y + 12), (at.X - 5 - tw, at.Y - 7), (at.X + 5, at.Y - 16) };
                    SKRect Box((float X, float Y) q) => new SKRect(q.X - 2, q.Y - 6.5f, q.X + tw + 2, q.Y + 2);
                    var spot = spots.Where(q => planRect.Contains(Box(q)) && !occupied.Any(o => o.IntersectsWith(Box(q))))
                        .Concat(new[] { (Math.Max(planRect.Left + 2, Math.Min(at.X + 5, planRect.Right - tw - 2)), Math.Max(planRect.Top + 8, Math.Min(at.Y + 2.4f, planRect.Bottom - 3))) }).First();
                    occupied.Add(Box(spot));
                    zoneLabels.Add((at, text, spot.Item1, spot.Item2, ZoneInk(z.Outcome)));
                }

            // The result: false colours and isolines, as in the plan viewer
            if (fig.Picture != null)
                using (var painter = new PlanPainter(fig.Picture) { DrawsOutline = fig.WorkingPlane.Count == 0 && fig.Values.Count == 0 })
                    painter.Draw(c, view, fig.ShowColours ? PlanDisplay.FalseColours : PlanDisplay.Isolines, FigurePixel,
                        occupied.Select(o => new KeepClear { At = view.World(o.MidX, o.MidY), HalfWidth = o.Width / 2, HalfHeight = o.Height / 2 }), fig.Isolines.Count > 0);

            // Room outlines
            using (var outline = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, Color = Muted.WithAlpha(150), IsAntialias = true })
            using (var strong = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = Accent, IsAntialias = true })
                foreach (FigureRoom r in fig.Rooms)
                    using (SKPath path = RingsPath(r.Rings, P))
                        c.DrawPath(path, r.Highlight ? strong : outline);

            // The edge of the calculation area
            using (var edge = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.7f, Color = Accent, IsAntialias = true, PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3f }, 0) })
                if (fig.WorkingPlane.Count > 0)
                    using (SKPath path = RingsPath(fig.WorkingPlane, P)) c.DrawPath(path, edge);

            // Walls
            using (var wall = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = WallInk, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            using (var dash = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, Color = Faint, IsAntialias = true, PathEffect = SKPathEffect.CreateDash(new[] { 3f, 2f }, 0) })
                foreach (FigureWall w in fig.Walls)
                    c.DrawLine(P(w.A), P(w.B), w.IsOpening ? dash : wall);

            // Escape routes and open areas: the evaluated part in the verdict's colour
            foreach (FigureZone z in fig.Zones)
            {
                SKColor ink = ZoneInk(z.Outcome);
                using (var edge = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.3f, Color = ink, IsAntialias = true })
                using (var halo = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 2.9f, Color = SKColors.White.WithAlpha(200), IsAntialias = true })
                using (var centre = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, Color = ink, IsAntialias = true, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 2.5f }, 0) })
                {
                    if (z.Evaluated.Count > 0)
                        using (SKPath path = RingsPath(z.Evaluated, P))
                        {
                            c.DrawPath(path, halo);
                            c.DrawPath(path, edge);
                        }
                    for (int i = 1; i < z.CentreLine.Count; i++) c.DrawLine(P(z.CentreLine[i - 1]), P(z.CentreLine[i]), centre);
                    using (var dot = new SKPaint { Style = SKPaintStyle.Fill, Color = ink, IsAntialias = true })
                        foreach (Vec2 v in z.Dark) c.DrawCircle(P(v), 0.8f, dot);
                    foreach (Vec2 v in z.Glaring)
                    {
                        c.DrawCircle(P(v), 7f, halo);
                        c.DrawCircle(P(v), 7f, edge);
                    }
                }
            }

            // Grid values (value charts)
            if (fig.Values.Count > 0)
            {
                int c0 = fig.Values.Min(v => v.Col), r0 = fig.Values.Min(v => v.Row);
                using (SKPaint p = Text(_regular, ValueTextSize, Ink))
                using (SKPaint b = Text(_bold, ValueTextSize, Ink))
                using (var box = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, Color = Ink, IsAntialias = true })
                using (var back = new SKPaint { Color = SKColors.White.WithAlpha(220) })
                {
                    foreach (FigureValue v in fig.Values)
                    {
                        bool marked = v.IsMin || v.IsMax;
                        if (!marked && ((v.Col - c0) % step != 0 || (v.Row - r0) % step != 0)) continue;
                        SKPoint at = P(v.Position);
                        SKPaint tp = marked ? b : p;
                        float tw = tp.MeasureText(v.Text);
                        if (marked)
                        {
                            var r = SKRect.Create(at.X - tw / 2 - 1.5f, at.Y - ValueTextSize * 0.55f - 1.5f, tw + 3, ValueTextSize * 1.1f + 3);
                            c.DrawRect(r, back);
                            c.DrawRect(r, box);
                        }
                        c.DrawText(v.Text, at.X - tw / 2, at.Y + ValueTextSize * 0.36f, tp);
                    }
                }
            }

            // Room names (figures of a single room show only that room's name)
            bool single = singleRoom;
            if (fig.Values.Count == 0)
            {
                using (SKPaint p = Text(_bold, 7f, Ink))
                using (SKPaint halo = Text(_bold, 7f, SKColors.White))
                {
                    halo.Style = SKPaintStyle.Stroke;
                    halo.StrokeWidth = 2.4f;
                    foreach (FigureRoom r in fig.Rooms)
                    {
                        if (single && !r.Highlight) continue;
                        SKPoint at = P(r.LabelAt);
                        string text = Fit(r.Label, p, Math.Max(40, planW * 0.4f));
                        float tw = p.MeasureText(text);
                        c.DrawText(text, at.X - tw / 2, at.Y, halo);
                        c.DrawText(text, at.X - tw / 2, at.Y, p);
                    }
                }
            }

            // Luminaires
            bool labels = fig.Luminaires.Count <= 60;
            using (var fill = new SKPaint { Color = Accent, IsAntialias = true })
            using (var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true })
            using (var aim = new SKPaint { Style = SKPaintStyle.Stroke, Color = Accent, StrokeWidth = 1.1f, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            using (SKPaint lp = Text(_bold, 5.8f, Accent))
            using (SKPaint lh = Text(_bold, 5.8f, SKColors.White))
            {
                lh.Style = SKPaintStyle.Stroke;
                lh.StrokeWidth = 2f;
                foreach (FigureLuminaire sp in fig.Luminaires)
                {
                    SKPoint at = P(sp.Position);
                    if (sp.Outline.Count >= 3)
                        using (SKPath path = RingsPath(new List<List<Vec2>> { sp.Outline }, P))
                        {
                            fill.Color = Accent.WithAlpha(60);
                            c.DrawPath(path, fill);
                            fill.Color = Accent;
                            c.DrawPath(path, aim);
                        }
                    if (sp.Aim.HasValue)
                        c.DrawLine(at, new SKPoint(at.X + (float)sp.Aim.Value.X * 9, at.Y - (float)sp.Aim.Value.Y * 9), aim);
                    float dot = sp.Outline.Count >= 3 ? 1.6f : 3.1f;
                    c.DrawCircle(at, dot, fill);
                    c.DrawCircle(at, dot, ring);
                    if (labels)
                    {
                        c.DrawText(sp.Label, at.X + 4f, at.Y - 3.5f, lh);
                        c.DrawText(sp.Label, at.X + 4f, at.Y - 3.5f, lp);
                    }
                }
            }
            if (zoneLabels.Count > 0)
                using (SKPaint p = Text(_bold, 6.6f, Ink))
                using (SKPaint halo = Text(_bold, 6.6f, SKColors.White))
                using (var dot = new SKPaint { IsAntialias = true })
                using (var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true })
                {
                    halo.Style = SKPaintStyle.Stroke;
                    halo.StrokeWidth = 2.4f;
                    foreach (var z in zoneLabels)
                    {
                        dot.Color = p.Color = z.Ink;
                        c.DrawRect(SKRect.Create(z.At.X - 2.2f, z.At.Y - 2.2f, 4.4f, 4.4f), dot);
                        c.DrawRect(SKRect.Create(z.At.X - 2.2f, z.At.Y - 2.2f, 4.4f, 4.4f), ring);
                        using (var plate = new SKPaint { Color = SKColors.White.WithAlpha(215), IsAntialias = true })
                            c.DrawRoundRect(new SKRect(z.X - 2, z.Y - 6.2f, z.X + p.MeasureText(z.Text) + 2, z.Y + 1.9f), 1.5f, 1.5f, plate);
                        c.DrawText(z.Text, z.X, z.Y, halo);
                        c.DrawText(z.Text, z.X, z.Y, p);
                    }
                }
            foreach (FigureTag tag in fig.Tags)
                using (SKPaint p = Text(_bold, 8f, Ink))
                using (var plate = new SKPaint { Color = SKColors.White })
                using (var box = new SKPaint { Color = Ink, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f })
                {
                    SKPoint at = P(tag.Position);
                    float tw = p.MeasureText(tag.Text);
                    var r = SKRect.Create(at.X - tw / 2 - 5, at.Y - 7.5f, tw + 10, 15);
                    c.DrawRect(r, plate);
                    c.DrawRect(r, box);
                    c.DrawText(tag.Text, at.X - tw / 2, at.Y + 2.9f, p);
                }
            if (fig.Origin is Vec2 origin) PaintAxes(c, P(origin));
            c.Restore();

            using (var border = new SKPaint { Color = RuleStrong, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f })
                c.DrawRect(planRect, border);

            PaintLegend(c, fig.LegendTitle, fig.Legend, x0 + planW + LegendGap, y0, layout.LegendW);

            // Scale bar
            double[] nice = { 0.5, 1, 2, 5, 10, 20, 50, 100, 200 };
            double len = nice.LastOrDefault(n => n * s <= Math.Max(30, planW * 0.28));
            if (len <= 0) len = nice[0];
            float bx = x0, by = y0 + planH + 7, bw = (float)(len * s);
            using (var dark = new SKPaint { Color = Ink })
            using (var light = new SKPaint { Color = SKColors.White })
            using (var border = new SKPaint { Color = Ink, Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f })
            using (SKPaint p = Text(_regular, 7f, Ink))
            {
                c.DrawRect(bx, by, bw / 2, 3.5f, dark);
                c.DrawRect(bx + bw / 2, by, bw / 2, 3.5f, light);
                c.DrawRect(bx, by, bw, 3.5f, border);
                c.DrawText("0", bx, by + 11.5f, p);
                string l = len.ToString("0.#", Inv) + " m";
                c.DrawText(l, bx + bw - p.MeasureText(l) / 2, by + 11.5f, p);
            }

            // Caption
            using (SKPaint p = Text(_regular, CaptionSize, Muted))
            {
                float cy = y0 + Math.Max(planH, LegendTop(fig.LegendTitle, layout.LegendW) + fig.Legend.Count * 14 + 6) + ScaleBarH;
                foreach (string line in layout.Caption)
                {
                    cy += CaptionSize * 1.38f;
                    c.DrawText(line, x0, cy - CaptionSize * 0.35f, p);
                }
            }
        }

        /// <summary>The colours and their values; a title wider than the legend wraps onto more lines.</summary>
        void PaintLegend(SKCanvas c, string text, List<LegendEntry> entries, float lx, float ly, float width = LegendW)
        {
            using (SKPaint head = Text(_bold, 8f, Ink))
            {
                List<string> title = Wrap(text ?? "", head, width);
                for (int i = 0; i < title.Count; i++)
                    c.DrawText(title[i], lx, ly + 8 + i * LegendTitleLineH, head);
            }
            using (SKPaint p = Text(_regular, 7.2f, Ink))
            using (var sw = new SKPaint())
            using (var swb = new SKPaint { Color = Rule, Style = SKPaintStyle.Stroke, StrokeWidth = 0.4f })
            {
                float sy = ly + LegendTop(text, width);
                foreach (LegendEntry e in entries)
                {
                    sw.Color = Sk(e.Color);
                    c.DrawRect(lx, sy, 11, 11, sw);
                    c.DrawRect(lx, sy, 11, 11, swb);
                    c.DrawText(Fit(e.Label, p, width - 16), lx + 15, sy + 8.4f, p);
                    sy += 14;
                }
            }
        }

        // ------------------------------------------------------------------ rooms in three dimensions

        /// <summary>Where the caption starts: under the picture and its legend, whichever is longer.</summary>
        float SceneBottom(SceneBlock s, float h) => Math.Max(h, s.Legend.Count == 0 ? 0 : LegendTop(s.LegendTitle) + s.Legend.Count * 14);

        float SceneHeight(SceneBlock s, out float w, out float h, out List<string> caption)
        {
            // The same width with and without a legend, so the pictures of a room line up
            w = ContentW - LegendW - LegendGap;
            h = (float)(w / s.Aspect);
            float most = ContentH * s.MaxHeightFraction;
            if (h > most) { h = most; w = (float)(h * s.Aspect); }
            using (SKPaint p = Text(_regular, CaptionSize, Muted)) caption = Wrap(s.Caption, p, ContentW);
            return SceneBottom(s, h) + 6 + caption.Count * CaptionSize * 1.38f + 12;
        }

        void LayoutScene(SceneBlock s)
        {
            float all = SceneHeight(s, out float w, out float h, out List<string> caption);
            EnsureSpace(all);
            float y0 = _y;
            Emit(c =>
            {
                SKRect box = SKRect.Create(Margin, y0, w, h);
                using (var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true }) c.DrawImage(Scene(s, w, h), box, paint);
                using (var border = new SKPaint { Color = RuleStrong, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f }) c.DrawRect(box, border);
                if (s.Legend.Count > 0) PaintLegend(c, s.LegendTitle, s.Legend, Margin + w + LegendGap, y0);
                using (SKPaint p = Text(_regular, CaptionSize, Muted))
                {
                    float y = y0 + SceneBottom(s, h) + 6;
                    foreach (string line in caption) { y += CaptionSize * 1.38f; c.DrawText(line, Margin, y - 3, p); }
                }
            });
            _y += all;
        }

        /// <summary>The picture, drawn once at about 216 dpi.</summary>
        SKImage Scene(SceneBlock s, float w, float h)
        {
            lock (_scenes)
            {
                if (_scenes.TryGetValue(s, out SKImage known)) return known;
                s.Style.Background = new Rgba(0xFA, 0xFB, 0xFC);
                SceneImage image = SceneRenderer.Render(s.Scene, s.Camera, (int)(w * 3), (int)(h * 3), s.Style);
                using (var bmp = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Opaque)))
                {
                    Marshal.Copy(image.Bgra, 0, bmp.GetPixels(), image.Bgra.Length);
                    bmp.NotifyPixelsChanged();
                    using (SKImage plain = SKImage.FromBitmap(bmp))
                    using (SKData jpeg = plain.Encode(SKEncodedImageFormat.Jpeg, 90))
                        return _scenes[s] = SKImage.FromEncodedData(jpeg);
                }
            }
        }

        /// <summary>The X and Y axes of the room's coordinates at their origin.</summary>
        void PaintAxes(SKCanvas c, SKPoint o)
        {
            const float len = 26f, tip = 4f;
            using (var line = new SKPaint { Color = FailInk, StrokeWidth = 1.2f, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
            using (SKPaint p = Text(_bold, 7f, FailInk))
            {
                c.DrawLine(o.X, o.Y, o.X + len, o.Y, line);
                c.DrawLine(o.X + len, o.Y, o.X + len - tip, o.Y - tip / 2, line);
                c.DrawLine(o.X + len, o.Y, o.X + len - tip, o.Y + tip / 2, line);
                c.DrawLine(o.X, o.Y, o.X, o.Y - len, line);
                c.DrawLine(o.X, o.Y - len, o.X - tip / 2, o.Y - len + tip, line);
                c.DrawLine(o.X, o.Y - len, o.X + tip / 2, o.Y - len + tip, line);
                // Beside the arrow heads and outside the room, where no wall runs through them
                c.DrawText("X", o.X + len - 3, o.Y + 10, p);
                c.DrawText("Y", o.X - 10, o.Y - len + 6, p);
            }
        }

        // ------------------------------------------------------------------ pictures

        float ImageHeight(ImageBlock im, out float pictureH)
        {
            pictureH = 0;
            SKImage bmp = Picture(im.Path);
            if (bmp == null) return 0;
            pictureH = bmp.Height * Math.Min(ContentW / bmp.Width, ContentH * im.MaxHeightFraction / bmp.Height);
            using (SKPaint p = Text(_regular, CaptionSize, Muted))
                return pictureH + (string.IsNullOrWhiteSpace(im.Caption) ? 0 : Wrap(im.Caption, p, ContentW).Count * CaptionSize * 1.38f + 4) + 12;
        }

        void LayoutImage(ImageBlock im)
        {
            float h = ImageHeight(im, out float ph);
            if (h <= 0) return;
            EnsureSpace(h);
            float y0 = _y;
            Emit(c =>
            {
                DrawPicture(c, im.Path, SKRect.Create(Margin, y0, ContentW, ph), 0f);
                if (string.IsNullOrWhiteSpace(im.Caption)) return;
                using (SKPaint p = Text(_regular, CaptionSize, Muted))
                {
                    float y = y0 + ph + 4;
                    foreach (string line in Wrap(im.Caption, p, ContentW)) { y += CaptionSize * 1.38f; c.DrawText(line, Margin, y - 3, p); }
                }
            });
            _y += h;
        }

        // ------------------------------------------------------------------ luminaire data

        const float LumSize = 8.6f, LumLine = 11.8f;

        float LuminaireItemsHeight(LuminaireBlock l, float width)
        {
            using (SKPaint k = Text(_regular, LumSize, Muted))
            using (SKPaint v = Text(_bold, LumSize, Ink))
                return l.Items.Sum(i => Math.Max(Wrap(i.Key, k, width * 0.42f - 6).Count, Wrap(i.Value, v, width * 0.58f).Count) * LumLine + 2);
        }

        static readonly PolarColours PolarInks = new PolarColours { Grid = RuleStrong.WithAlpha(150), Text = Muted, Behind = SKColors.White, Legend = Ink, C0 = Accent, C90 = FailInk };

        static float PolarSize(LuminaireBlock l) => l.IsLarge ? 230f : 126f;

        static float PolarH(LuminaireBlock l) => PolarPainter.BoxHeight(l.Polar, PolarSize(l));

        float LuminaireHeight(LuminaireBlock l)
        {
            float title = string.IsNullOrEmpty(l.Title) ? 0 : 16;
            float picture = Picture(l.ImagePath) != null ? (l.IsLarge ? 110 : 62) : 0;
            float left = LuminaireItemsHeight(l, LuminaireTextW(l)) + picture;
            return title + Math.Max(l.Polar == null ? 0 : PolarH(l) + 16, left) + 14;
        }

        float LuminaireTextW(LuminaireBlock l) => l.Polar == null ? ContentW : ContentW - PolarSize(l) - 24;

        void LayoutLuminaire(LuminaireBlock l)
        {
            float h = LuminaireHeight(l);
            _y += CurrentPage().Empty ? 0 : 6;
            // The first rows of the table after it stay with it
            EnsureSpace(h + (After(l) is TableBlock ? 40 : 0));
            float y0 = _y;
            Emit(c =>
            {
                float y = y0;
                if (!string.IsNullOrEmpty(l.Title))
                {
                    using (SKPaint p = Text(_bold, 9.8f, Ink)) c.DrawText(Fit(l.Title, p, ContentW), Margin, y + 10, p);
                    y += 16;
                }
                float textW = LuminaireTextW(l), ty = y;
                float picH = l.IsLarge ? 104 : 56;
                if (DrawPicture(c, l.ImagePath, SKRect.Create(Margin, y, textW, picH), 0f) > 0) ty += picH + 6;
                using (SKPaint k = Text(_regular, LumSize, Muted))
                using (SKPaint v = Text(_bold, LumSize, Ink))
                using (var rule = new SKPaint { Color = Rule, StrokeWidth = 0.5f })
                    foreach (var item in l.Items)
                    {
                        List<string> a = Wrap(item.Key, k, textW * 0.42f - 6), b = Wrap(item.Value, v, textW * 0.58f);
                        for (int i = 0; i < a.Count; i++) c.DrawText(a[i], Margin, ty + LumLine * (i + 1) - 3, k);
                        for (int i = 0; i < b.Count; i++) c.DrawText(b[i], Margin + textW * 0.42f, ty + LumLine * (i + 1) - 3, v);
                        ty += Math.Max(a.Count, b.Count) * LumLine + 2;
                        c.DrawLine(Margin, ty - 0.8f, Margin + textW, ty - 0.8f, rule);
                    }
                if (l.Polar != null) PolarPainter.Paint(c, l.Polar, SKRect.Create(_pageW - Margin - PolarSize(l), y, PolarSize(l), PolarH(l)), PolarInks, _regular);
            });
            _y += h;
        }

        static SKPath RingsPath(List<List<Vec2>> rings, Func<Vec2, SKPoint> P)
        {
            var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            foreach (List<Vec2> ring in rings)
            {
                if (ring.Count < 2) continue;
                path.MoveTo(P(ring[0]));
                for (int i = 1; i < ring.Count; i++) path.LineTo(P(ring[i]));
                path.Close();
            }
            return path;
        }

        // ------------------------------------------------------------------ text helpers

        static SKColor Sk(Rgba c) => new SKColor(c.R, c.G, c.B, 255);

        SKPaint Text(SKTypeface tf, float size, SKColor color) =>
            new SKPaint { Typeface = tf, TextSize = size, Color = color, IsAntialias = true, SubpixelText = true };

        /// <summary>Cuts <paramref name="text"/> with an ellipsis so it fits <paramref name="width"/>.</summary>
        static string Fit(string text, SKPaint p, float width)
        {
            if (string.IsNullOrEmpty(text) || p.MeasureText(text) <= width) return text ?? "";
            const string ell = "…";
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (p.MeasureText(text.Substring(0, mid) + ell) <= width) lo = mid; else hi = mid - 1;
            }
            return text.Substring(0, lo).TrimEnd() + ell;
        }

        /// <summary>Word-wraps <paramref name="text"/> to <paramref name="width"/>; newlines break lines, long words are split.</summary>
        static List<string> Wrap(string text, SKPaint p, float width)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) { lines.Add(""); return lines; }
            foreach (string para in text.Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (string word in para.Split(' '))
                {
                    string candidate = line.Length == 0 ? word : line + " " + word;
                    if (p.MeasureText(candidate) <= width) { line = candidate; continue; }
                    if (line.Length > 0) lines.Add(line);
                    line = word;
                    while (line.Length > 1 && p.MeasureText(line) > width)
                    {
                        int n = line.Length - 1;
                        while (n > 1 && p.MeasureText(line.Substring(0, n)) > width) n--;
                        lines.Add(line.Substring(0, n));
                        line = line.Substring(n);
                    }
                }
                lines.Add(line);
            }
            return lines;
        }
    }
}
