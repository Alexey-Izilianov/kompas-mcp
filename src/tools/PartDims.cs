using System;
using System.Collections.Generic;
using System.Globalization;
using Kompas6API5;
using Kompas6Constants3D;
using KompasAPI7;

namespace KompasMcp.Tools
{
  // Автоматические размеры чертежа детали по её геометрии: цилиндрические грани (ось, радиус,
  // отверстие или наружная поверхность) и плоские торцы. Рассчитано на детали типа тел вращения
  // с отверстиями (фланцы, крышки, втулки, колёса): соосные диаметры — на виде вдоль оси (разрезе),
  // группы одинаковых отверстий и окружность их центров — на виде, где они круглые, высоты уступов —
  // от нижнего торца.
  internal static class PartDims
  {
    const double Eps = 1e-3;

    internal class Cyl
    {
      public double[] C, Axis;    // точка на оси, единичный вектор оси
      public double R, T0, T1;    // радиус, пределы вдоль оси (параметр от C)
      public bool Hole;
    }

    // ---- анализ модели ----

    internal static void Analyze(ksPart part, out List<Cyl> cyls, out List<double[]> planes)
    {
      cyls = new List<Cyl>();
      planes = new List<double[]>();   // точка (x, y, z) и нормаль (nx, ny, nz)
      ksEntityCollection faces = (ksEntityCollection)part.EntityCollection((short)Obj3dType.o3d_face);
      for (int i = 0; i < faces.GetCount(); i++)
      {
        try
        {
          ksFaceDefinition fd = (ksFaceDefinition)((ksEntity)faces.GetByIndex(i)).GetDefinition();
          ksSurface s = (ksSurface)fd.GetSurface();
          if (s.IsCylinder()) AddCylinder(cyls, s, fd.normalOrientation);
          else if (s.IsPlane())
          {
            double u = Mid(s.GetParamUMin(), s.GetParamUMax()), v = Mid(s.GetParamVMin(), s.GetParamVMax());
            double[] p = Pt(s, u, v), n = new double[3];
            s.GetNormal(u, v, out n[0], out n[1], out n[2]);
            planes.Add(new[] { p[0], p[1], p[2], n[0], n[1], n[2] });
          }
        }
        catch (Exception e) { Log.Write("размеры: грань " + i + ": " + e.Message); }
      }
    }

    // Цилиндр по трём точкам угловой линии параметров (грань может быть половиной цилиндра);
    // отверстие — если нормаль грани (нормаль поверхности с учётом normalOrientation — наружу из
    // материала) направлена к оси.
    static void AddCylinder(List<Cyl> cyls, ksSurface s, bool sameAsSurface)
    {
      double u0 = s.GetParamUMin(), u1 = s.GetParamUMax(), v0 = s.GetParamVMin(), v1 = s.GetParamVMax();
      double um = Mid(u0, u1), vm = Mid(v0, v1);
      // угловой параметр — тот, вдоль которого точки не лежат на прямой
      bool uAngular = !Collinear(Pt(s, u0, vm), Pt(s, um, vm), Pt(s, u1 - (u1 - u0) * 0.01, vm));
      double[] a, b, c, e0, e1;   // три точки на окружности и концы образующей
      if (uAngular)
      {
        a = Pt(s, u0, vm); b = Pt(s, Mid(u0, um), vm); c = Pt(s, um, vm);
        e0 = Pt(s, um, v0); e1 = Pt(s, um, v1);
      }
      else
      {
        a = Pt(s, um, v0); b = Pt(s, um, Mid(v0, vm)); c = Pt(s, um, vm);
        e0 = Pt(s, u0, vm); e1 = Pt(s, u1, vm);
      }
      double[] center = Circumcenter(a, b, c);
      if (center == null) return;
      double[] axis = Norm(Sub(e1, e0));
      if (axis == null) return;
      double r = Len(Sub(c, center));
      double[] n = new double[3];
      s.GetNormal(um, vm, out n[0], out n[1], out n[2]);
      bool hole = Dot(n, Sub(c, center)) * (sameAsSurface ? 1 : -1) < 0;
      double t0 = Dot(Sub(e0, center), axis), t1 = Dot(Sub(e1, center), axis);

      // половинки одного цилиндра объединяются
      foreach (Cyl k in cyls)
        if (Math.Abs(k.R - r) < Eps && Parallel(k.Axis, axis) && LineDist(k.C, k.Axis, center) < Eps)
        {
          double s0 = Dot(Sub(e0, k.C), k.Axis), s1 = Dot(Sub(e1, k.C), k.Axis);
          k.T0 = Math.Min(k.T0, Math.Min(s0, s1));
          k.T1 = Math.Max(k.T1, Math.Max(s0, s1));
          return;
        }
      cyls.Add(new Cyl { C = center, Axis = axis, R = r, T0 = Math.Min(t0, t1), T1 = Math.Max(t0, t1), Hole = hole });
    }

