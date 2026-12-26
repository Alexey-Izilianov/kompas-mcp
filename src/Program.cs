using System;
using System.IO;
using System.Text;
using System.Threading;
using KompasMcp.JsonLib;
using KompasMcp.Tools;

namespace KompasMcp
{
  // Точка входа: бесконечный stdio-луп MCP. Каждый вызов — одна строка JSON на stdin,
  // ответ — одна строка JSON на stdout. Любой посторонний вывод в stdout запрещён:
  // диагностика только через Log (kompas-mcp.log).
  class Program
  {
    [STAThread]
    static int Main(string[] args)
    {
      try { Console.OutputEncoding = new UTF8Encoding(false); }
      catch (Exception e) { Log.Error("OutputEncoding", e); }
      if (HasFlag(args, "--version"))
      {
        Console.WriteLine(Rpc.ServerName + " " + Rpc.ServerVersion);
        return 0;
      }
      int md = Array.IndexOf(args, "--tools-md");
      if (md >= 0)
      {
        // справочник инструментов из реестра: docs/tools.md всегда совпадает со схемами
        string text = ToolsDoc.Markdown();
        if (md + 1 < args.Length) File.WriteAllText(args[md + 1], text, new UTF8Encoding(false));
        else Console.Write(text);
        return 0;
      }
      int atlas = Array.IndexOf(args, "--atlas-package");
      if (atlas >= 0)
      {
        // Автономная выгрузка для ATLAS: скрытый КОМПАС, пакет v2 в файл, без MCP-протокола.
        if (atlas + 1 >= args.Length)
        {
          Console.Error.WriteLine("Использование: KompasMcp.exe --atlas-package <файл.a3d> [файл.json]");
          return 2;
        }
        try
        {
          string output = atlas + 2 < args.Length ? args[atlas + 2] : Paths.Out("atlas-package.json");
          object package = ToolsAtlas.AtlasPackage(args[atlas + 1]);
          string full = Paths.Abs(output);
          File.WriteAllText(full, Json.Write(package), new UTF8Encoding(false));
          Console.WriteLine(full);
          return 0;
        }
        catch (Exception e)
        {
          Log.Error("atlas-package", e);
          Console.Error.WriteLine(e.Message);
          return 1;
        }
        finally
        {
          KompasHost.Shutdown();
        }
      }
      int batch = Array.IndexOf(args, "--atlas-batch");
      if (batch >= 0)
      {
        if (batch + 1 >= args.Length)
        {
          Console.Error.WriteLine("Использование: KompasMcp.exe --atlas-batch <верхняя.a3d> [папка]");
          return 2;
        }
        try
        {
          string outDir = batch + 2 < args.Length ? args[batch + 2] : Paths.Out("atlas-batch");
          var result = ToolsAtlas.AtlasBatch(args[batch + 1], outDir);
          Console.WriteLine(result["manifest"]);
          return 0;
        }
        catch (Exception e)
        {
          Log.Error("atlas-batch", e);
          Console.Error.WriteLine(e.Message);
          return 1;
        }
        finally
        {
          KompasHost.Shutdown();
        }
      }
      int task = Array.IndexOf(args, "--atlas-task");
      if (task >= 0)
      {
        if (task + 1 >= args.Length)
        {
          Console.Error.WriteLine("Использование: KompasMcp.exe --atlas-task <задание.json> [папка]");
          return 2;
        }
        try
        {
          string folder = task + 2 < args.Length ? args[task + 2] : null;
          Console.WriteLine(Json.Write(ToolsAtlas.AtlasTask(args[task + 1], folder)));
          return 0;
        }
        catch (Exception e)
        {
          Log.Error("atlas-task", e);
          Console.Error.WriteLine(e.Message);
          return 1;
        }
        finally
        {
          KompasHost.Shutdown();
        }
      }
      Log.Write("=== kompas-mcp " + Rpc.ServerVersion + " started, pid=" + System.Diagnostics.Process.GetCurrentProcess().Id + " ===");
      KompasHost.ConfigureFromArgs(args);
      if (HasFlag(args, "--panel")) return PanelMain();
      StdioLoop();
      KompasHost.Shutdown();
      Ui.DavinciPanel.Close();
      Log.Write("=== kompas-mcp exit ===");
      return 0;
    }

    static bool HasFlag(string[] args, string flag) { return Array.IndexOf(args, flag) >= 0; }

    // Панельный режим: процесс запущен меню «Давинчи → Панель» из КОМПАСа и stdin может
    // отсутствовать, поэтому живём, пока открыта панель, а stdio-луп крутится в фоне.
    static int PanelMain()
    {
      Log.Write("panel: flag --panel, открываю панель Давинчи");
      try
      {
        Davinci.DavinciSession.Init();
        Ui.DavinciPanel.SubmitHandler = Davinci.DavinciSession.Submit;
        Ui.DavinciPanel.AbortHandler = Davinci.DavinciSession.Abort;
        Ui.DavinciPanel.NewDialogHandler = Davinci.DavinciSession.Reset;
        Ui.DavinciPanel.ClaudeStatusProvider = Davinci.DavinciSession.CheckClaude;
        Log.Write("panel: копилот подключён (DavinciSession)");
      }
      catch (Exception e)
      {
        Log.Error("panel init", e);
        Ui.DavinciPanel.SubmitHandler = null; // эхо-режим
      }
      if (!Ui.DavinciPanel.Start())
      {
        // панель уже открыта в другом процессе — там её вывели на передний план
        Log.Write("panel: уже запущена в другом процессе, выходим");
        return 0;
      }
      Thread stdio = new Thread(StdioLoop);
      stdio.IsBackground = true;
      stdio.Start();
      Ui.DavinciPanel.WaitClosed();
      Davinci.DavinciSession.Shutdown();
      Log.Write("=== kompas-mcp exit ===");
      return 0;
    }

    static void StdioLoop()
    {
      try
      {
        using (var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
        using (var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
        {
          string line;
          while ((line = stdin.ReadLine()) != null)
          {
            line = line.Trim();
            if (line.Length == 0) continue;
            string response;
            try { response = Rpc.Handle(line); }
            catch (Exception e)
            {
              Log.Error("outer handle", e);
              response = null;
            }
            if (response != null) stdout.WriteLine(response);   // AutoFlush
          }
        }
      }
      catch (Exception e)
      {
        // в панельном режиме stdin может отсутствовать вовсе — панель не трогаем
        Log.Error("stdio loop", e);
      }
    }
  }
}