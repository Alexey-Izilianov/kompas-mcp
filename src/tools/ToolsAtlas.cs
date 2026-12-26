using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using KompasMcp.JsonLib;
using Kompas6API5;
using Kompas6Constants;

namespace KompasMcp.Tools
{
  // Мост ATLAS: пакет v2, пакетная выгрузка дерева сборок, обратное задание.
  internal static class ToolsAtlas
  {
    static readonly string[] AtlasStandard =
      { "Болт", "Винт", "Гайка", "Шайба", "Шпилька", "Штифт", "Шплинт", "Подшипник", "Кольцо" };

    class AtlasItem
    {
      public string Designation, Name, Section;
      public bool Standard;
      public int Quantity;
    }

    // Пакет v2 контракта ATLAS (docs/adr/0024 в ATLAS_ERP): только первый уровень вставок.
    // Позиции и разделы считаются как в спецификации ГОСТ 2.106: без документации,
    // сначала сборочные единицы и детали, затем стандартные изделия по наименованию.
    internal static Dictionary<string, object> AtlasPackage(string path)
    {
      if (!string.IsNullOrEmpty(path)) Tools3D.OpenPart(path);
      var doc = KompasHost.App7.ActiveDocument;
      if (doc == null || doc.DocumentType != DocumentTypeEnum.ksDocumentAssembly)
        throw new ToolException("Откройте сборку .a3d: пакет ATLAS строится только по сборке.");

      ksPart top = Tools3D.GetPart();
      string designation = "", name = "";
      try { designation = (top.marking ?? "").Trim(); } catch { }
      try { name = (top.name ?? "").Trim(); } catch { }
      if (designation.Length == 0)
        throw new ToolException("Заполните обозначение сборки в КОМПАС-3D.");

      double[] min, max;
      List<Tools3D.ComponentInfo> components = Tools3D.ComponentInfos(out min, out max);
      var byKey = new Dictionary<string, AtlasItem>();
      var list = new List<AtlasItem>();
      foreach (Tools3D.ComponentInfo c in components)
      {
        bool local = string.IsNullOrEmpty(c.File) || c.File.StartsWith(">>");
        string key = local ? "local:" + c.Name + "|" + c.File : c.File.ToLowerInvariant();
        AtlasItem item;
        if (!byKey.TryGetValue(key, out item))
        {
          string componentName = c.Name ?? "";
          bool standard = false;
          foreach (string s in AtlasStandard)
            if (componentName.StartsWith(s, StringComparison.OrdinalIgnoreCase)) { standard = true; break; }
          string section = standard ? "Стандартные изделия"
            : (!string.IsNullOrEmpty(c.File) && c.File.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)
                ? "Сборочные единицы" : "Детали");
          item = new AtlasItem
          {
            Designation = (c.Marking ?? "").Trim(),
            Name = componentName,
            Section = section,
            Standard = standard,
          };
          byKey[key] = item;
          list.Add(item);
        }
        item.Quantity++;
      }

      var ordered = new List<AtlasItem>();
      var standardItems = new List<AtlasItem>();
      foreach (AtlasItem item in list) (item.Standard ? standardItems : ordered).Add(item);
      standardItems.Sort(delegate(AtlasItem a, AtlasItem b)
      {
        return string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
      });
      ordered.AddRange(standardItems);

      var output = new List<object>();
      for (int i = 0; i < ordered.Count; i++)
      {
        AtlasItem item = ordered[i];
        output.Add(new Dictionary<string, object>
        {
          { "designation", item.Designation },
          { "name", item.Name },
          { "quantity", item.Quantity },
          { "unit", "796" },
          { "positionNo", i + 1 },
          { "specSection", item.Section },
          { "level", 1 },
        });
      }

