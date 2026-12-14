namespace UkePadHub;

// Unknown samples interrupt a candidate, never replace the confirmed baseline.
internal sealed class StableSignal<T>(long dwell) where T : struct
{
    private T? previous, pending;
    private long since;
    internal T? Value => previous;
    internal bool Changed(T? sample, long now)
    {
        if (!sample.HasValue) { pending=null; return false; }
        if (!previous.HasValue) { previous=sample; return false; }
        if (Equals(previous,sample)) { pending=null; return false; }
        if (!Equals(pending,sample)) { pending=sample; since=now; return false; }
        if (now-since < dwell) return false;
        previous=sample; pending=null; return true;
    }
}
