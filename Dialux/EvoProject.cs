using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LightCalcs.Domain;

namespace LightCalcs.Dialux
{
    /// <summary>A product in a DIALux project.</summary>
    public class EvoProduct
    {
        public string Manufacturer { get; set; } = "";
        public string Name { get; set; } = "";

        /// <summary>Number of the "STF placeholder n" DIALux puts in for the n-th luminaire type of an STF file; 0 for a real luminaire.</summary>
        public int Placeholder { get; set; }

        public string Title => string.Join(" ", new[] { Manufacturer, Name }.Where(t => t.Length > 0));
    }

    public class EvoLuminaire
    {
        /// <summary>Its own id, which stays when it is moved or gets another product.</summary>
        public string Id { get; set; } = "";
        /// <summary>Grows in the order things were made.</summary>
        public long Order { get; set; }
        public EvoProduct Product { get; set; }

        /// <summary>The luminaire's light, metres; the height is above the storey's floor.</summary>
        public Vec3 Light { get; set; }

        /// <summary>Direction of C0 in plan, degrees counter-clockwise from +X; null when the luminaire is tipped so far that it has none.</summary>
        public double? TurnDeg { get; set; }
    }

    public class EvoRoom
    {
        public string Name { get; set; } = "";
        /// <summary>Name of the room's section in the STF file it came from; empty for one drawn in DIALux.</summary>
        public string Section { get; set; } = "";
        public List<Vec2> Outline { get; set; } = new List<Vec2>();
        public double HeightM { get; set; }
    }

    /// <summary>
    /// The rooms and luminaires of a saved DIALux evo project (.evo). The file is only read, never written. It is a ZIP: the project is
    /// text in the STEP form (ISO 10303-21), and a second file names the members of each kind of object, so they are looked up by name and
    /// a version that adds members can still be read. Checked with projects of DIALux evo 13.2.
    /// </summary>
    public class EvoProject
    {
        public const string CheckedVersion = "13.2";

        /// <summary>Such as "13.2"; empty when the file does not say.</summary>
        public string Version { get; private set; } = "";
        public List<EvoRoom> Rooms { get; } = new List<EvoRoom>();
        public List<EvoLuminaire> Luminaires { get; } = new List<EvoLuminaire>();

        /// <summary>Reads a project. Throws <see cref="InvalidDataException"/> with words for the user when it is not one that can be read.</summary>
        public static EvoProject Read(string path)
        {
            // DIALux may have the project open
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return Read(file);
        }

        public static EvoProject Read(Stream stream)
        {
            string data, names;
            try
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
                {
                    data = Entry(zip, "ProjectData.dat");
                    names = Entry(zip, "ProjectData.xml");
                }
            }
            catch (InvalidDataException) { data = names = null; }
            if (data == null || names == null) throw new InvalidDataException("This is not a DIALux evo project.");
            try { return new Reader(data, names).Read(); }
            catch (Exception e) when (e is FormatException || e is KeyNotFoundException || e is InvalidCastException || e is ArgumentException || e is IndexOutOfRangeException || e is System.Xml.XmlException || e is OverflowException)
            {
                IO.FileLogger.Log($"Reading a DIALux project failed: {e}");
                throw new InvalidDataException("LightCalcs cannot read this DIALux project. It may be from another version than " + CheckedVersion + ".", e);
            }
        }

