using DemoGame;

// Writes a packet log of simulated demo traffic, for the app's Settings → Developer tools → Replay.
// Usage: dotnet run --project samples/DemoGame.Simulator -- [output.jsonl] [seed] [pulls per pool]
var path = args.Length > 0 ? args[0] : "demo_packets.jsonl";
var seed = args.Length > 1 ? int.Parse(args[1]) : 7;
var pulls = args.Length > 2 ? int.Parse(args[2]) : 400;
var packets = DemoTraffic.Generate(seed, pulls);
using (var output = File.Create(path))
{
    DemoTraffic.WriteLog(output, packets);
}
Console.WriteLine($"{packets.Count} packets written to {Path.GetFullPath(path)}");
