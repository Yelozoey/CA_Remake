using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AuthorityFishNet
{
    internal static class Replay
    {
        internal const string Prefix = "[CA Rules/1] ";
        private sealed class Actor
        {
            internal readonly BattleLoadout Inventory;
            internal readonly uint Rate;
            internal int Sequence;
            internal uint Tick;
            internal Actor(uint rate)
            {
                Rate = rate;
                Inventory = new BattleLoadout(rate);
            }
        }

        internal static void Verify(string path) => Read(File.ReadLines(path), print: true);

        internal static int Read(IEnumerable<string> records, bool print = false,
            Action<int, uint, string, BattleLoadout> onState = null)
        {
            var actors = new Dictionary<int, Actor>();
            int total = 0, accepted = 0, waiting = 0, lives = 0, line = 0;
            foreach (string raw in records)
            {
                line++;
                if (!raw.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                try
                {
                    string[] pair = raw.Substring(Prefix.Length).Split('|');
                    if (pair.Length != 2) throw new InvalidDataException("Missing state.");
                    string[] fields = pair[0].Split(',');
                    if (fields.Length != 10) throw new InvalidDataException("Bad frame format.");
                    int Int(int index) => int.Parse(fields[index], CultureInfo.InvariantCulture);
                    uint UInt(int index) => uint.Parse(fields[index], CultureInfo.InvariantCulture);
                    int id = Int(0), ordinal = Int(1);
                    uint rate = UInt(2), tick = UInt(3);
                    string op = fields[4];
                    if (ordinal == 1 && op == "spawn") actors[id] = new Actor(rate);
                    if (!actors.TryGetValue(id, out var actor) || ++actor.Sequence != ordinal || actor.Rate != rate)
                        throw new InvalidDataException("Missing, reordered or duplicate command.");
                    if (ordinal > 1 && unchecked((int)(tick - actor.Tick)) < 0)
                        throw new InvalidDataException("Simulation clock went backwards.");
                    actor.Tick = tick;
                    var state = actor.Inventory;
                    var result = ActionDecision.None;
                    switch (op)
                    {
                        case "spawn": state.Spawn(Int(5), tick); lives++; break;
                        case "stop": state.Deactivate(); break;
                        case "advance": state.Advance(tick); break;
                        case "select": result = state.Select(Int(5), UInt(7), Int(8), tick); break;
                        case "reload": result = state.BeginReload(Int(5), UInt(6), UInt(7), tick); break;
                        case "offer":
                            result = state.Offer(Int(5), UInt(6), UInt(7), tick, Int(8) == 1);
                            if (result == ActionDecision.Deferred) waiting++;
                            break;
                        case "commit":
                            result = state.CommitBuffered(tick) ? ActionDecision.Accepted : ActionDecision.Busy;
                            break;
                        default: throw new InvalidDataException($"Unknown command {op}");
                    }
                    if ((op == "offer" || op == "commit") && result == ActionDecision.Accepted) accepted++;
                    string computed = state.TraceState();
                    if (result.ToString() != fields[9] || computed != pair[1])
                        throw new InvalidDataException($"actor={id} tick={tick} op={op} expected {fields[9]}|{pair[1]} actual {result}|{computed}");
                    onState?.Invoke(id, tick, op, state);
                    total++;
                }
                catch (Exception e)
                {
                    throw new InvalidDataException($"Replay divergence line={line} row={total + 1} {e.Message}", e);
                }
            }
            if (total == 0) throw new InvalidDataException("No supported rule records.");
            if (print) Console.WriteLine($"Replay PASS rows={total} actors={actors.Count} lives={lives} accepted={accepted} deferred={waiting}");
            return total;
        }
    }
}
