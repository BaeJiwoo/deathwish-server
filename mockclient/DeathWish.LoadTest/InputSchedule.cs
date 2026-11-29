namespace DeathWish.LoadTest;

internal sealed class InputSchedule(double durationSeconds, int inputRateHz)
{
    private readonly double _endMs = durationSeconds * 1000;
    private readonly long _slotCount = (long)Math.Ceiling(durationSeconds * inputRateHz);
    private long _nextSlot;

    internal double NextDeadlineMs => Math.Min(_endMs, _nextSlot * 1000d / inputRateHz);

    /// <summary>Consumes at most one due input slot. Expired slots count as missed only inside this phase.</summary>
    internal bool TryTake(double elapsedMs, out long missedSlots)
    {
        if (elapsedMs >= _endMs)
        {
            missedSlots = _slotCount - _nextSlot;
            _nextSlot = _slotCount;
            return false;
        }
        long currentSlot = Math.Min(_slotCount - 1, (long)Math.Floor(elapsedMs * inputRateHz / 1000));
        if (currentSlot < _nextSlot)
        {
            missedSlots = 0;
            return false;
        }
        missedSlots = currentSlot - _nextSlot;
        _nextSlot = currentSlot + 1;
        return true;
    }
}
