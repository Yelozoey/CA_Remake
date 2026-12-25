using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AuthorityFishNet
{
    // Portable console host for the production simulation and its recorded inputs.
    internal static class Lab
    {
        private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Records");

        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                switch (args)
                {
                    case []:
                        Console.WriteLine("01  规则与边界");
                        Program.RunSuite();
                        Console.WriteLine("\n02  同一条抖动轨迹");
                        Console.Write(PlaybackTests.Run());
                        Console.WriteLine("\n03  服务端实际记录");
                        VerifyAll();
                        Show(Path.Combine(Folder, "workshop.log"), concise: true);
                        Console.WriteLine("\n04  在内存副本里注入三种错误");
                        NegativeControls();
                        break;
                    case ["--clock"]:
                        Console.Write(PlaybackTests.Run());
                        break;
                    case ["--steps"]:
                        Show(Path.Combine(Folder, "workshop.log"), concise: false);
                        break;
                    case ["--steps", var file]:
                        Show(file, concise: false);
                        break;
                    case ["--replay", var path]:
                        Replay.Verify(path);
                        break;
                    case ["--negative"]:
                        NegativeControls();
                        break;
                    default:
                        Console.Error.WriteLine("Usage: dotnet run -c Release -- [--steps [file] | --clock | --replay file | --negative]");
                        return 2;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        private static void VerifyAll()
        {
            var files = Directory.GetFiles(Folder, "*.log");
            var expected = File.ReadLines(Path.Combine(Folder, "replay.csv")).Skip(1)
                .Select(line => line.Split(',')).ToDictionary(row => row[0], row => int.Parse(row[1]));
            expected.Add("workshop", int.Parse(File.ReadAllText(Path.Combine(Folder, "workshop.rows"))));
            if (files.Length != expected.Count) throw new InvalidDataException("Unexpected number of logs.");
            int total = 0;
            foreach (var file in files.OrderBy(x => x, StringComparer.Ordinal))
            {
                int read = Replay.Read(File.ReadLines(file));
                if (read != expected[Path.GetFileNameWithoutExtension(file)])
                    throw new InvalidDataException("Record count mismatch in " + Path.GetFileName(file));
                total += read;
            }
            Console.WriteLine($"Offline replay PASS logs={files.Length} rows={total}");
        }

        private static void Show(string file, bool concise)
        {
            Console.WriteLine("actor   tick  operation    slot  version   phase       ready     ammo   accepted");
            var prior = new Dictionary<int, EquipmentPhase>();
            Replay.Read(File.ReadLines(file), onState: (id, tick, op, state) =>
            {
                bool wasReloading = prior.TryGetValue(id, out var old) && old == EquipmentPhase.Reloading;
                prior[id] = state.Phase;
                if (concise && !wasReloading && op != "offer" && op != "reload") return;
                string label = wasReloading && op == "select" && state.Phase == EquipmentPhase.Drawing ? "cancel" :
                    wasReloading && op == "advance" && state.Phase == EquipmentPhase.Ready ? "transfer" : op;
                Console.WriteLine($"{id,5} {tick,6}  {label,-12} {state.Slot,4} {state.Revision,8}   {state.Phase,-11} " +
                    $"{state.ReadyAt,5}   {state.Clip,3}/{state.Reserve,-3} {state.ShotCount,7}");
            });
        }

        private static void NegativeControls()
        {
            var raw = File.ReadAllLines(Path.Combine(Folder, "workshop.log"));
            Replay.Read(raw);
            int i = Array.FindIndex(raw, s => s.Contains(",offer,") && s.Contains("Accepted|") && s.Contains(",29,60,"));
            if (i < 0 || i + 1 >= raw.Length) throw new InvalidDataException("The first accepted request is missing.");
            void Expect(string type, int row, Action<List<string>> alter)
            {
                var copy = new List<string>(raw);
                alter(copy);
                try { Replay.Read(copy); }
                catch (InvalidDataException e) when (e.Message.StartsWith($"Replay divergence line={row} row={row} ", StringComparison.Ordinal))
                {
                    Console.WriteLine($"Negative control PASS type={type} firstDivergence={row}");
                    return;
                }
                throw new InvalidDataException($"Unexpected success for {type}");
            }
            Expect("inventory", i + 1, xs => xs[i] = xs[i].Replace(",29,60,", ",28,60,"));
            Expect("duplicate", i + 2, xs => xs.Insert(i + 1, raw[i]));
            Expect("missing", i + 1, xs => xs.RemoveAt(i));
        }
    }
}
