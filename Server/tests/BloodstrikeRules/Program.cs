using System;

namespace AuthorityFishNet
{
    internal static class Program
    {
        private static int passed;
        private static void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static void Run(string name, Action test)
        {
            test();
            Console.WriteLine("PASS " + name);
            passed++;
        }

        private static BattleLoadout Start(uint now = 0)
        {
            var state = new BattleLoadout(30);
            state.Spawn(1, now);
            return state;
        }

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0) RunSuite();
                else if (args.Length == 2 && args[0] == "--replay") Replay.Verify(args[1]);
                else throw new ArgumentException("Expected --replay <server.log>");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        internal static void RunSuite()
        {
            Run("first draw and exact boundaries", () =>
            {
                var a = Start();
                Check(a.ReadyAt == 7 && a.Phase == EquipmentPhase.Drawing, "initial draw");
                Check(a.Offer(1, 0, 1, 2, true) == ActionDecision.Busy && a.Clip == 30, "too early");
                a.Advance(7);
                Check(a.Offer(1, 0, 2, 7, true) == ActionDecision.Accepted && a.ReadyAt == 11, "first tick");
                Check(a.Offer(1, 0, 2, 11, true) == ActionDecision.Duplicate, "repeated request");
                Check(a.Offer(1, 0, 1, 12, true) == ActionDecision.Duplicate, "older request");
                Check(a.ShotCount == 1 && a.Clip == 29 && a.Resolved == 2, "duplicate cost");
            });
            Run("bounded input buffer never shortens the interval", () =>
            {
                var a = Start();
                a.Offer(1, 0, 1, 7, true);
                Check(a.Offer(1, 0, 2, 8, true) == ActionDecision.Deferred, "expected queued command");
                Check(a.Offer(1, 0, 3, 9, true) == ActionDecision.Busy, "second queued command");
                Check(!a.CommitBuffered(10) && a.Clip == 29 && a.Pending == 2, "early consume");
                a.Advance(11);
                Check(a.CommitBuffered(11) && !a.CommitBuffered(11), "single use");
                Check(a.Clip == 28 && a.ShotCount == 2 && a.Resolved == 3, "receipt");
                Check(a.Offer(1, 0, 4, 14, true) == ActionDecision.Deferred, "queue before stall");
                Check(!a.CommitBuffered(19) && a.Clip == 28 && a.Pending == 0, "stale buffered action");
            });
            Run("reliable selection invalidates old commands including A-B-A", () =>
            {
                var a = Start();
                a.Offer(1, 0, 1, 6, true);
                Check(a.Select(1, 1, 12, 7) == ActionDecision.Accepted && a.Pending == 0, "switch buffer");
                Check(a.Select(1, 1, 11, 8) == ActionDecision.Duplicate, "selection duplicate");
                Check(a.Select(1, 2, 11, 9) == ActionDecision.Accepted, "switch back");
                Check(a.Offer(1, 0, 2, 19, true) == ActionDecision.ChangedSlot && a.Clip == 30, "old slot fire");
                Check(a.BeginReload(1, 0, 1, 20) == ActionDecision.ChangedSlot, "old slot reload");
                Check(a.Select(1, 3, -1, 21) == ActionDecision.Invalid && a.Revision == 2, "invalid slot");
            });
            Run("reload transfers once and never duplicates", () =>
            {
                var a = Start();
                Check(a.BeginReload(1,0,1,7) == ActionDecision.Full, "reload full");
                a.Offer(1,0,1,7,true);
                Check(a.BeginReload(1,0,2,8) == ActionDecision.Accepted, "reload");
                Check(a.ReadyAt == 105 && a.BeginReload(1,0,3,10) == ActionDecision.Busy, "reload deadline");
                Check(a.Offer(1,0,2,104,true) == ActionDecision.Busy, "reload conflict");
                Check(!a.Advance(104) && a.Clip == 29 && a.Reserve == 60, "early refill");
                Check(a.Advance(105) && !a.Advance(106) && a.Clip == 30 && a.Reserve == 59, "reload count");
                a.Offer(1,0,3,107,true);
                Check(a.BeginReload(1,0,2,108) == ActionDecision.Duplicate, "delayed reload duplicate");
            });
            Run("partial stock, empty and exhausted reserve", () =>
            {
                var a = Start();
                uint sequence = 0;
                uint tick = 7;
                for (uint round = 0; round < 3; round++)
                {
                    for (int k = 0; k < 30; k++, tick += 4)
                        Check(a.Offer(1,0,++sequence,tick,true) == ActionDecision.Accepted, "consume");
                    Check(a.Offer(1,0,++sequence,tick,true) == ActionDecision.Empty, "empty");
                    var result = a.BeginReload(1,0,round+1,tick);
                    if (round == 2) Check(result == ActionDecision.NoReserve, "empty reserve");
                    else { tick += 97; Check(a.Advance(tick), "reload transfer"); }
                }
                Check(a.Clip == 0 && a.Reserve == 0 && a.ShotCount == 90, "stock conservation");
            });
            Run("switch interrupts reload and preserves stock", () =>
            {
                var a = Start();
                a.Select(1,1,12,8);
                a.Offer(1,1,1,13,true);
                a.BeginReload(1,1,1,20);
                a.Select(1,2,11,21);
                a.Select(1,3,12,22);
                a.Advance(200);
                Check(!a.Reloading && a.Clip == 9 && a.Reserve == 30, "cancel");
            });
            Run("death and new life cannot inherit old input", () =>
            {
                var a = Start();
                a.Offer(1,0,1,7,true);
                a.BeginReload(1,0,1,10);
                a.Deactivate();
                Check(!a.Advance(200) && a.Clip == 29 && a.Reserve == 60, "dead reload");
                Check(a.Offer(1,0,2,201,true) == ActionDecision.Inactive, "dead input");
                a.Spawn(2,320);
                Check(a.Select(1,1,12,325) == ActionDecision.PreviousLife, "stale switch");
                Check(a.BeginReload(1,0,2,330) == ActionDecision.PreviousLife, "stale reload");
                Check(a.Offer(1,0,3,331,true) == ActionDecision.PreviousLife, "stale action");
                Check(a.Offer(2,0,1,332,false) == ActionDecision.Invalid && a.Clip == 30, "invalid aim");
                Check(a.Offer(2,0,2,333,true) == ActionDecision.Accepted && a.ShotCount == 1, "new action");
            });
            Run("selection cannot advance a pending cooldown", () =>
            {
                var a = Start();
                a.Select(1,1,12,7);
                Check(a.Offer(1,1,1,12,true) == ActionDecision.Accepted && a.ReadyAt == 21, "start cooldown");
                a.Select(1,2,11,13);
                Check(a.ReadyAt == 21 && a.Offer(1,2,2,20,true) == ActionDecision.Deferred, "carry cooldown");
                Check(a.CommitBuffered(21) && a.ShotCount == 2, "commit after cooldown");
            });
            Run("tick and sequence wrap", () =>
            {
                var a = Start(uint.MaxValue-3);
                Check(a.ReadyAt == 3, "wrapped deadline");
                Check(a.Offer(1,0,uint.MaxValue,1,true) == ActionDecision.Deferred, "wrap queue");
                Check(a.CommitBuffered(3) && a.Offer(1,0,1,7,true) == ActionDecision.Accepted, "wrap accept");
                Check(Sequence.Next(uint.MaxValue) == 1 && !Sequence.Newer(uint.MaxValue, 1), "wrap compare");
            });
            Run("feedback credits, loss and cumulative receipts", TestPredictedFeedback);
            Run("marker lifetime across frame sampling and prediction", () =>
            {
                Check(SnapshotWindow.MatchesArrival(10, 14, 2, 2.14), "one frame plus queue");
                Check(!SnapshotWindow.MatchesArrival(10, 15, 2, 2.14), "marker tick limit");
                Check(!SnapshotWindow.MatchesArrival(10, 11, 2, 2.16), "stalled process");
                Check(!SnapshotWindow.MatchesArrival(10, 9, 2, 2.01), "reordered marker");
                Check(!SnapshotWindow.MatchesArrival(10, 10, 2, 1.99), "clock underflow");
                Check(!SnapshotWindow.MatchesArrival(10, 10, double.NaN, 2.10), "invalid clock");
                Check(SnapshotWindow.MatchesArrival(uint.MaxValue - 1, 2, 1, 1.14), "tick wrap");
            });
            Run("rewind scope, interpolation and 200 ms limit", TestHistory);
            Run("stable 30/60/120 Hz display phase and stalled frame recovery", () =>
            {
                foreach (int fps in new[] {30,60,120})
                {
                    var clock = new PoseClock();
                    double last = 0;
                    int held = 0;
                    for (int i = 0; i < fps * 12; i++)
                    {
                        double t = 1 + (double)i/fps;
                        if (i % (fps / 15) == 0) clock.Receive((uint)(100 + 2 * (i / (fps/15))), t, 1d/30, i == 0);
                        double next = clock.Sample(BufferMode.Adaptive, t, 1d/30, last);
                        if (i >= fps && Math.Abs(last - next) < .0001) held++;
                        Check(next >= last && next <= 100 + 2 * (i/(fps/15)), "phase overshoot");
                        last = Math.Max(100, next);
                    }
                    Check(held == 0, "stalled on a regular link");
                    Check(Math.Abs(clock.DelayTicks - (fps == 120 ? 1.75 : 1.5)) < .001, "phase credit");
                    clock.Sample(BufferMode.Adaptive, 14, 1d/30, last);
                    Check(clock.DelayTicks >= 2, "credit retained after stall");
                }
            });
            Run("render monotonicity with delay, loss, repeated and stalled frames", TestPlayback);
            Run("100 deterministic matches, ammunition and cadence invariants", TestSimulation);
            Console.WriteLine($"Core PASS tests={passed}");
        }

