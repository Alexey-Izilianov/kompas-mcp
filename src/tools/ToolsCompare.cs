using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Kompas6API5;

namespace KompasMcp.Tools
{
  // Сверка 3D-детали с чертежом: каждый размер чертежа ищется среди размеров модели (диаметры
  // и радиусы цилиндров, окружности центров отверстий, расстояния между параллельными гранями,
  // габариты), группы отверстий сравниваются по количеству. Самоконтроль после «модели по чертежу».
  public static class ToolsCompare
  {
    const double Tol = 0.05;

    public static void Register()
    {
      ToolRegistry.Add("compare_with_drawing",
        "Сверить 3D-деталь с чертежом (.cdw/.frw/.dxf/.dwg): каждый размер чертежа ищется в геометрии модели (диаметры и радиусы цилиндров, окружности центров отверстий, расстояния между параллельными гранями, габариты), отверстия сравниваются по диаметру и количеству (окружности на виде и «N отв.» в размерах). Ответ: совпавшие размеры, размеры чертежа, которых нет в модели, расхождения в отверстиях. Вызывать после построения модели по чертежу.",
        @"{""type"":""object"",""properties"":{
""drawing"":{""type"":""string"",""description"":""Файл чертежа""},
""part"":{""type"":""string"",""description"":""Деталь .m3d (по умолчанию — текущая)""}},
""required"":[""drawing""]}",
        a => Compare(a));
    }

    class Feature { public string Kind, Text; public double Value; }

    static object Compare(Dictionary<string, object> a)
    {
      string partPath = ToolRegistry.GetStr(a, "part", null);
      if (partPath != null) Tools3D.OpenPart(Paths.Abs(partPath));
      ksPart part = Tools3D.GetPart();
      List<PartDims.Cyl> cyls;
      List<double[]> planes;
      PartDims.Analyze(part, out cyls, out planes);
      List<Feature> model = ModelFeatures(part, cyls, planes);
      Dictionary<string, int> modelHoles = ModelHoles(cyls);

      Dictionary<string, object> drawing = ToolsReadDrawing.ReadFile(Paths.Abs(ToolRegistry.GetStr(a, "drawing")), false);
      List<object> matched = new List<object>(), missing = new List<object>(), skipped = new List<object>();
      Dictionary<string, int> drawingHoles = new Dictionary<string, int>();
      foreach (object vo in (List<object>)drawing["views"])
      {
        Dictionary<string, object> v = (Dictionary<string, object>)vo;
        foreach (object co in (List<object>)v["circles"])
        {
          Dictionary<string, object> c = (Dictionary<string, object>)co;
          if ((string)c["style"] != "основная") continue;
          string key = F(Convert.ToDouble(c["d"]));
          int n = Convert.ToInt32(c["count"]);
          if (!drawingHoles.ContainsKey(key) || drawingHoles[key] < n) drawingHoles[key] = n;
        }
        foreach (object dobj in (List<object>)v["dimensions"])
        {
          Dictionary<string, object> d = (Dictionary<string, object>)dobj;
          string kind = (string)d["kind"];
          string text = d.ContainsKey("text") ? (string)d["text"] : "";
          if (kind == "angle" || !d.ContainsKey("value")) { skipped.Add(text); continue; }
          double value = Convert.ToDouble(d["value"]);
          string want = kind == "diameter" || text.Contains("Ø") ? "diameter" : kind == "radius" ? "radius" : "length";
          Feature hit = model.Find(m => m.Kind == want && Math.Abs(m.Value - value) <= Tol);
          Dictionary<string, object> row = new Dictionary<string, object> { { "text", text }, { "value", value } };
          if (hit != null) { row["model"] = hit.Text; matched.Add(row); }
          else missing.Add(row);
          // «6 отв. Ø16» — количество из текста размера
          Match m6 = Regex.Match(text, @"(\d+)\s*отв");
          if (m6.Success && want == "diameter")
          {
            int n = int.Parse(m6.Groups[1].Value);
            string key = F(value);
            if (!drawingHoles.ContainsKey(key) || drawingHoles[key] < n) drawingHoles[key] = n;
          }
        }
      }

      // отверстия: в чертеже окружность Ø есть и в модели есть отверстия того же диаметра
      List<object> holes = new List<object>();
      int badHoles = 0;
      foreach (KeyValuePair<string, int> mh in modelHoles)
      {
        int dn;
        drawingHoles.TryGetValue(mh.Key, out dn);
        bool ok = dn == mh.Value;
        if (!ok) badHoles++;
        holes.Add(new Dictionary<string, object>
        {
          { "d", mh.Key }, { "model", mh.Value }, { "drawing", dn }, { "ok", ok }
        });
      }

      int bad = missing.Count + badHoles;
      return new Dictionary<string, object>
      {
        { "verdict", bad == 0 ? "модель соответствует чертежу" : "расхождений: " + bad },
        { "not_in_model", missing }, { "holes", holes }, { "matched", matched },
        { "not_checked", skipped }
      };
    }

    // Размеры модели: диаметры и радиусы цилиндров, окружности центров отверстий вокруг оси,
    // расстояния между параллельными плоскими гранями, габариты.
    static List<Feature> ModelFeatures(ksPart part, List<PartDims.Cyl> cyls, List<double[]> planes)
    {
      List<Feature> res = new List<Feature>();
      foreach (PartDims.Cyl c in cyls)
      {
        res.Add(new Feature { Kind = "diameter", Value = 2 * c.R, Text = "Ø" + F(2 * c.R) + (c.Hole ? " отверстие" : "") });
        res.Add(new Feature { Kind = "radius", Value = c.R, Text = "R" + F(c.R) });
      }
      PartDims.Cyl main = PartDims.MainAxis(cyls);
      if (main != null)
        foreach (PartDims.Cyl c in cyls)
        {
          double dist = Len(Cross(Sub(c.C, main.C), main.Axis));
          if (c.Hole && dist > 1e-3)
            res.Add(new Feature { Kind = "diameter", Value = 2 * dist, Text = "Ø" + F(2 * dist) + " окружность центров" });
        }
      // плоскости группируются по направлению нормали; размеры — попарные расстояния
      for (int i = 0; i < planes.Count; i++)
        for (int j = i + 1; j < planes.Count; j++)
        {
          double[] n = { planes[i][3], planes[i][4], planes[i][5] }, m = { planes[j][3], planes[j][4], planes[j][5] };
          if (Len(Cross(n, m)) > 1e-4) continue;
          double dist = Math.Abs(Dot(Sub(new[] { planes[j][0], planes[j][1], planes[j][2] },
                                         new[] { planes[i][0], planes[i][1], planes[i][2] }), n));
          if (dist > 1e-3) res.Add(new Feature { Kind = "length", Value = dist, Text = "расстояние между гранями " + F(dist) });
        }
      double x1, y1, z1, x2, y2, z2;
      part.GetGabarit(false, false, out x1, out y1, out z1, out x2, out y2, out z2);
      foreach (double g in new[] { x2 - x1, y2 - y1, z2 - z1 })
        res.Add(new Feature { Kind = "length", Value = g, Text = "габарит " + F(g) });
      // диаметр, проставленный линейным размером без знака Ø, тоже засчитывается как длина
      foreach (PartDims.Cyl c in cyls)
        res.Add(new Feature { Kind = "length", Value = 2 * c.R, Text = "Ø" + F(2 * c.R) + " (линейным размером)" });
      return res;
    }

    // Отверстия вне оси детали, сгруппированные по диаметру.
    static Dictionary<string, int> ModelHoles(List<PartDims.Cyl> cyls)
    {
      PartDims.Cyl main = PartDims.MainAxis(cyls);
      Dictionary<string, int> res = new Dictionary<string, int>();
      foreach (PartDims.Cyl c in cyls)
      {
        if (!c.Hole) continue;
        if (main != null && Len(Cross(Sub(c.C, main.C), main.Axis)) < 1e-3) continue;   // соосное — не «отверстие группы»
        string key = F(2 * c.R);
        res[key] = res.ContainsKey(key) ? res[key] + 1 : 1;
      }
      return res;
    }

    static double[] Sub(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
    static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
    static double Len(double[] a) { return Math.Sqrt(Dot(a, a)); }
    static double[] Cross(double[] a, double[] b)
    {
      return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
    }
    static string F(double v) { return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture); }
  }
}
