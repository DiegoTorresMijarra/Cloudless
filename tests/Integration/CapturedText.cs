namespace DeviceCloud.Integration.Tests;

/// <summary>A writer for captured output (<c>Console.SetOut</c>) that can be read while other threads are still writing to it.</summary>
internal sealed class CapturedText : TextWriter
{
    private readonly StringWriter written = new();
    private readonly TextWriter sink;

    public CapturedText() => sink = Synchronized(written);

    public override System.Text.Encoding Encoding => written.Encoding;

    public override void Write(char value) => sink.Write(value);
    public override void Write(char[] buffer, int index, int count) => sink.Write(buffer, index, count);
    public override void Write(string? value) => sink.Write(value);
    public override void WriteLine(string? value) => sink.WriteLine(value);

    // The synchronized wrapper locks itself on every write, so reading under the same lock sees a stable builder.
    public override string ToString()
    {
        lock (sink) return written.ToString();
    }
}