        private static void TestPredictedFeedback()
        {
            var p = new PendingActions();
            p.Reset(1, 0);
            Check(p.Reserve(1, 0, 2, 1, .01) && p.Reserve(1, 0, 2, 2, .02), "initial credits");
            Check(!p.Reserve(1, 0, 2, 3, 10), "outage must not create credit");
            p.Synchronize(1, 0, 1, .25);
            Check(!p.CanReserve(1, 0, 1) && p.Count == 1, "last reserved");
            p.Synchronize(1, 0, 2, .32);
            Check(p.Count == 0 && Math.Abs(p.LastLatencyMs - 300) < .001 && !p.CanReserve(1, 0, 0), "last receipt");
            p.Reset(1, 1);
            Check(p.Reserve(1, 1, 10, 3, 2), "new selection");
            p.Synchronize(1, 0, 4, 2.1);
            Check(p.Count == 1, "stale selection ack");
            p.Synchronize(1, 1, 2, 2.9);
            Check(p.Count == 0 && p.Expired == 1, "lost input");
            Check(p.Reserve(1, 1, 10, 4, 3) && p.Reserve(1, 1, 10, 5, 3.1), "refill");
            p.Synchronize(1, 1, 5, 3.2);
            Check(p.Count == 0 && !p.Reserve(1, 1, 10, 4, 3.3), "cumulative ack");
            p.Reset(2, 0);
            Check(p.Count == 0 && !p.CanReserve(1, 0, 30), "old life credit");
        }