      var documentInfo = new Dictionary<string, object>
      {
        { "designation", designation },
        { "name", name },
      };
      // Путь берём у активного документа: partPath мог остаться от предыдущей детали.
      string assemblyPath = !string.IsNullOrEmpty(path) ? Paths.Abs(path) : null;
      if (assemblyPath == null)
        try { assemblyPath = doc.PathName; } catch { }
      if (!string.IsNullOrEmpty(assemblyPath) && File.Exists(assemblyPath))
      {
        var info = new FileInfo(assemblyPath);
        documentInfo["file"] = new Dictionary<string, object>
        {
          { "name", info.Name },
          { "size", info.Length },
          { "sha256", Sha256(assemblyPath) },
        };
      }

      return new Dictionary<string, object>
      {
        { "formatVersion", 2 },
        { "packageId", Guid.NewGuid().ToString() },
        { "source", new Dictionary<string, object> { { "system", "KOMPAS-3D" } } },
        { "document", documentInfo },
        { "designation", designation },
        { "components", output },
      };
    }

    static string Sha256(string path)
    {
      using (var stream = File.OpenRead(path))
      using (var sha = SHA256.Create())
      {
        byte[] hash = sha.ComputeHash(stream);
        var sb = new StringBuilder(hash.Length * 2);
        foreach (byte b in hash) sb.Append(b.ToString("x2"));
        return sb.ToString();
      }
    }

    // Дерево сборок: ATLAS ведёт состав каждой ревизии только на первом уровне,
    // поэтому вложенные сборки выгружаются отдельными пакетами и импортируются
    // каждая в свою черновую ревизию под тем же ИИ.
    internal static Dictionary<string, object> AtlasBatch(string root, string outDir)
    {
      if (string.IsNullOrEmpty(root)) throw new ToolException("Укажите root: верхняя сборка .a3d");
      string rootPath = Paths.Abs(root);
      string directory = Paths.Abs(string.IsNullOrEmpty(outDir) ? Paths.Out("atlas-batch") : outDir);
      Directory.CreateDirectory(directory);
      var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var packages = new List<object>();
      ExportTree(rootPath, directory, visited, packages);
      var manifest = new Dictionary<string, object>
      {
        { "formatVersion", 1 },
        { "root", rootPath },
        { "packages", packages },
      };
      string manifestPath = Path.Combine(directory, "atlas-batch.json");
      File.WriteAllText(manifestPath, Json.Write(manifest), new UTF8Encoding(false));
      manifest["manifest"] = manifestPath;
      return manifest;
    }

    static void ExportTree(string path, string directory, HashSet<string> visited, List<object> packages)
    {
      string full = Paths.Abs(path);
      if (!visited.Add(full)) return;
      var entry = new Dictionary<string, object> { { "source", full } };
      try
      {
        Dictionary<string, object> package = AtlasPackage(full);
        string designation = package["designation"] as string ?? "assembly";
        string target = Path.Combine(directory, SafeName(designation) + ".json");
        for (int i = 2; File.Exists(target); i++)
          target = Path.Combine(directory, SafeName(designation) + "-" + i + ".json");
        File.WriteAllText(target, Json.Write(package), new UTF8Encoding(false));
        entry["designation"] = designation;
        entry["package"] = target;
        entry["components"] = ((List<object>)package["components"]).Count;
      }
      catch (Exception e)
      {
        entry["error"] = e.Message;
      }
      packages.Add(entry);
      List<string> nested;
      try { nested = NestedAssemblyFiles(); }
      catch (Exception e) { entry["nestedError"] = e.Message; nested = new List<string>(); }
      foreach (string child in nested) ExportTree(child, directory, visited, packages);
    }

    static List<string> NestedAssemblyFiles()
    {
      double[] min, max;
      List<Tools3D.ComponentInfo> components = Tools3D.ComponentInfos(out min, out max);
      var result = new List<string>();
      foreach (Tools3D.ComponentInfo c in components)
      {
        if (string.IsNullOrEmpty(c.File) || c.File.StartsWith(">>")) continue;
        if (!c.File.EndsWith(".a3d", StringComparison.OrdinalIgnoreCase)) continue;
        string file = Paths.Abs(c.File);
        if (File.Exists(file)) result.Add(file);
      }
      return result;
    }

