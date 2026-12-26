using System;
using System.IO;
using System.Text;

namespace KompasMcp
{
  // Файловый лог: stdout занят протоколом, поэтому диагностика только сюда.
  public static class Log
  {
    const long MaxBytes = 10L * 1024 * 1024;

    static readonly object Gate = new object();
    static readonly UTF8Encoding encoding = new UTF8Encoding(false);
    public static readonly string Path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "kompas-mcp.log");

    public static void Write(string message)
    {
      try
      {
        lock (Gate)
        {
          // Один старый журнал: при переполнении текущий уходит в .1, новый пишется с нуля.
          var info = new FileInfo(Path);
          if (info.Exists && info.Length > MaxBytes)
          {
            string old = Path + ".1";
            if (File.Exists(old)) File.Delete(old);
            File.Move(Path, old);
          }
          File.AppendAllText(Path,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + " " + message + "\r\n",
            encoding);
        }
      }
      catch { }
    }

    public static void Error(string where, Exception e)
    {
      Write("ERROR in " + where + ": " + e);
    }
  }
}