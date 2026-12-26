using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using KompasAPI7;
using Kompas6Constants;

namespace KompasMcp.Tools
{
  // Чтение чертежа КОМПАСа (.cdw/.frw) или импортируемого им файла (.dxf/.dwg) через API:
  // точные размеры (номинал, допуски, префиксы), геометрия видов, тексты, штамп, технические
  // требования. Для модели по чертежу это надёжнее распознавания картинки.
  public static class ToolsReadDrawing
  {
    const int MaxPerKind = 400;

    public static void Register()
    {
      ToolRegistry.Add("read_drawing",
        "Прочитать чертёж КОМПАСа (.cdw, .frw) или DXF/DWG через API — точно, без распознавания картинки: по каждому виду масштаб и положение, размеры (тип, номинал, текст с префиксом и допуском, точки привязки), отрезки по стилям линий, окружности (сгруппированы по диаметрам с количеством и центрами), дуги, тексты, штриховки; штамп и технические требования. Координаты — в мм вида (как у модели), масштаб вида уже учтён. Документ открывается невидимо только для чтения.",
        @"{""type"":""object"",""properties"":{
""path"":{""type"":""string"",""description"":""Файл чертежа .cdw/.frw/.dxf/.dwg""},
""geometry"":{""type"":""boolean"",""description"":""Включать отрезки и дуги (по умолчанию true); окружности и размеры выдаются всегда""}},
""required"":[""path""]}",
        a => Read(a));
    }

    static object Read(Dictionary<string, object> a)
    {
      return ReadFile(Paths.Abs(ToolRegistry.GetStr(a, "path")), ToolRegistry.GetBool(a, "geometry", true));
    }

    internal static Dictionary<string, object> ReadFile(string path, bool geometry)
    {
      if (!File.Exists(path)) throw new ToolException("Нет файла: " + path);

      IApplication app = KompasHost.App7;
      IKompasDocument2D doc = null;
      bool opened = false;
      foreach (object o in (IEnumerable)app.Documents)
      {
        IKompasDocument d = o as IKompasDocument;
        if (d != null && string.Equals(d.PathName, path, StringComparison.OrdinalIgnoreCase)) doc = d as IKompasDocument2D;
      }
      if (doc == null)
      {
        // DXF/DWG — через конвертер без диалога в .cdw во временной папке: Open показал бы окно
        // настроек импорта и завис бы в скрытом КОМПАСе
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string src = ext == ".dxf" || ext == ".dwg" ? Import(app, path) : path;
        doc = app.Documents.Open(src, false, true) as IKompasDocument2D;
        opened = doc != null;
      }
      if (doc == null) throw new ToolException("КОМПАС не открыл файл как чертёж или фрагмент: " + path);

      try
      {
        Dictionary<string, object> res = new Dictionary<string, object>();
        res["file"] = path;
        res["type"] = doc.DocumentType.ToString();
        if (doc.DocumentType == DocumentTypeEnum.ksDocumentDrawing) res["stamp"] = Stamp(doc);   // у фрагмента штампа нет
        string tech = TechDemands(doc);
        if (tech != null) res["tech"] = tech;
        List<object> views = new List<object>();
        foreach (object o in (IEnumerable)doc.ViewsAndLayersManager.Views)
        {
          IView v = o as IView;
          if (v != null) views.Add(View(v, geometry));
        }
        res["views"] = views;
        return res;
      }
      finally
      {
        if (opened)
          try { ((IKompasDocument)doc).Close(DocumentCloseOptions.kdDoNotSaveChanges); }
          catch (Exception e) { Log.Write("read_drawing: закрытие: " + e.Message); }
      }
    }

    static string Import(IApplication app, string path)
    {
      string kompasDir = Path.GetDirectoryName(Path.GetDirectoryName(
        System.Diagnostics.Process.GetProcessById(KompasHost.Pid).MainModule.FileName));
      string lib = Path.Combine(kompasDir, @"Libs\ImpExp\dwgdxfImp.rtw");
      if (!File.Exists(lib)) throw new ToolException("Нет конвертера DXF/DWG КОМПАСа: " + lib);
      string dir = Path.Combine(Path.GetTempPath(), "kompas-davinci");
      Directory.CreateDirectory(dir);
      string outFile = Path.Combine(dir, "import_" + Path.GetFileNameWithoutExtension(path) + ".cdw");
      if (File.Exists(outFile)) File.Delete(outFile);
      int rc = app.Converter[lib].Convert(path, outFile, 0, false);
      Log.Write("read_drawing: импорт " + path + " -> " + outFile + ", код " + rc);
      if (!File.Exists(outFile)) throw new ToolException("КОМПАС не смог импортировать " + path + " (код " + rc + ")");
      return outFile;
    }

    static Dictionary<string, object> View(IView v, bool geometry)
    {
      Dictionary<string, object> r = new Dictionary<string, object>
      {
        { "number", v.Number }, { "name", v.Name ?? "" }, { "scale", R(v.Scale) },
        { "x", R(v.X) }, { "y", R(v.Y) }, { "angle", R(v.Angle) }
      };
      IAssociationView av = v as IAssociationView;
      if (av != null)
        try { r["associated_model"] = av.SourceFileName; } catch { }

      ISymbols2DContainer sym = (ISymbols2DContainer)v;
      List<object> dims = new List<object>();
      foreach (object o in Items(sym.LineDimensions))
      {
        ILineDimension d = (ILineDimension)o;
        dims.Add(Dim("linear", o, new Dictionary<string, object>
          { { "p1", P(d.X1, d.Y1) }, { "p2", P(d.X2, d.Y2) }, { "orientation", d.Orientation.ToString() } }));
      }
      foreach (object o in Items(sym.DiametralDimensions))
      {
        IDiametralDimension d = (IDiametralDimension)o;
        dims.Add(Dim("diameter", o, new Dictionary<string, object> { { "center", P(d.Xc, d.Yc) }, { "r", R(d.Radius) } }));
      }
      foreach (object o in Items(sym.RadialDimensions))
      {
        IRadialDimension d = (IRadialDimension)o;
        dims.Add(Dim("radius", o, new Dictionary<string, object> { { "center", P(d.Xc, d.Yc) }, { "r", R(d.Radius) } }));
      }
      foreach (object o in Items(sym.AngleDimensions))
      {
        IAngleDimension d = (IAngleDimension)o;
        dims.Add(Dim("angle", o, new Dictionary<string, object>
          { { "center", P(d.Xc, d.Yc) }, { "angle1", R(d.Angle1) }, { "angle2", R(d.Angle2) } }));
      }
      r["dimensions"] = dims;

      IDrawingContainer dc = (IDrawingContainer)v;
      r["circles"] = Circles(dc);
      if (geometry)
      {
        List<object> segs = new List<object>();
        foreach (object o in Items(dc.LineSegments))
        {
          ILineSegment s = (ILineSegment)o;
          segs.Add(new Dictionary<string, object> { { "p1", P(s.X1, s.Y1) }, { "p2", P(s.X2, s.Y2) }, { "style", Style(s.Style) } });
        }
        r["segments"] = segs;
        List<object> arcs = new List<object>();
        foreach (object o in Items(dc.Arcs))
        {
          IArc c = (IArc)o;
          arcs.Add(new Dictionary<string, object>
          {
            { "center", P(c.Xc, c.Yc) }, { "r", R(c.Radius) }, { "angle1", R(c.Angle1) }, { "angle2", R(c.Angle2) },
            { "style", Style(c.Style) }
          });
        }
        r["arcs"] = arcs;
      }
      List<object> texts = new List<object>();
      foreach (object o in Items(dc.DrawingTexts))
      {
        IDrawingText t = (IDrawingText)o;
        string s = Clean(((IText)t).Str);
        if (!string.IsNullOrEmpty(s)) texts.Add(new Dictionary<string, object> { { "at", P(t.X, t.Y) }, { "text", s } });
      }
      r["texts"] = texts;
      r["hatches"] = Count(dc.Hatches);
      return r;
    }

    // Окружности, сгруппированные по диаметру: количество и центры — так видно «6 отв. Ø16».
    static List<object> Circles(IDrawingContainer dc)
    {
      Dictionary<string, Dictionary<string, object>> groups = new Dictionary<string, Dictionary<string, object>>();
      List<object> order = new List<object>();
      foreach (object o in Items(dc.Circles))
      {
        ICircle c = (ICircle)o;
        string style = Style(c.Style);
        string key = R(2 * c.Radius) + "|" + style;
        Dictionary<string, object> g;
        if (!groups.TryGetValue(key, out g))
        {
          g = new Dictionary<string, object> { { "d", R(2 * c.Radius) }, { "style", style }, { "count", 0 }, { "centers", new List<object>() } };
          groups[key] = g;
          order.Add(g);
        }
        g["count"] = (int)g["count"] + 1;
        ((List<object>)g["centers"]).Add(P(c.Xc, c.Yc));
      }
      return order;
    }

    static Dictionary<string, object> Dim(string kind, object dim, Dictionary<string, object> geo)
    {
      Dictionary<string, object> r = new Dictionary<string, object> { { "kind", kind } };
      try
      {
        IDimensionText t = (IDimensionText)dim;
        r["value"] = R(t.NominalValue);
        string sign = t.Sign == 1 ? "Ø" : t.Sign == 3 ? "R" : "";
        string text = Str(t.Prefix) + sign + Str(t.NominalText) + Str(t.Suffix);
        if (t.ToleranceOn) text += " " + t.Tolerance;
        if (t.DeviationOn) text += " (" + Str(t.HighDeviation) + "/" + Str(t.LowDeviation) + ")";
        r["text"] = text.Trim();
      }
      catch (Exception e) { r["text_error"] = e.Message; }
      foreach (KeyValuePair<string, object> kv in geo) r[kv.Key] = kv.Value;
      return r;
    }

    static Dictionary<string, object> Stamp(IKompasDocument2D doc)
    {
      Dictionary<string, object> r = new Dictionary<string, object>();
      try
      {
        IStamp st = (IStamp)((ILayoutSheet)doc.LayoutSheets.ItemByNumber[1]).Stamp;
        string name = st.Text[Tools2D.StampName].Str, des = st.Text[Tools2D.StampDesignation].Str;
        string mat = st.Text[3].Str, scale = st.Text[6].Str;
        if (!string.IsNullOrEmpty(name)) r["name"] = name;
        if (!string.IsNullOrEmpty(des)) r["designation"] = des;
        if (!string.IsNullOrEmpty(mat)) r["material"] = mat;
        if (!string.IsNullOrEmpty(scale)) r["scale"] = scale;
      }
      catch (Exception e) { r["error"] = e.Message; }
      return r;
    }

    static string TechDemands(IKompasDocument2D doc)
    {
      try
      {
        IDrawingDocument dd = doc as IDrawingDocument;
        if (dd == null || !dd.TechnicalDemand.IsCreated) return null;
        string s = dd.TechnicalDemand.Text.Str;
        return string.IsNullOrEmpty(s) ? null : s;
      }
      catch { return null; }
    }

    // Элементы COM-коллекции (не больше MaxPerKind — защита от огромных чертежей).
    static IEnumerable<object> Items(object coll)
    {
      IEnumerable e = coll as IEnumerable;
      if (e == null) yield break;
      int n = 0;
      foreach (object o in e)
      {
        if (++n > MaxPerKind) yield break;
        yield return o;
      }
    }

    static int Count(object coll)
    {
      int n = 0;
      foreach (object o in Items(coll)) n++;
      return n;
    }

    // Строка текста размера: префикс и суффикс — ITextLine, номинал и отклонения — IText
    // Текст без служебной разметки ссылок КОМПАСа: «^(#1~А)1;…;5~» → «А».
    static string Clean(string s)
    {
      if (string.IsNullOrEmpty(s)) return s;
      s = System.Text.RegularExpressions.Regex.Replace(s, @"\^\(#\d+~", "");
      s = System.Text.RegularExpressions.Regex.Replace(s, @"\)\d+;[\d.]+;\d+~", "");
      return s.Trim();
    }

    static string Str(object o)
    {
      try
      {
        IText t = o as IText;
        if (t != null) return Clean(t.Str) ?? "";
        ITextLine l = o as ITextLine;
        return l != null ? Clean(l.Str) ?? "" : "";
      }
      catch { return ""; }
    }

    // Стиль линии КОМПАСа: 1 основная, 2 тонкая, 3 осевая, 4 штриховая (невидимый контур).
    static string Style(int s)
    {
      switch (s)
      {
        case 1: return "основная";
        case 2: return "тонкая";
        case 3: return "осевая";
        case 4: return "штриховая";
        default: return "стиль " + s;
      }
    }

    static double R(double v) { return Math.Round(v, 3); }
    static List<object> P(double x, double y) { return new List<object> { R(x), R(y) }; }
  }
}
