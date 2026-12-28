using System.Text.Json;
using Laia.Server.TrafficCore;

// LaiaFlightTest <job.json>: flies every case in the job with this build's traffic logic and prints the summary.
if (args.Length < 1 || !File.Exists(args[0])) { Console.Error.WriteLine("usage: LaiaFlightTest <job.json>"); return 2; }
var job = JsonSerializer.Deserialize<FlightTestJob>(File.ReadAllText(args[0]), FlightTestJob.Json);
if (job is null) { Console.Error.WriteLine("the job couldn't be read"); return 2; }
foreach (var line in job.Run()) Console.WriteLine(line);
return 0;
