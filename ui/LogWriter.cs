using System.Text;

namespace SmfClaw.Ui;

/// <summary>Sends what the commands print to the window's log.</summary>
internal sealed class LogWriter(Action<string> append) : TextWriter
{
    public override Encoding Encoding => Encoding.UTF8;
    public override void Write(char value) => append(value.ToString());
    public override void Write(string? value) => append(value ?? "");
    public override void WriteLine(string? value) => append(value + Environment.NewLine);
}