    // ---- расстановка ----

    // axialView — вид, где ось детали лежит в плоскости листа (разрез или главный), circleView —
    // где ось перпендикулярна листу. scale — масштаб листа, topReserve — место над видом
    // (обозначение разреза), мм листа. Возвращает описания нанесённых размеров.
    // Деталь — тело вращения: наибольший цилиндр наружный, и его диаметр равен габариту поперёк оси.
    internal static Cyl MainAxis(List<Cyl> cyls)
    {
      Cyl main = null;
      foreach (Cyl c in cyls) if (main == null || c.R > main.R) main = c;
      return main != null && !main.Hole ? main : null;
    }

    // Сколько размеров встанет вокруг вида вдоль оси: разных наружных диаметров, отверстий,
    // уровней торцов — под них резервируется место при раскладке.
    internal static void Counts(List<Cyl> cyls, List<double[]> planes, Cyl main, out int outer, out int inner, out int levels)
    {
      HashSet<string> o = new HashSet<string>(), h = new HashSet<string>();
      foreach (Cyl c in cyls)
        if (Parallel(c.Axis, main.Axis) && LineDist(main.C, main.Axis, c.C) < Eps)
          (c.Hole ? h : o).Add(F(2 * c.R));
      List<double> lv = new List<double>();
      foreach (double[] pl in planes)
      {
        if (!Parallel(new[] { pl[3], pl[4], pl[5] }, main.Axis)) continue;
        double t = Dot(Sub(new[] { pl[0], pl[1], pl[2] }, main.C), main.Axis);
        if (!lv.Exists(x => Math.Abs(x - t) < Eps)) lv.Add(t);
      }
      outer = o.Count; inner = h.Count; levels = lv.Count;
    }

    // Виды берутся из перечисленных: для диаметров — первый, где ось лежит в плоскости листа
    // (разрез — первым в списке), для отверстий — первый, где ось перпендикулярна листу.
    internal static List<object> Place(ksDocument2D d, IList<IAssociationView> views, List<Cyl> cyls,
      List<double[]> planes, double scale, double topReserve)
    {
      List<object> done = new List<object>();
      Cyl main = MainAxis(cyls);
      if (main == null) return done;
      IAssociationView axialView = null, circleView = null;
      foreach (IAssociationView v in views)
      {
        double[] a2 = Sub2(ToolsAsmDrawing.Project(v, main.C[0] + main.Axis[0], main.C[1] + main.Axis[1], main.C[2] + main.Axis[2]),
                           ToolsAsmDrawing.Project(v, main.C[0], main.C[1], main.C[2]));
        double l = Math.Sqrt(a2[0] * a2[0] + a2[1] * a2[1]);
        if (axialView == null && l > 0.5) axialView = v;
        if (circleView == null && l < 0.1) circleView = v;
      }

      List<Cyl> coax = new List<Cyl>(), off = new List<Cyl>();
      foreach (Cyl c in cyls)
        if (Parallel(c.Axis, main.Axis) && LineDist(main.C, main.Axis, c.C) < Eps) coax.Add(c);
        else if (Parallel(c.Axis, main.Axis)) off.Add(c);
      if (axialView != null)
      {
        d.ksOpenView(((IView)axialView).Number);
        Axial(axialView, main, coax, planes, scale, topReserve, done);
      }
      if (circleView != null)
      {
        d.ksOpenView(((IView)circleView).Number);
        Holes(circleView, main, off, done);
      }
      return done;
    }

