using System.IO;

namespace FrostNote.App.Core;

/// <summary>最小日志：只写一行文本，失败绝不抛异常（日志炸掉不能连累启动）。</summary>
public static class AppLog
{
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(NoteStore.DataDir);
            File.AppendAllText(
                Path.Combine(NoteStore.DataDir, "app.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // 忽略：日志不可用不该影响主流程
        }
    }
}
