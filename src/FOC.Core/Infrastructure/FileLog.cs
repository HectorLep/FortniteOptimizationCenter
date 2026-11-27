using System.Text;

namespace FOC.Core.Infrastructure;

/// <summary>
/// Registro técnico local (un archivo por día, se conservan 14). Nunca registra contenido personal,
/// credenciales ni datos de la cuenta: solo eventos de la aplicación y errores de las sondas.
/// </summary>
public static class FileLog
{
    private static readonly Lock Gate = new();
    private static string? _dir;
    private const int KeepDays = 14;

    public static void Initialize(string directory)
    {
        lock (Gate)
        {
            _dir = directory;
            Directory.CreateDirectory(directory);
            try
            {
                foreach (var f in new DirectoryInfo(directory).GetFiles("foc-*.log").OrderByDescending(f => f.Name).Skip(KeepDays))
                    f.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static void Info(string message) => Write("INFO ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("AVISO", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        var dir = _dir;
        if (dir is null) return;
        var sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').Append(message);
        if (ex is not null) sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
        try
        {
            lock (Gate)
            {
                File.AppendAllText(Path.Combine(dir, $"foc-{DateTime.Now:yyyyMMdd}.log"), sb.AppendLine().ToString(), new UTF8Encoding(false));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