    static void Axial(IAssociationView view, Cyl main, List<Cyl> coax, List<double[]> planes,
      double scale, double topReserve, List<object> done)
    {
      Func<double[], double[]> pr = p => ToolsAsmDrawing.Project(view, p[0], p[1], p[2]);
      double[] a2 = Sub2(pr(Add(main.C, main.Axis)), pr(main.C));
      if (Math.Sqrt(a2[0] * a2[0] + a2[1] * a2[1]) < 0.5) return;   // ось не в плоскости вида
      bool axisVertical = Math.Abs(a2[1]) >= Math.Abs(a2[0]);
      double[] e = InPlanePerp(view, main.Axis);
      if (e == null) return;

      // габарит проекции всех соосных цилиндров
      double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
      foreach (Cyl c in coax)
        foreach (double t in new[] { c.T0, c.T1 })
          foreach (double sg in new[] { 1.0, -1.0 })
          {
            double[] q = pr(Add(Add(main.C, Mul(main.Axis, Dot(Sub(c.C, main.C), main.Axis) + t)), Mul(e, sg * c.R)));
            minX = Math.Min(minX, q[0]); maxX = Math.Max(maxX, q[0]); minY = Math.Min(minY, q[1]); maxY = Math.Max(maxY, q[1]);
          }

      // диаметры: наружные — над видом (или справа), отверстия — под видом (слева); меньшие ближе
      // к виду, чтобы выносные линии не пересекали размерные
      coax.Sort((p, q) => p.R.CompareTo(q.R));
      HashSet<string> seen = new HashSet<string>();
      int nOut = 0, nIn = 0;
      foreach (Cyl c in coax)
      {
        string key = (c.Hole ? "h" : "o") + Math.Round(2 * c.R, 2).ToString(CultureInfo.InvariantCulture);
        if (!seen.Add(key)) continue;
        double tc = Dot(Sub(c.C, main.C), main.Axis);
        // торец цилиндра, ближний к стороне размеров: наружные — «верхний», отверстия — «нижний»
        double[] endHi = Add(main.C, Mul(main.Axis, tc + c.T1)), endLo = Add(main.C, Mul(main.Axis, tc + c.T0));
        bool hiIsUp = axisVertical ? pr(endHi)[1] >= pr(endLo)[1] : pr(endHi)[0] >= pr(endLo)[0];
        double[] at = c.Hole == hiIsUp ? endLo : endHi;
        double[] p1 = pr(Add(at, Mul(e, c.R))), p2 = pr(Add(at, Mul(e, -c.R)));
        double off;
        if (axisVertical)
        {
          off = c.Hole ? -((p1[1] - minY) * scale + 10 + 8 * nIn) : (maxY - p1[1]) * scale + 10 + topReserve + 8 * nOut;
          DrawKit.Dim(Math.Min(p1[0], p2[0]), p1[1], Math.Max(p1[0], p2[0]), p2[1], false, off, true);
        }
        else
        {
          off = c.Hole ? -((p1[0] - minX) * scale + 10 + 8 * nIn) : (maxX - p1[0]) * scale + 10 + 8 * nOut;
          DrawKit.Dim(p1[0], Math.Min(p1[1], p2[1]), p2[0], Math.Max(p1[1], p2[1]), true, off, true);
        }
        if (c.Hole) nIn++; else nOut++;
        done.Add("Ø" + F(2 * c.R) + (c.Hole ? " (отверстие)" : ""));
      }

      // уровни торцов, перпендикулярных оси: общая длина — справа (сверху), уступы — от нижнего
      // (левого) торца с другой стороны
      List<double> levels = new List<double>();
      foreach (double[] pl in planes)
      {
        double[] n = { pl[3], pl[4], pl[5] };
        if (!Parallel(n, main.Axis)) continue;
        double t = Dot(Sub(new[] { pl[0], pl[1], pl[2] }, main.C), main.Axis);
        if (!levels.Exists(x => Math.Abs(x - t) < Eps)) levels.Add(t);
      }
      if (levels.Count < 2) return;
      Func<double, double> coord = t => { double[] q = pr(Add(main.C, Mul(main.Axis, t))); return axisVertical ? q[1] : q[0]; };
      levels.Sort((p, q) => coord(p).CompareTo(coord(q)));
      double c0 = coord(levels[0]), cN = coord(levels[levels.Count - 1]);
      if (axisVertical) DrawKit.Dim(maxX, c0, maxX, cN, true, 10);
      else DrawKit.Dim(c0, maxY, cN, maxY, false, 10 + topReserve);
      done.Add("длина " + F(Math.Abs(levels[levels.Count - 1] - levels[0])));
      double edge = axisVertical ? minX : minY;
      for (int i = 1; i < levels.Count - 1; i++)
      {
        double ci = coord(levels[i]);
        if (axisVertical) DrawKit.Dim(edge, c0, edge, ci, true, -(10 + 8 * (i - 1)));
        else DrawKit.Dim(c0, edge, ci, edge, false, -(10 + 8 * (i - 1)));
        done.Add("уровень " + F(Math.Abs(levels[i] - levels[0])));
      }
    }

