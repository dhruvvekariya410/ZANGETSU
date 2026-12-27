using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Zangetsu.Core;
using Zangetsu.Core.Wire;

// zangetsu-cli ask "what should I do today"     ask anything
// zangetsu-cli status | history | usage         inspect
// zangetsu-cli key gemini                       store a key, read without echo and encrypted for this Windows account
// zangetsu-cli import <export file>            bring in conversations from ChatGPT, Claude or Gemini
// zangetsu-cli mcp                              serve other assistants on this PC (off until “mcp” is turned on)
// zangetsu-cli <method> name=value …            any other request the core understands
Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0) { Console.WriteLine("ZANGETSU CLI: zangetsu-cli ui [--open] [port=3737] | ask \"…\" | status | history | approve id=… | settings | settings.set key=… value=… | key gemini|google.client|google.secret|github | import-key gemini GOOGLE_API_KEY | stop (toggle SHIKAI/BANKAI) | emergency-stop (SHIKAI standby) | resume (BANKAI active) | quit"); return 0; }
if (args[0] == "mcp") return await Mcp.Serve();
if (args[0] == "ui") return await UiServer.Serve(args.Skip(1).ToArray());
using var c = new PipeClient(); try { await c.Connect(4000); } catch (Exception e) when (e is TimeoutException or IOException) { Console.Error.WriteLine("ZANGETSU isn't running."); return 2; }
try
{
    if (args[0] is "stop" or "halt-toggle" or "toggle") { var r = await c.Call("halt.toggle", new { caller = "zangetsu-cli" }); Console.WriteLine(r.Bool("halted") == true ? "SHIKAI standby: ON (halted mode). Press the same shortcut or run 'stop' again to unleash BANKAI." : "BANKAI — Tensa Zangetsu unleashed! (Full active mode ON)."); return 0; }
    if (args[0] == "emergency-stop") { await c.Call("stop", new { caller = "zangetsu-cli", reason = "emergency_stop" }); Console.WriteLine("SHIKAI standby activated (halted mode)."); return 0; }
    if (args[0] == "resume") { await c.Call("resume", new { caller = "zangetsu-cli", reason = "cli_resume" }); Console.WriteLine("BANKAI unleashed (full active mode ON)."); return 0; }
    if (args[0] == "ask") { var r = await c.Call("ask", new { text = string.Join(' ', args.Skip(1)), via = "cli" }, 600_000); Console.WriteLine(r.Str("text")); Console.Error.WriteLine($"[{r.Str("intent")}, {r.Num("ms"):0} ms{(r.Bool("deep") == true ? ", deep" : "")}{(r.Str("approval") is { } a ? ", approval " + a : "")}]"); return 0; }
    if (args[0] == "key" && args.Length > 1) { Console.Error.Write("Paste the value (it won't be shown): "); var s = new StringBuilder(); if (Console.IsInputRedirected) s.Append(Console.In.ReadLine()); else while (Console.ReadKey(true) is { Key: not ConsoleKey.Enter } x) { if (x.Key == ConsoleKey.Backspace) { if (s.Length > 0) s.Length--; } else s.Append(x.KeyChar); } await c.Call("secret.set", new { name = args[1], value = s.ToString() }); Console.WriteLine("\nSaved, protected for this OS account."); return 0; }
    if (args[0] == "import-key" && args.Length > 2) { await c.Call("secret.import", new { name = args[1], variable = args[2] }); Console.WriteLine("Saved, protected for this OS account."); return 0; }
    if (args[0] == "import" && args.Length > 1) { var r = await c.Call("chats.import", new { file = Path.GetFullPath(args[1]) }, 600_000); Console.WriteLine($"{r.Num("added")} added, {r.Num("updated")} updated, {r.Num("skipped")} unchanged or empty."); return 0; }
    var p = args.Skip(1).Select(a => a.Split('=', 2)).Where(a => a.Length == 2).ToDictionary(a => a[0], a => (object)(double.TryParse(a[1], System.Globalization.CultureInfo.InvariantCulture, out var n) && a[0] is "limit" or "hours" or "pause" or "pid" ? n : a[1]));
    Console.WriteLine(JsonSerializer.Serialize(await c.Call(args[0], p, 1_800_000), new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); return 0;
}
catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or KeyNotFoundException) { Console.Error.WriteLine(e.Message); return 1; }
