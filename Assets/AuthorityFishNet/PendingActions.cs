namespace AuthorityFishNet
{
    // Reservations gate first-person feedback only. The HUD always reads authoritative ammunition.
    // There is never more than one selection live in this window, even after A -> B -> A.
    internal sealed class PendingActions
    {
        private const int Capacity = 2;
        private const double MissingReceiptSeconds = .75;
        private struct Entry
        {
            internal uint Request;
            internal double Started;
        }
        private readonly Entry[] entries = new Entry[Capacity];
        private int life;
        private uint selection, watermark;
        private int first;
        internal int Count { get; private set; }
        internal int Expired { get; private set; }
        internal double LastLatencyMs { get; private set; }

        internal void Reset(int generation, uint revision)
        {
            life = generation;
            selection = revision;
            watermark = 0;
            first = Count = 0;
            LastLatencyMs = 0;
        }

        internal bool CanReserve(int generation, uint revision, int clip) =>
            generation == life && revision == selection && Count < Capacity && Count < clip;

        internal bool Reserve(int generation, uint revision, int clip, uint request, double now)
        {
            if (!CanReserve(generation, revision, clip) || !Sequence.Newer(request, watermark)) return false;
            watermark = request;
            entries[(first + Count) % Capacity] = new Entry { Request = request, Started = now };
            Count++;
            return true;
        }

        // Called on fresh reliable authority state. Time alone cannot refill credit during an outage.
        internal void Synchronize(int generation, uint revision, uint processed, double now)
        {
            if (generation != life || revision != selection) return;
            while (Count > 0)
            {
                var entry = entries[first];
                double elapsed = now - entry.Started;
                bool closed = entry.Request == processed || Sequence.Newer(processed, entry.Request);
                if (!closed && elapsed < MissingReceiptSeconds) break;
                if (!closed) Expired++;
                else if (entry.Request == processed) LastLatencyMs = elapsed * 1000;
                first = (first + 1) % Capacity;
                Count--;
            }
        }
    }
}