        private static void TestHistory()
        {
            Check(SnapshotWindow.CheckReference(2,2,10,14,14) == HistoryDecision.Valid, "valid gap");
            Check(SnapshotWindow.CheckReference(1,2,10,14,14) == HistoryDecision.TargetChanged, "identity");
            Check(SnapshotWindow.CheckReference(1,1,10,9,14) == HistoryDecision.InvalidOrder, "ordering");
            Check(SnapshotWindow.CheckReference(1,1,10,16,16) == HistoryDecision.Gap, "too many missing");
            Check(SnapshotWindow.CheckReference(1,1,10,14,13) == HistoryDecision.Future, "future tick");
            Check(SnapshotWindow.CheckReference(1,1,0,0,14) == HistoryDecision.NoReference, "empty reference");
            Check(SnapshotWindow.CheckTimes(1,1,1,1,1.1,ushort.MaxValue,1.3,out var age) == HistoryDecision.Valid &&
                Math.Abs(age-.2) < .000001, "exact boundary");
            Check(SnapshotWindow.CheckTimes(1,1,1,1,1.1,ushort.MaxValue,1.30001,out _) == HistoryDecision.Expired, "expired");
            Check(SnapshotWindow.CheckTimes(1,1,1,1,1.1,32768,1.15,out age) == HistoryDecision.Valid &&
                Math.Abs(age-.1) < .00001, "blend");
            Check(SnapshotWindow.CheckTimes(1,2,2,1,1.1,0,1.15,out _) == HistoryDecision.EpochChanged, "discontinuity");
            Check(SnapshotWindow.CheckTimes(1,1,1,1,1.1,0,1.01,out _) == HistoryDecision.Future, "future frame");
            Check(SnapshotWindow.CheckTimes(1,1,1,1,1.1,0,double.NaN,out _) == HistoryDecision.InvalidOrder, "NaN");
        }

