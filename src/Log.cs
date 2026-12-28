namespace Hcr2Server;

// writes to the console and to one file per day
public sealed class Log(string directory, bool packets) : IDisposable
{
    private readonly Lock _lock = new();
    private StreamWriter? _file;
    private DateTime _fileDate;

    public bool Packets => packets;

    public void Info(string message) => Write("INFO ", message);
    public void Warn(string message) => Write("WARN ", message);
    public void Error(string message) => Write("ERROR", message);

    public void Packet(string message)
    {
        if (packets) Write("PKT  ", message);
    }

    private void Write(string level, string message)
    {
        var now = DateTime.UtcNow;
        var line = $"{now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}";
        lock (_lock)
        {
            Console.WriteLine(line);
            if (_file is null || _fileDate != now.Date)
            {
                _file?.Dispose();
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"{now:yyyy-MM-dd}.log");
                _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                _fileDate = now.Date;
            }
            _file.WriteLine(line);
        }
    }

    public void Dispose()
    {
        lock (_lock) _file?.Dispose();
    }
}