    static string SafeName(string value)
    {
      var sb = new StringBuilder();
      foreach (char ch in value)
        sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 ? '_' : ch);
      string result = sb.ToString().Trim();
      if (result.Length > 100) result = result.Substring(0, 100);
      return result.Length == 0 ? "assembly" : result;
    }

    // Обратное задание ATLAS: открыть в КОМПАСе файлы, относящиеся к строкам ИИ.
    internal static Dictionary<string, object> AtlasTask(string taskPath, string folder)
    {
      if (string.IsNullOrEmpty(taskPath)) throw new ToolException("Укажите файл задания ATLAS");
      string full = Paths.Abs(taskPath);
      if (!File.Exists(full)) throw new ToolException("Файл задания не найден: " + full);
      var task = Json.Parse(File.ReadAllText(full, Encoding.UTF8)) as Dictionary<string, object>;
      if (task == null) throw new ToolException("Задание ATLAS должно быть JSON-объектом");

      string dir = string.IsNullOrEmpty(folder) ? null : Paths.Abs(folder);
      var files = new List<string>();
      var result = new Dictionary<string, object> { { "formatVersion", 1 }, { "task", full }, { "folder", dir } };
      if (task.ContainsKey("notice")) result["notice"] = task["notice"];
      if (dir != null && Directory.Exists(dir))
      {
        try
        {
          foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
          {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".a3d" || ext == ".m3d" || ext == ".cdw" || ext == ".frw" || ext == ".spw") files.Add(f);
          }
        }
        catch (Exception e) { result["searchError"] = e.Message; }
      }

      object itemsObj;
      var items = task.TryGetValue("items", out itemsObj) ? itemsObj as List<object> : null;
      var output = new List<object>();
      foreach (object value in items ?? new List<object>())
      {
        var item = value as Dictionary<string, object>;
        if (item == null) continue;
        string designation = item.ContainsKey("designation") ? Convert.ToString(item["designation"]) : "";
        string name = item.ContainsKey("name") ? Convert.ToString(item["name"]) : "";
        string key = Normalize(designation);
        if (key.Length < 4) key = Normalize(name);
        var expected = new List<string>();
        object namesObj;
        if (item.TryGetValue("files", out namesObj) && namesObj is List<object>)
          foreach (object n in (List<object>)namesObj)
          {
            string wanted = Convert.ToString(n);
            if (!string.IsNullOrEmpty(wanted)) expected.Add(wanted);
          }
        var matches = new List<string>();
        foreach (string wanted in expected)
          foreach (string f in files)
            if (Path.GetFileName(f).Equals(wanted, StringComparison.OrdinalIgnoreCase) && !matches.Contains(f)) matches.Add(f);
        if (matches.Count == 0 && key.Length >= 4)
          foreach (string f in files)
            if (Normalize(Path.GetFileNameWithoutExtension(f)).Contains(key) && !matches.Contains(f)) matches.Add(f);
        var found = new List<object>();
        var opened = new List<object>();
        var errors = new List<object>();
        foreach (string f in matches)
        {
          found.Add(f);
          try
          {
            var doc = KompasHost.App7.Documents.Open(f, false, false);
            if (doc == null) errors.Add("КОМПАС не открыл: " + f);
            else opened.Add(f);
          }
          catch (Exception e) { errors.Add(f + ": " + e.Message); }
        }
        output.Add(new Dictionary<string, object>
        {
          { "designation", designation },
          { "name", name },
          { "toRev", item.ContainsKey("toRev") ? item["toRev"] : null },
          { "expectedFiles", expected },
          { "found", found },
          { "opened", opened },
          { "errors", errors },
        });
      }
      result["items"] = output;
      return result;
    }

    static string Normalize(string value)
    {
      var sb = new StringBuilder();
      foreach (char ch in value ?? "")
        if (char.IsLetterOrDigit(ch)) sb.Append(char.ToUpperInvariant(ch));
      return sb.ToString();
    }
  }
}