        private static void TestPlayback()
        {
            var random = new Random(59173);
            const double dt = 1.0 / 30;
            foreach (var mode in new[]{ BufferMode.Raw, BufferMode.Fixed, BufferMode.Adaptive })
            {
                var clock = new PoseClock();
                uint tick = 100;
                double now = 1, last = 0;
                for (int k = 0; k < 3000; k++)
                {
                    tick += k % 13 == 0 ? 4u : 2u;
                    now += k % 50 == 0 ? .8 : random.NextDouble() * .11;
                    clock.Receive(tick, now, dt, k == 0);
                    double render = clock.Sample(mode, now, dt, last);
                    Check(render >= last && render <= tick, "displayed time");
                    Check(clock.DelayTicks >= 1.5 && clock.DelayTicks <= 3.5, "delay bounds");
                    last = render;
                }
            }
        }

        private static void TestSimulation()
        {
            for (int seed = 0; seed < 100; seed++)
            {
                var rng = new Random(seed);
                var a = Start();
                int[] spent = { 0, 0 };
                uint request = 0, reload = 0, sel = 0, earliest = 0;
                for (uint tick = 0; tick < 3000; tick++)
                {
                    uint count = a.ShotCount;
                    a.Advance(tick);
                    bool buffered = a.CommitBuffered(tick);
                    int active = a.Slot;
                    int op = rng.Next(100);
                    if (!buffered)
                    {
                        if (op < 3) a.Select(1, ++sel, a.Slot == 11 ? 12 : 11, tick);
                        else if (op < 8) a.BeginReload(1, sel, ++reload, tick);
                        else if (op < 30) a.Offer(1, sel, ++request, tick, true);
                        else if (op < 40) a.Offer(1, sel, request, tick, true);
                    }
                    if (a.ShotCount != count)
                    {
                        Check(a.ShotCount == count + 1 && tick >= earliest, $"cadence seed={seed} tick={tick} earliest={earliest} slot={a.Slot}");
                        spent[active-11]++;
                        earliest = a.ReadyAt;
                    }
                    var rules = ItemRules.At(a.Slot);
                    Check(a.Clip >= 0 && a.Clip <= rules.Capacity && a.Reserve >= 0 &&
                        a.Clip + a.Reserve + spent[a.Slot-11] == rules.Capacity + rules.Reserve, "inventory");
                    Check(a.ShotCount == spent[0]+spent[1], "serial");
                }
            }
        }
    }
}
