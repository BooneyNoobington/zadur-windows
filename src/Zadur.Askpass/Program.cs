using System.IO.Pipes;
using System.Text;

// Zadur's native Windows helper for GIT_ASKPASS and SSH_ASKPASS.
// Connects to the running Zadur instance over a user-only Named Pipe,
// proves possession of the one-time token, forwards the prompt, and prints the answer.
var pipeName = Environment.GetEnvironmentVariable("ZADUR_ASKPASS_PIPE");
var token = Environment.GetEnvironmentVariable("ZADUR_ASKPASS_TOKEN");
var prompt = args.Length > 0 ? args[0] : "";

if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(token))
    return 1;

try
{
    using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
    client.Connect(5000);

    var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    using var writer = new StreamWriter(client, utf8, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
    using var reader = new StreamReader(client, utf8, leaveOpen: true);

    writer.WriteLine(token);
    writer.WriteLine(prompt.Replace("\r", "").Replace("\n", " "));

    var reply = reader.ReadLine() ?? "";
    Console.OutputEncoding = utf8;
    Console.Write(reply);
    Console.Write('\n');
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.ToString());
    return 1;
}