    // Группы одинаковых отверстий вне оси: «N отв. ØX» на одном из них и диаметр окружности центров.
    static void Holes(IAssociationView view, Cyl main, List<Cyl> off, List<object> done)
    {
      Func<double[], double[]> pr = p => ToolsAsmDrawing.Project(view, p[0], p[1], p[2]);
      double[] a2 = Sub2(pr(Add(main.C, main.Axis)), pr(main.C));
      if (Math.Sqrt(a2[0] * a2[0] + a2[1] * a2[1]) > 0.1) return;   // отверстия на этом виде не круглые
      double[] centre = pr(main.C);
      Dictionary<string, List<Cyl>> groups = new Dictionary<string, List<Cyl>>();
      foreach (Cyl c in off)
      {
        if (!c.Hole) continue;
        string key = F(2 * c.R);
        if (!groups.ContainsKey(key)) groups[key] = new List<Cyl>();
        groups[key].Add(c);
      }
      int k = 0;
      foreach (KeyValuePair<string, List<Cyl>> g in groups)
      {
        // представитель — отверстие правее и выше остальных; размерная линия идёт по лучу от центра
        // детали через отверстие, полка — снаружи
        Cyl rep = g.Value[0];
        double best = double.MinValue;
        List<double> radii = new List<double>();
        foreach (Cyl c in g.Value)
        {
          double[] q = pr(c.C);
          if (q[0] + q[1] - 0.3 * k * q[0] > best) { best = q[0] + q[1] - 0.3 * k * q[0]; rep = c; }
          radii.Add(Math.Sqrt(Math.Pow(q[0] - centre[0], 2) + Math.Pow(q[1] - centre[1], 2)));
        }
        double[] rc = pr(rep.C);
        double ray = Math.Atan2(rc[1] - centre[1], rc[0] - centre[0]) * 180 / Math.PI;
        if (Math.Abs(rc[0] - centre[0]) + Math.Abs(rc[1] - centre[1]) < Eps) ray = 45;
        Tools2D.DiamDim(new Dictionary<string, object>
        {
          { "xc", rc[0] }, { "yc", rc[1] }, { "r", rep.R }, { "ang", ray }, { "textPos", 10 },
          { "prefix", g.Value.Count > 1 ? g.Value.Count + " отв. " : "" }
        });
        done.Add((g.Value.Count > 1 ? g.Value.Count + " отв. " : "") + "Ø" + g.Key);
        // окружность центров — если все отверстия группы на одном радиусе от оси
        double r0 = radii[0];
        if (g.Value.Count >= 2 && r0 > Eps && radii.TrueForAll(x => Math.Abs(x - r0) < 0.01))
        {
          Tools2D.DiamDim(new Dictionary<string, object>
            { { "xc", centre[0] }, { "yc", centre[1] }, { "r", r0 }, { "ang", 225.0 - 20 * k } });
          done.Add("Ø" + F(2 * r0) + " (окружность центров)");
        }
        k++;
      }
    }

    // ---- геометрия ----

    // Единичный вектор, перпендикулярный оси и лежащий в плоскости вида (из осей модели —
    // тот, чья проекция длиннее).
    static double[] InPlanePerp(IAssociationView view, double[] axis)
    {
      double[] best = null;
      double bestLen = 0.5;
      double[] o = ToolsAsmDrawing.Project(view, 0, 0, 0);
      foreach (double[] u in new[] { new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 } })
      {
        double[] e = Norm(Sub(u, Mul(axis, Dot(u, axis))));
        if (e == null) continue;
        double[] q = ToolsAsmDrawing.Project(view, e[0], e[1], e[2]);
        double len = Math.Sqrt(Math.Pow(q[0] - o[0], 2) + Math.Pow(q[1] - o[1], 2));
        if (len > bestLen) { bestLen = len; best = e; }
      }
      return best;
    }

    static double[] Pt(ksSurface s, double u, double v)
    {
      double[] p = new double[3];
      s.GetPoint(u, v, out p[0], out p[1], out p[2]);
      return p;
    }

    static double[] Circumcenter(double[] a, double[] b, double[] c)
    {
      double[] ab = Sub(b, a), ac = Sub(c, a), n = Cross(ab, ac);
      double n2 = Dot(n, n);
      if (n2 < 1e-12) return null;
      double[] t = Add(Mul(Cross(n, ab), Dot(ac, ac)), Mul(Cross(ac, n), Dot(ab, ab)));
      return Add(a, Mul(t, 1 / (2 * n2)));
    }

    static bool Collinear(double[] a, double[] b, double[] c)
    {
      double[] n = Cross(Sub(b, a), Sub(c, a));
      return Len(n) < 1e-6 * Math.Max(1, Len(Sub(c, a)) * Len(Sub(b, a)));
    }

    static bool Parallel(double[] a, double[] b) { return Len(Cross(a, b)) < 1e-4; }
    static double LineDist(double[] p0, double[] dir, double[] p) { return Len(Cross(Sub(p, p0), dir)); }
    static double Mid(double a, double b) { return (a + b) / 2; }
    static double[] Add(double[] a, double[] b) { return new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] }; }
    static double[] Sub(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] }; }
    static double[] Sub2(double[] a, double[] b) { return new[] { a[0] - b[0], a[1] - b[1] }; }
    static double[] Mul(double[] a, double k) { return new[] { a[0] * k, a[1] * k, a[2] * k }; }
    static double Dot(double[] a, double[] b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; }
    static double Len(double[] a) { return Math.Sqrt(Dot(a, a)); }
    static double[] Cross(double[] a, double[] b)
    {
      return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
    }
    static double[] Norm(double[] a) { double l = Len(a); return l < 1e-9 ? null : Mul(a, 1 / l); }
    static string F(double v) { return Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture); }
  }
}