        static string Entry(ZipArchive zip, string name)
        {
            ZipArchiveEntry entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("ProjectData/" + name, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8, true)) return reader.ReadToEnd();
        }

        /// <summary>The room a place is in, or null.</summary>
        public EvoRoom RoomAt(double x, double y)
        {
            var p = new Vec2(x, y);
            return Rooms.Where(r => new RoomPolygon { Vertices = r.Outline }.ContainsPoint(p)).OrderBy(r => Math.Abs(RoomPolygon.SignedAreaOf(r.Outline))).FirstOrDefault();
        }

        /// <summary>A reference to another object, "#12".</summary>
        readonly struct Ref
        {
            public readonly int Id;
            public Ref(int id) { Id = id; }
        }

        sealed class Item
        {
            public string Kind;
            public List<object> Values;
        }

        /// <summary>Where a thing's own coordinates are in the project's.</summary>
        readonly struct Frame
        {
            public readonly Vec3 O, X, Y, Z;
            public Frame(Vec3 o, Vec3 x, Vec3 y, Vec3 z) { O = o; X = x; Y = y; Z = z; }
            public static Frame None => new Frame(new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 1, 0), new Vec3(0, 0, 1));
            public Vec3 Point(Vec3 p) => O + Direction(p);
            public Vec3 Direction(Vec3 d) => X * d.X + Y * d.Y + Z * d.Z;
            /// <summary>This frame, given in the coordinates of <paramref name="outer"/>, in what that one is given in.</summary>
            public Frame In(Frame outer) => new Frame(outer.Point(O), outer.Direction(X), outer.Direction(Y), outer.Direction(Z));
        }

        sealed class Reader
        {
            readonly string _text;
            readonly Dictionary<string, Dictionary<string, int>> _members = new Dictionary<string, Dictionary<string, int>>();
            readonly Dictionary<int, Item> _items = new Dictionary<int, Item>();
            readonly Dictionary<int, int> _parent = new Dictionary<int, int>();
            readonly Dictionary<int, Frame> _frames = new Dictionary<int, Frame>();
            int _at;

            public Reader(string data, string names)
            {
                _text = data;
                foreach (XElement o in XDocument.Parse(names.TrimStart('\uFEFF')).Descendants("PersistenceObject"))
                {
                    var members = new Dictionary<string, int>();
                    foreach (XElement m in o.Elements("Member")) members[(string)m.Attribute("Name") ?? ""] = (int)m.Attribute("IndexInObject");
                    _members[(string)o.Attribute("Name") ?? ""] = members;
                }
            }

            // ---------------------------------------------------------------- the text

            void Space() { while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++; }

            bool Take(char c)
            {
                Space();
                if (_at >= _text.Length || _text[_at] != c) return false;
                _at++;
                return true;
            }

            void Expect(char c) { if (!Take(c)) throw new FormatException($"'{c}' expected at {_at}."); }

            string Word()
            {
                Space();
                int from = _at;
                while (_at < _text.Length && !char.IsWhiteSpace(_text[_at]) && "(),;='".IndexOf(_text[_at]) < 0) _at++;
                if (_at == from) throw new FormatException($"A value expected at {_at}.");
                return _text.Substring(from, _at - from);
            }

            string Quoted()
            {
                var sb = new StringBuilder();
                for (_at++; ; _at++)
                {
                    if (_at >= _text.Length) throw new FormatException("A text does not end.");
                    char c = _text[_at];
                    if (c == '\'')
                    {
                        if (_at + 1 < _text.Length && _text[_at + 1] == '\'') { _at++; sb.Append('\''); continue; }
                        _at++;
                        return sb.ToString();
                    }
                    if (c == '%' && _at + 2 < _text.Length && int.TryParse(_text.Substring(_at + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                    {
                        sb.Append((char)code);
                        _at += 2;
                    }
                    else sb.Append(c);
                }
            }

            /// <summary>A text, number, word, <see cref="Ref"/>, list or <see cref="Item"/>.</summary>
            object Value()
            {
                Space();
                if (_at >= _text.Length) throw new FormatException("The project ends in the middle of an object.");
                if (_text[_at] == '\'') return Quoted();
                if (_text[_at] == '(') return List();
                string word = Word();
                if (word[0] == '#') return new Ref(int.Parse(word.Substring(1), CultureInfo.InvariantCulture));
                if (double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return number;
                Space();
                return _at < _text.Length && _text[_at] == '(' ? new Item { Kind = word, Values = List() } : (object)word;
            }

            List<object> List()
            {
                var values = new List<object>();
                Expect('(');
                while (!Take(')'))
                {
                    if (Take(',')) continue;
                    values.Add(Value());
                }
                return values;
            }

            void ReadItems()
            {
                int start = _text.IndexOf("DATA;", StringComparison.Ordinal);
                if (start < 0) throw new FormatException("No data.");
                _at = start + 5;
                while (true)
                {
                    Space();
                    if (_at >= _text.Length || _text[_at] != '#') return;            // ENDSEC
                    int id = int.Parse(Word().Substring(1), CultureInfo.InvariantCulture);
                    Expect('=');
                    if (Value() is Item item) _items[id] = item;
                    Expect(';');
                }
            }

            // ---------------------------------------------------------------- the objects

            object Get(Item item, string member) =>
                item != null && _members.TryGetValue(item.Kind, out Dictionary<string, int> members) && members.TryGetValue(member, out int k) && k < item.Values.Count ? item.Values[k] : null;

            /// <summary>The object a value refers to, or holds itself.</summary>
            Item At(object value) => value is Ref r ? (_items.TryGetValue(r.Id, out Item item) ? item : null) : value as Item;

            Item Follow(Item item, params string[] members)
            {
                foreach (string m in members) item = At(Get(item, m));
                return item;
            }

            static IEnumerable<object> Of(object value) => value as List<object> ?? Enumerable.Empty<object>();

            /// <summary>The object numbers a list refers to, "(#1, #2)" or "((#1, x), (#2, x))".</summary>
            static IEnumerable<int> Refs(object value)
            {
                foreach (object o in Of(value))
                    if (o is Ref r) yield return r.Id;
                    else if (o is List<object> pair && pair.Count > 0 && pair[0] is Ref first) yield return first.Id;
            }

            IEnumerable<KeyValuePair<int, Item>> All(string kind) => _items.Where(i => i.Value.Kind == kind);

            static string Text(object value) => value is string s && s != "$" ? s.Trim() : "";

            Item PropertySet(Item of, string kind) => Refs(Get(of, "PropertySets")).Select(i => _items.TryGetValue(i, out Item s) ? s : null).FirstOrDefault(s => s?.Kind == kind);

            static Vec3 Triple(object value)
            {
                List<double> v = Of(value).OfType<double>().ToList();
                if (v.Count != 3) throw new FormatException("Three numbers expected.");
                return new Vec3(v[0], v[1], v[2]);
            }

            Frame FrameOf(Item item, string member = "LocalCoordSys")
            {
                Item f = Follow(item, member);
                return f == null ? Frame.None : new Frame(Triple(Get(f, "Origin")), Triple(Get(f, "XAxis")), Triple(Get(f, "YAxis")), Triple(Get(f, "ZAxis")));
            }

            /// <summary>An object's coordinates in the project's, through everything it is in.</summary>
            Frame World(int id, int depth = 0)
            {
                if (_frames.TryGetValue(id, out Frame known)) return known;
                if (depth > 50) throw new FormatException("Objects are in each other.");
                Frame own = _items.TryGetValue(id, out Item item) ? FrameOf(item) : Frame.None;
                if (_parent.TryGetValue(id, out int parent)) own = own.In(World(parent, depth + 1));
                return _frames[id] = own;
            }

            double FloorOf(int id)
            {
                for (int k = 0; k < 50; k++)
                {
                    if (_items.TryGetValue(id, out Item item) && item.Kind == "Storey") return World(id).O.Z;
                    if (!_parent.TryGetValue(id, out id)) break;
                }
                return 0;
            }

            public EvoProject Read()
            {
                ReadItems();
                // The list has only the kinds the project uses: one without luminaires does not have theirs
                foreach (string needed in new[] { "Space", "CoordSys3D" })
                    if (!_members.ContainsKey(needed)) throw new FormatException($"No {needed} in the project's list of objects.");
                foreach (KeyValuePair<int, Item> r in All("RelContainedInSpatialStructure"))
                    if (Get(r.Value, "RelatingStructure") is Ref to) foreach (int i in Refs(Get(r.Value, "RelatedElements"))) _parent[i] = to.Id;
                foreach (KeyValuePair<int, Item> r in All("RelAggregates"))
                    if (Get(r.Value, "RelatingObject") is Ref to) foreach (int i in Refs(Get(r.Value, "RelatedObjects"))) _parent[i] = to.Id;

                var project = new EvoProject();
                Match version = Regex.Match(_text.Substring(0, Math.Min(_text.Length, 4000)).Replace("%2E", "."), @"DIALux \{\d+\.(\d+\.\d+)");
                if (version.Success) project.Version = version.Groups[1].Value;
                ReadRooms(project);
                ReadLuminaires(project);
                return project;
            }

            void ReadRooms(EvoProject project)
            {
                var contours = new Dictionary<int, int>();
                foreach (KeyValuePair<int, Item> r in All("RelAssociatesStoreyContourBasedSpace"))
                    if (Get(r.Value, "RelatedSpace") is Ref space && Get(r.Value, "RelatingContour") is Ref contour) contours[space.Id] = contour.Id;
                var ceilings = new Dictionary<int, double>();
                foreach (KeyValuePair<int, Item> r in All("RelAssociatesSpaceBasedSuspendedCeiling"))
                    if (Get(r.Value, "RelatingSpace") is Ref space && Get(r.Value, "RelatedSuspendedCeiling") is Ref ceiling)
                        ceilings[space.Id] = World(ceiling.Id).O.Z - FloorOf(space.Id);

                foreach (KeyValuePair<int, Item> s in All("Space").OrderBy(s => s.Key))
                {
                    var room = new EvoRoom
                    {
                        Name = Text(Get(PropertySet(s.Value, "CommonInformationPropertySet"), "ObjectName")),
                        Section = Text(Get(PropertySet(s.Value, "StfPropertySet"), "StfRoomSectionName"))
                    };
                    if (contours.TryGetValue(s.Key, out int contour))
                    {
                        Frame frame = World(contour);
                        foreach (object p in Of(Get(Follow(_items[contour], "Representation", "RepresentationData"), "Points")))
                        {
                            List<double> v = Of(p).OfType<double>().ToList();
                            if (v.Count < 2) continue;
                            Vec3 at = frame.Point(new Vec3(v[0], v[1], 0));
                            room.Outline.Add(new Vec2(at.X, at.Y));
                        }
                    }
                    if (ceilings.TryGetValue(s.Key, out double height)) room.HeightM = height;
                    else
                    {
                        int storey = s.Key;
                        while (_items.TryGetValue(storey, out Item i) && i.Kind != "Storey" && _parent.TryGetValue(storey, out int up)) storey = up;
                        if (_items.TryGetValue(storey, out Item found) && found.Kind == "Storey" && Get(Follow(found, "Representation", "RepresentationData"), "Height") is double h) room.HeightM = h;
                    }
                    project.Rooms.Add(room);
                }
            }

            void ReadLuminaires(EvoProject project)
            {
                var prototypes = new Dictionary<int, int>();
                foreach (KeyValuePair<int, Item> r in All("RelDefinesByPrototype"))
                    if (Get(r.Value, "RelatingPrototype") is Ref to) foreach (int i in Refs(Get(r.Value, "RelatedObjects"))) prototypes[i] = to.Id;
                var products = new Dictionary<int, (EvoProduct Product, Vec3 Light)>();

                foreach (KeyValuePair<int, Item> l in All("LuminaireElement").OrderBy(l => l.Key))
                {
                    int type = prototypes.TryGetValue(l.Key, out int t) ? t : -1;
                    if (!products.TryGetValue(type, out var product)) products[type] = product = (ProductOf(type), LightOf(type));
                    Frame frame = World(l.Key);
                    Vec3 light = frame.Point(product.Light);
                    project.Luminaires.Add(new EvoLuminaire
                    {
                        Id = Text(Get(l.Value, "ObjectGuid")), Order = Get(l.Value, "ObjectId") is double order ? (long)order : l.Key, Product = product.Product,
                        Light = new Vec3(light.X, light.Y, light.Z - FloorOf(l.Key)),
                        TurnDeg = Math.Sqrt(frame.X.X * frame.X.X + frame.X.Y * frame.X.Y) < 0.1 ? (double?)null : Math.Atan2(frame.X.Y, frame.X.X) * 180 / Math.PI
                    });
                }
                project.Luminaires.Sort((a, b) => a.Order.CompareTo(b.Order));
            }

            EvoProduct ProductOf(int prototype)
            {
                var product = new EvoProduct();
                if (!_items.TryGetValue(prototype, out Item item)) return product;
                Item data = Follow(PropertySet(item, "ProductDataPropertySet"), "Data");
                product.Manufacturer = Text(Get(data, "Manufacturer"));
                var texts = new Dictionary<string, string>();
                // Texts by language: (0, (('.ArticleName.', '…'), …)); 0 is the one for all
                foreach (List<object> language in Of(Of(At(Get(data, "TextContainer"))?.Values).FirstOrDefault()).OfType<List<object>>())
                    foreach (List<object> text in Of(language.Skip(1).FirstOrDefault()).OfType<List<object>>())
                        if (text.Count > 1 && text[0] is string key && Text(text[1]).Length > 0 && !texts.ContainsKey(key)) texts[key] = Text(text[1]);
                product.Name = texts.TryGetValue(".ArticleName.", out string name) ? name : texts.TryGetValue(".FileName.", out string file) ? file : Text(Get(data, "EuropeanArticleNo"));
                Match placeholder = Regex.Match(product.Name, @"^STF placeholder (\d+)$");
                if (placeholder.Success) product.Placeholder = int.Parse(placeholder.Groups[1].Value, CultureInfo.InvariantCulture);
                return product;
            }

            /// <summary>The middle of a product's light parts, in its own coordinates.</summary>
            Vec3 LightOf(int prototype)
            {
                if (!_items.TryGetValue(prototype, out Item item)) return new Vec3(0, 0, 0);
                List<Vec3> parts = Refs(Get(Follow(item, "Representation", "RepresentationData"), "Parts")).Select(i => _items.TryGetValue(i, out Item p) ? p : null)
                    .Where(p => p?.Kind == "LightEmittingPart").Select(p => FrameOf(p).O).ToList();
                return parts.Count == 0 ? new Vec3(0, 0, 0) : parts.Aggregate((a, b) => a + b) / parts.Count;
            }
        }
    }
}
