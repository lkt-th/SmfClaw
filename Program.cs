using System.Text;
using SmfClaw;

Console.OutputEncoding = Encoding.UTF8;
// Lets Thai be typed at the prompts whatever code page the Windows console uses.
if (OperatingSystem.IsWindows() && !Console.IsInputRedirected) Console.InputEncoding = Encoding.Unicode;
// Needed for windows-874 (Thai) and other legacy code pages.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine(Options.Help);
    return 0;
}

// Ctrl+C stops the running command; at the interactive prompt it closes the app.
CancellationTokenSource? running = null;
Console.CancelKeyPress += (_, e) =>
{
    if (running is not { } cts) return;
    e.Cancel = true;
    cts.Cancel();
};
return args.Length == 0 ? await new Shell(RunAsync).RunAsync() : await RunAsync(args);

async Task<int> RunAsync(string[] command)
{
    using var cts = new CancellationTokenSource();
    running = cts;
    try { return await Commands.RunAsync(command, cts.Token, showHelp: args.Length > 0); }
    finally { running = null; }
}
