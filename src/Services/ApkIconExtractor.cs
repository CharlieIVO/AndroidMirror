using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AndroidMirror.Services;

/// <summary>
/// Saca el ícono real de una app directamente de su APK en el teléfono, como lo hace Android:
/// AndroidManifest.xml (binario) → id del ícono → resources.arsc → archivo (PNG/WebP, ícono adaptable o vectorial).
/// Solo se extraen esos archivos (unzip -p en el teléfono), nunca el APK completo.
/// </summary>
public sealed class ApkIconExtractor
{
    private readonly AdbService _adb;
    private readonly string _serial;

    public ApkIconExtractor(AdbService adb, string serial)
    {
        _adb = adb;
        _serial = serial;
    }

    // =====================================================================
    // Lectura de bytes
    // =====================================================================
    private static int U8(byte[] d, int p) => d[p];
    private static int U16(byte[] d, int p) => d[p] | (d[p + 1] << 8);
    private static int I32(byte[] d, int p) => d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24);

    private sealed class StringPool
    {
        public string[] Strings = [];

        public static StringPool Read(byte[] d, int off)
        {
            var pool = new StringPool();
            var headerSize = U16(d, off + 2);
            var count = I32(d, off + 8);
            var flags = I32(d, off + 16);
            var stringsStart = I32(d, off + 20);
            var utf8 = (flags & 0x100) != 0;
            pool.Strings = new string[count];
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var so = off + stringsStart + I32(d, off + headerSize + i * 4);
                    pool.Strings[i] = utf8 ? ReadUtf8(d, so) : ReadUtf16(d, so);
                }
                catch { pool.Strings[i] = ""; }
            }
            return pool;
        }

        private static string ReadUtf8(byte[] d, int p)
        {
            if ((d[p] & 0x80) != 0) p++;   // longitud en UTF-16 (se ignora)
            p++;
            int len = d[p++];
            if ((len & 0x80) != 0) len = ((len & 0x7F) << 8) | d[p++];
            return Encoding.UTF8.GetString(d, p, len);
        }

        private static string ReadUtf16(byte[] d, int p)
        {
            var len = U16(d, p);
            p += 2;
            if ((len & 0x8000) != 0) { len = ((len & 0x7FFF) << 16) | U16(d, p); p += 2; }
            return Encoding.Unicode.GetString(d, p, len * 2);
        }

        public string Get(int i) => i >= 0 && i < Strings.Length ? Strings[i] : "";
    }

    // =====================================================================
    // XML binario (AndroidManifest, ícono adaptable, vectores)
    // =====================================================================
    private sealed class XNode
    {
        public string Name = "";
        public List<XAttr> Attrs = [];
        public List<XNode> Children = [];
        public XNode? Parent;

        public XAttr? Attr(string name, int resId = 0) =>
            Attrs.FirstOrDefault(a => (resId != 0 && a.ResId == resId) || a.Name == name);

        public IEnumerable<XNode> Descendants()
        {
            foreach (var c in Children)
            {
                yield return c;
                foreach (var d in c.Descendants()) yield return d;
            }
        }
    }

    private sealed class XAttr
    {
        public string Name = "";
        public int ResId;
        public int Type;   // tipo de Res_value
        public int Data;
        public string? Raw;
    }

    private static XNode? ParseXml(byte[] d)
    {
        if (d.Length < 8 || U16(d, 0) != 0x0003) return null;
        var pos = U16(d, 2);
        StringPool? sp = null;
        int[] resMap = [];
        var root = new XNode { Name = "#doc" };
        var cur = root;
        while (pos + 8 <= d.Length)
        {
            var type = U16(d, pos);
            var hs = U16(d, pos + 2);
            var size = I32(d, pos + 4);
            if (size <= 0) break;
            switch (type)
            {
                case 0x0001:
                    sp = StringPool.Read(d, pos);
                    break;
                case 0x0180:
                    resMap = new int[(size - hs) / 4];
                    for (var i = 0; i < resMap.Length; i++) resMap[i] = I32(d, pos + hs + i * 4);
                    break;
                case 0x0102:
                {
                    var ext = pos + hs;
                    var node = new XNode { Name = sp?.Get(I32(d, ext + 4)) ?? "", Parent = cur };
                    var attrStart = U16(d, ext + 8);
                    var attrSize = U16(d, ext + 10);
                    var count = U16(d, ext + 12);
                    for (var a = 0; a < count; a++)
                    {
                        var ap = ext + attrStart + a * attrSize;
                        var nameIdx = I32(d, ap + 4);
                        var raw = I32(d, ap + 8);
                        node.Attrs.Add(new XAttr
                        {
                            Name = sp?.Get(nameIdx) ?? "",
                            ResId = nameIdx >= 0 && nameIdx < resMap.Length ? resMap[nameIdx] : 0,
                            Type = U8(d, ap + 15),
                            Data = I32(d, ap + 16),
                            Raw = raw >= 0 ? sp?.Get(raw) : null,
                        });
                    }
                    cur.Children.Add(node);
                    cur = node;
                    break;
                }
                case 0x0103:
                    cur = cur.Parent ?? root;
                    break;
            }
            pos += size;
        }
        return root.Children.FirstOrDefault();
    }

    // =====================================================================
    // Tabla de recursos (resources.arsc)
    // =====================================================================
    private sealed record ResValue(int Density, int Sdk, int Type, int Data);

    private sealed class ResTable
    {
        private byte[] _d = [];
        public StringPool Values = new();
        // (paquete, tipo) → chunks de ese tipo (uno por configuración)
        private readonly Dictionary<(int Pkg, int Type), List<int>> _types = [];

        public static ResTable Parse(byte[] d)
        {
            var t = new ResTable { _d = d };
            var pos = U16(d, 2);
            while (pos + 8 <= d.Length)
            {
                var type = U16(d, pos);
                var size = I32(d, pos + 4);
                if (size <= 0) break;
                if (type == 0x0001) t.Values = StringPool.Read(d, pos);
                else if (type == 0x0200) t.ParsePackage(pos, size);
                pos += size;
            }
            return t;
        }

        private void ParsePackage(int p, int size)
        {
            var hs = U16(_d, p + 2);
            var pkgId = I32(_d, p + 8);
            var sub = p + hs;
            while (sub + 8 <= p + size)
            {
                var type = U16(_d, sub);
                var ssize = I32(_d, sub + 4);
                if (ssize <= 0) break;
                if (type == 0x0201)
                {
                    var typeId = U8(_d, sub + 8);
                    if (!_types.TryGetValue((pkgId, typeId), out var list)) _types[(pkgId, typeId)] = list = [];
                    list.Add(sub);
                }
                sub += ssize;
            }
        }

        /// <summary>Todos los valores de un recurso (uno por configuración: densidad, versión de Android…).</summary>
        public List<ResValue> Lookup(int resId)
        {
            var result = new List<ResValue>();
            var pkg = (resId >> 24) & 0xFF;
            var typeId = (resId >> 16) & 0xFF;
            var entry = resId & 0xFFFF;
            if (!_types.TryGetValue((pkg, typeId), out var chunks)) return result;
            foreach (var c in chunks)
            {
                try
                {
                    var hs = U16(_d, c + 2);
                    var flags = U8(_d, c + 9);
                    var count = I32(_d, c + 12);
                    var entriesStart = I32(_d, c + 16);
                    var config = c + 20;
                    var density = U16(_d, config + 14);
                    var sdk = U16(_d, config + 24);
                    var offsets = c + hs;
                    var offset = -1;
                    if ((flags & 0x01) != 0)   // disperso: pares (índice, offset/4)
                    {
                        for (var i = 0; i < count; i++)
                            if (U16(_d, offsets + i * 4) == entry) { offset = U16(_d, offsets + i * 4 + 2) * 4; break; }
                    }
                    else if (entry < count)
                    {
                        if ((flags & 0x02) != 0) { var o = U16(_d, offsets + entry * 2); if (o != 0xFFFF) offset = o * 4; }
                        else { var o = I32(_d, offsets + entry * 4); if (o != -1) offset = o; }
                    }
                    if (offset < 0) continue;
                    var ep = c + entriesStart + offset;
                    var eflags = U16(_d, ep + 2);
                    if ((eflags & 0x0008) != 0)   // entrada compacta (aapt2 reciente)
                        result.Add(new ResValue(density, sdk, (eflags >> 8) & 0xFF, I32(_d, ep + 4)));
                    else if ((eflags & 0x0001) == 0)
                    {
                        var esize = U16(_d, ep);
                        result.Add(new ResValue(density, sdk, U8(_d, ep + esize + 3), I32(_d, ep + esize + 4)));
                    }
                }
                catch { /* configuración dañada: se ignora */ }
            }
            return result;
        }
    }

    // =====================================================================
    // Extracción
    // =====================================================================
    private string[] _apks = [];
    private ResTable? _res;
    private readonly Dictionary<string, byte[]?> _fileCache = [];

    private static string Q(string s) => PhoneFiles.Q(s);

    private async Task<byte[]?> ReadFromApkAsync(string entry)
    {
        if (_fileCache.TryGetValue(entry, out var cached)) return cached;
        byte[]? found = null;
        foreach (var apk in _apks)   // base.apk y, si no está ahí, los "split" (densidades de pantalla)
        {
            var bytes = await _adb.ExecOutBytesAsync(_serial, $"unzip -p {Q(apk)} {Q(entry)} 2>/dev/null", 60_000);
            if (bytes.Length > 0) { found = bytes; break; }
        }
        _fileCache[entry] = found;
        return found;
    }

    /// <summary>Ícono de la app (96×96) o null si no se pudo.</summary>
    public async Task<BitmapSource?> ExtractAsync(string package, int size = 96)
    {
        var paths = await _adb.ShellAsync(_serial, $"pm path {package}", 15_000);
        _apks = paths.Output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("package:"))
            .Select(l => l[8..]).OrderBy(p => p.EndsWith("/base.apk") ? 0 : 1).ToArray();
        if (_apks.Length == 0) return null;

        var manifest = await ReadFromApkAsync("AndroidManifest.xml");
        if (manifest == null) return null;
        var app = ParseXml(manifest)?.Descendants().FirstOrDefault(n => n.Name == "application");
        var icon = app?.Attr("icon", 0x01010002);
        if (icon == null || icon.Type != 0x01 || ((icon.Data >> 24) & 0xFF) != 0x7F) return null;

        var arsc = await ReadFromApkAsync("resources.arsc");
        if (arsc == null) return null;
        _res = ResTable.Parse(arsc);

        var candidates = _res.Lookup(icon.Data);
        // 1) Ícono adaptable (como lo muestra el lanzador moderno)
        var xml = candidates.Where(c => c.Type == 0x03 && Path(c).EndsWith(".xml")).OrderByDescending(c => c.Sdk).FirstOrDefault();
        if (xml != null && await LoadDrawableXmlAsync(Path(xml), 0) is { } adaptive && adaptive.Kind == "adaptive")
        {
            var img = RenderOnUi(size, adaptive);
            if (img != null) return img;
        }
        // 2) Ícono clásico de mapa de bits (la densidad más alta)
        var raster = BestRaster(candidates);
        if (raster != null && await LoadBitmapAsync(Path(raster)) is { } bmp)
            return RenderOnUi(size, new Layer { Kind = "bitmap", Bitmap = bmp });
        // 3) Vectorial u otro XML
        if (xml != null && await LoadDrawableXmlAsync(Path(xml), 0) is { } other && other.Kind != "adaptive")
            return RenderOnUi(size, other);
        return null;
    }

    private string Path(ResValue v) => _res!.Values.Get(v.Data);

    private ResValue? BestRaster(List<ResValue> candidates) => candidates
        .Where(c => c.Type == 0x03 && Path(c) is var p && (p.EndsWith(".png") || p.EndsWith(".webp") || p.EndsWith(".jpg")))
        .OrderByDescending(c => c.Density is 0xFFFF or 0xFFFE ? 0 : (c.Density == 0 ? 160 : c.Density))
        .FirstOrDefault();

    private async Task<BitmapSource?> LoadBitmapAsync(string entry)
    {
        var bytes = await ReadFromApkAsync(entry);
        if (bytes == null) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = new MemoryStream(bytes);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }   // .9.png u otro formato no compatible
    }

    // =====================================================================
    // Capas: color, mapa de bits, vector, ícono adaptable
    // =====================================================================
    private sealed class Layer
    {
        public string Kind = "";   // color | bitmap | vector | adaptive | layers
        public Color Color;
        public BitmapSource? Bitmap;
        public Drawing? Vector;
        public double ViewportW = 108, ViewportH = 108;
        public Layer? Background, Foreground;
        public List<Layer> Items = [];
    }

    /// <summary>Resuelve una referencia de recurso a una capa dibujable.</summary>
    private async Task<Layer?> ResolveAsync(int type, int data, int depth)
    {
        if (depth > 6 || _res == null) return null;
        if (type is >= 0x1C and <= 0x1F) return new Layer { Kind = "color", Color = ToColor(data) };
        if (type != 0x01 || ((data >> 24) & 0xFF) != 0x7F) return null;
        var values = _res.Lookup(data);
        var color = values.FirstOrDefault(v => v.Type is >= 0x1C and <= 0x1F);
        if (color != null) return new Layer { Kind = "color", Color = ToColor(color.Data) };
        var reference = values.FirstOrDefault(v => v.Type == 0x01);
        if (reference != null) return await ResolveAsync(0x01, reference.Data, depth + 1);
        var raster = BestRaster(values);
        if (raster != null && await LoadBitmapAsync(Path(raster)) is { } bmp) return new Layer { Kind = "bitmap", Bitmap = bmp };
        var xml = values.Where(v => v.Type == 0x03 && Path(v).EndsWith(".xml")).OrderByDescending(v => v.Sdk).FirstOrDefault();
        return xml != null ? await LoadDrawableXmlAsync(Path(xml), depth + 1) : null;
    }

    private async Task<Layer?> LoadDrawableXmlAsync(string entry, int depth)
    {
        var bytes = await ReadFromApkAsync(entry);
        var root = bytes != null ? ParseXml(bytes) : null;
        return root == null ? null : await FromNodeAsync(root, depth);
    }

    private async Task<Layer?> FromNodeAsync(XNode n, int depth)
    {
        switch (n.Name)
        {
            case "adaptive-icon":
            {
                var layer = new Layer { Kind = "adaptive" };
                foreach (var part in n.Children)
                {
                    Layer? l = null;
                    if (part.Attr("drawable", 0x01010199) is { } a) l = await ResolveAsync(a.Type, a.Data, depth + 1);
                    else if (part.Children.FirstOrDefault() is { } inner) l = await FromNodeAsync(inner, depth + 1);
                    if (part.Name == "background") layer.Background = l;
                    else if (part.Name == "foreground") layer.Foreground = l;
                }
                return layer.Foreground != null || layer.Background != null ? layer : null;
            }
            case "vector":
                return BuildVector(n);
            case "shape":
            {
                var solid = n.Children.FirstOrDefault(c => c.Name == "solid")?.Attr("color", 0x010101a5);
                if (solid != null && await ColorOfAsync(solid) is { } c) return new Layer { Kind = "color", Color = c };
                var grad = n.Children.FirstOrDefault(c => c.Name == "gradient");
                if (grad?.Attr("startColor") is { } sc && await ColorOfAsync(sc) is { } c2) return new Layer { Kind = "color", Color = c2 };
                return null;
            }
            case "inset":
            case "bitmap":
            case "clip":
            case "scale":
            {
                var a = n.Attr("drawable", 0x01010199) ?? n.Attr("src", 0x01010119);
                if (a != null) return await ResolveAsync(a.Type, a.Data, depth + 1);
                return n.Children.FirstOrDefault() is { } inner ? await FromNodeAsync(inner, depth + 1) : null;
            }
            case "layer-list":
            {
                var layer = new Layer { Kind = "layers" };
                foreach (var item in n.Children.Where(c => c.Name == "item"))
                {
                    Layer? l = item.Attr("drawable", 0x01010199) is { } a
                        ? await ResolveAsync(a.Type, a.Data, depth + 1)
                        : item.Children.FirstOrDefault() is { } inner ? await FromNodeAsync(inner, depth + 1) : null;
                    if (l != null) layer.Items.Add(l);
                }
                return layer.Items.Count > 0 ? layer : null;
            }
            case "selector":
            {
                var item = n.Children.LastOrDefault(c => c.Name == "item");
                if (item?.Attr("drawable", 0x01010199) is { } a) return await ResolveAsync(a.Type, a.Data, depth + 1);
                return null;
            }
            case "color":
            {
                var a = n.Attr("color", 0x010101a5);
                return a != null && await ColorOfAsync(a) is { } c ? new Layer { Kind = "color", Color = c } : null;
            }
            default:
                return null;
        }
    }

    private static Color ToColor(int argb) =>
        Color.FromArgb((byte)((argb >> 24) & 0xFF), (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));

    private async Task<Color?> ColorOfAsync(XAttr a)
    {
        if (a.Type is >= 0x1C and <= 0x1F) return ToColor(a.Data);
        if (a.Type == 0x01 && await ResolveAsync(0x01, a.Data, 1) is { Kind: "color" } l) return l.Color;
        return null;
    }

    // ---- Vectores (VectorDrawable → Drawing de WPF)
    private Layer? BuildVector(XNode vector)
    {
        double F(XNode n, string name, int id, double def)
        {
            var a = n.Attr(name, id);
            if (a == null) return def;
            return a.Type switch
            {
                0x04 => BitConverter.Int32BitsToSingle(a.Data),
                0x05 => DimensionValue(a.Data),
                0x10 or 0x11 => a.Data,
                _ => double.TryParse(a.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def,
            };
        }

        var vw = F(vector, "viewportWidth", 0x01010402, 108);
        var vh = F(vector, "viewportHeight", 0x01010403, 108);
        var group = new DrawingGroup();
        AddChildren(vector, group);
        if (group.CanFreeze) group.Freeze();   // para poder usarlo desde el hilo de la interfaz
        else return null;
        return new Layer { Kind = "vector", Vector = group, ViewportW = vw, ViewportH = vh };

        void AddChildren(XNode parent, DrawingGroup target)
        {
            foreach (var c in parent.Children)
            {
                if (c.Name == "group")
                {
                    var g = new DrawingGroup();
                    var px = F(c, "pivotX", 0x010101b5, 0);
                    var py = F(c, "pivotY", 0x010101b6, 0);
                    var t = new TransformGroup();
                    t.Children.Add(new TranslateTransform(-px, -py));
                    t.Children.Add(new ScaleTransform(F(c, "scaleX", 0x01010324, 1), F(c, "scaleY", 0x01010325, 1)));
                    t.Children.Add(new RotateTransform(F(c, "rotation", 0x01010326, 0)));
                    t.Children.Add(new TranslateTransform(F(c, "translateX", 0, 0) + px, F(c, "translateY", 0, 0) + py));
                    g.Transform = t;
                    AddChildren(c, g);
                    target.Children.Add(g);
                }
                else if (c.Name == "path")
                {
                    var data = c.Attr("pathData", 0x01010405);
                    var geometry = ParsePath(data?.Raw);
                    if (geometry == null) continue;
                    if (c.Attr("fillType", 0x0101051e) is { Data: 1 } && geometry is PathGeometry pg) pg.FillRule = FillRule.EvenOdd;
                    var fill = BrushOf(c, "fillColor", 0x01010404, F(c, "fillAlpha", 0x010104cc, 1));
                    Pen? pen = null;
                    var stroke = BrushOf(c, "strokeColor", 0x01010406, F(c, "strokeAlpha", 0x010104cb, 1));
                    if (stroke != null)
                    {
                        pen = new Pen(stroke, F(c, "strokeWidth", 0x01010407, 1))
                        {
                            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
                        };
                    }
                    if (fill == null && pen == null) continue;
                    target.Children.Add(new GeometryDrawing(fill, pen, geometry));
                }
            }
        }

        Brush? BrushOf(XNode path, string name, int id, double alpha)
        {
            Brush? brush = null;
            var a = path.Attr(name, id);
            if (a != null)
            {
                Color? c = a.Type is >= 0x1C and <= 0x1F ? ToColor(a.Data)
                    : a.Type == 0x01 && _res != null ? ColorFromRes(a.Data) : null;
                if (c is { } col) brush = new SolidColorBrush(col);
            }
            else
            {
                // Degradado en línea: <aapt:attr name="android:fillColor"><gradient …>
                var grad = path.Children.FirstOrDefault(ch => ch.Name == "attr" && (ch.Attr("name")?.Raw ?? "").EndsWith(name))
                    ?.Children.FirstOrDefault(ch => ch.Name == "gradient");
                if (grad != null) brush = GradientOf(grad);
            }
            if (brush != null && alpha < 1) brush.Opacity = Math.Clamp(alpha, 0, 1);
            brush?.Freeze();
            return brush;
        }

        Brush? GradientOf(XNode g)
        {
            var stops = new GradientStopCollection();
            var items = g.Children.Where(i => i.Name == "item").ToList();
            if (items.Count > 0)
            {
                foreach (var i in items)
                    if (i.Attr("color", 0x010101a5) is { } ca && ColorOfAttrSync(ca) is { } col)
                        stops.Add(new GradientStop(col, F(i, "offset", 0x01010514, 0)));
            }
            else
            {
                if (g.Attr("startColor", 0x0101019d) is { } s && ColorOfAttrSync(s) is { } sc) stops.Add(new GradientStop(sc, 0));
                if (g.Attr("centerColor", 0x0101020b) is { } m && ColorOfAttrSync(m) is { } mc) stops.Add(new GradientStop(mc, 0.5));
                if (g.Attr("endColor", 0x0101019e) is { } e && ColorOfAttrSync(e) is { } ec) stops.Add(new GradientStop(ec, 1));
            }
            if (stops.Count == 0) return null;
            var type = g.Attr("type", 0x010101a1)?.Data ?? 0;
            if (type == 1)
            {
                var cx = F(g, "centerX", 0x010101a2, 0);
                var cy = F(g, "centerY", 0x010101a3, 0);
                var r = F(g, "gradientRadius", 0x010101a4, 10);
                return new RadialGradientBrush(stops)
                {
                    MappingMode = BrushMappingMode.Absolute, Center = new Point(cx, cy), GradientOrigin = new Point(cx, cy), RadiusX = r, RadiusY = r,
                };
            }
            return new LinearGradientBrush(stops)
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(F(g, "startX", 0x01010510, 0), F(g, "startY", 0x01010511, 0)),
                EndPoint = new Point(F(g, "endX", 0x01010512, 0), F(g, "endY", 0x01010513, 0)),
            };
        }

        Color? ColorOfAttrSync(XAttr a) =>
            a.Type is >= 0x1C and <= 0x1F ? ToColor(a.Data) : a.Type == 0x01 && _res != null ? ColorFromRes(a.Data) : null;
    }

    private Color? ColorFromRes(int resId, int depth = 0)
    {
        if (_res == null || depth > 5) return null;
        foreach (var v in _res.Lookup(resId))
        {
            if (v.Type is >= 0x1C and <= 0x1F) return ToColor(v.Data);
            if (v.Type == 0x01) return ColorFromRes(v.Data, depth + 1);
        }
        return null;
    }

    private static double DimensionValue(int data)
    {
        // Res_value TYPE_DIMENSION: mantisa de 24 bits + radix
        var mantissa = data >> 8;
        var radix = (data >> 4) & 0x3;
        double[] mult = [1.0, 1.0 / (1 << 7), 1.0 / (1 << 15), 1.0 / (1 << 23)];
        return mantissa * mult[radix];
    }

    /// <summary>pathData de Android → geometría de WPF (normaliza números pegados como "1.5.5" o "1-2").</summary>
    private static Geometry? ParsePath(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var sb = new StringBuilder();
        var cmd = ' ';
        var arg = 0;
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsLetter(c) && c is not ('e' or 'E'))
            {
                cmd = c;
                arg = 0;
                sb.Append(' ').Append(c).Append(' ');
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
            if ((cmd is 'a' or 'A') && (arg % 7 is 3 or 4) && c is '0' or '1')
            {
                sb.Append(c).Append(' ');   // banderas de arco: un solo dígito, pueden venir pegadas
                i++;
                arg++;
                continue;
            }
            var start = i;
            if (c is '+' or '-') i++;
            var dot = false;
            while (i < s.Length)
            {
                var ch = s[i];
                if (char.IsDigit(ch)) i++;
                else if (ch == '.' && !dot) { dot = true; i++; }
                else if (ch is 'e' or 'E' && i + 1 < s.Length) { i++; if (s[i] is '-' or '+') i++; }
                else break;
            }
            if (i == start) { i++; continue; }
            sb.Append(s, start, i - start).Append(' ');
            arg++;
        }
        try
        {
            var g = Geometry.Parse(sb.ToString().Trim());
            var pg = PathGeometry.CreateFromGeometry(g);
            pg.Freeze();
            return pg;
        }
        catch { return null; }
    }

    // =====================================================================
    // Dibujo final
    // =====================================================================
    /// <summary>WPF solo dibuja en un hilo con Dispatcher: el resultado se dibuja en el de la interfaz.</summary>
    private static BitmapSource? RenderOnUi(int px, Layer layer)
    {
        try { return Application.Current.Dispatcher.Invoke(() => Render(px, layer)); }
        catch { return null; }
    }

    private static BitmapSource? Render(int px, Layer layer)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            if (layer.Kind == "adaptive")
            {
                // Como el lanzador: capas de 108 dp, se ve el centro de 72 dp con esquinas redondeadas
                var s = px / 72.0;
                dc.PushTransform(new ScaleTransform(s, s));
                dc.PushTransform(new TranslateTransform(-18, -18));
                dc.PushClip(new RectangleGeometry(new Rect(18, 18, 72, 72), 18, 18));
                if (layer.Background != null) Draw(dc, layer.Background, 108);
                else dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 108, 108));
                if (layer.Foreground != null) Draw(dc, layer.Foreground, 108);
                dc.Pop(); dc.Pop(); dc.Pop();
            }
            else
            {
                Draw(dc, layer, px);
            }
        }
        var rtb = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static void Draw(DrawingContext dc, Layer l, double size)
    {
        switch (l.Kind)
        {
            case "color":
                dc.DrawRectangle(new SolidColorBrush(l.Color), null, new Rect(0, 0, size, size));
                break;
            case "bitmap" when l.Bitmap != null:
                dc.DrawImage(l.Bitmap, new Rect(0, 0, size, size));
                break;
            case "vector" when l.Vector != null:
                dc.PushTransform(new ScaleTransform(size / l.ViewportW, size / l.ViewportH));
                dc.DrawDrawing(l.Vector);
                dc.Pop();
                break;
            case "layers":
                foreach (var i in l.Items) Draw(dc, i, size);
                break;
            case "adaptive":
                if (l.Background != null) Draw(dc, l.Background, size);
                if (l.Foreground != null) Draw(dc, l.Foreground, size);
                break;
        }
    }
}
