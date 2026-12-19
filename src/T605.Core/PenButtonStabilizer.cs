namespace T605.Core;

/// <summary>
/// Антидребезг боковых кнопок пера. T501 в отдельных кадрах кратковременно
/// сообщает «нет кнопки» или другую кнопку, хотя физически кнопка остаётся
/// нажатой. Новое состояние применяется только после устойчивого удержания;
/// перескок между двумя разными кнопками требует вдвое более длинного окна,
/// чтобы короткий шум не отпускал уже нажатую кнопку.
/// </summary>
public sealed class PenButtonStabilizer
{
    private int _stable;
    private int _candidate;
    private long _candidateSinceMs;
    private bool _hasCandidate;

    public int Stable => _stable;

    public void Reset()
    {
        _stable = 0;
        _candidate = 0;
        _candidateSinceMs = 0;
        _hasCandidate = false;
    }

    /// <summary>Возвращает устойчивую маску кнопок (бит 0 — ближняя, бит 1 — дальняя).</summary>
    public int Filter(int rawButtons, long nowMs, int debounceMs)
    {
        rawButtons &= 0x3;
        debounceMs = Math.Clamp(debounceMs, 0, 120);

        if (rawButtons == _stable)
        {
            _hasCandidate = false;
            return _stable;
        }

        if (!_hasCandidate || rawButtons != _candidate)
        {
            _candidate = rawButtons;
            _candidateSinceMs = nowMs;
            _hasCandidate = true;
        }

        int required = debounceMs;
        // Прямой переход «одна кнопка → другая без паузы» — скорее дребезг кодировки,
        // чем осознанное переключение. Держим текущую кнопку дольше.
        if (_stable != 0 && rawButtons != 0 && rawButtons != _stable)
            required = Math.Min(120, debounceMs * 2);

        if (required == 0 || nowMs - _candidateSinceMs >= required)
        {
            _stable = rawButtons;
            _hasCandidate = false;
        }
        return _stable;
    }
}
