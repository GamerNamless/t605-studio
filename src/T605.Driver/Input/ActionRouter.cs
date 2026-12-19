using T605.Core;

namespace T605.Driver.Input;

/// <summary>
/// Исполняет действия кнопок планшета, верхней панели и боковых кнопок пера.
/// Один источник (физическая кнопка) удерживает ровно одно действие; счётчики
/// клавиш не дают общей клавише (Ctrl/Shift) подняться, пока её держит другой источник.
/// </summary>
public sealed class ActionRouter
{
    private readonly InputInjector _injector;
    private readonly Action<ShortcutKind> _modeRequested;
    private readonly Dictionary<int, Held> _held = new();
    private readonly Dictionary<int, int> _keyRefs = new();

    private sealed record Held(ParsedShortcut Parsed);

    public ActionRouter(InputInjector injector, Action<ShortcutKind> modeRequested)
    {
        _injector = injector;
        _modeRequested = modeRequested;
    }

    public void SetButton(int source, bool down, string? actionText)
    {
        var parsed = ShortcutParser.Parse(actionText);
        if (!down)
        {
            Release(source);
            return;
        }

        if (_held.TryGetValue(source, out var already))
        {
            if (already.Parsed.Normalized == parsed.Normalized)
                return;
            Release(source);
        }

        switch (parsed.Kind)
        {
            case ShortcutKind.None:
                return;
            case ShortcutKind.ModeToggle:
            case ShortcutKind.ModePen:
            case ShortcutKind.ModeMouse:
                _modeRequested(parsed.Kind);
                return;
            case ShortcutKind.MouseLeft:
                _injector.SendMouseButton(true, false, false, true);
                _held[source] = new Held(parsed);
                return;
            case ShortcutKind.MouseRight:
                _injector.SendMouseButton(false, true, false, true);
                _held[source] = new Held(parsed);
                return;
            case ShortcutKind.MouseMiddle:
                _injector.SendMouseButton(false, false, true, true);
                _held[source] = new Held(parsed);
                return;
            case ShortcutKind.MouseWheelUp:
                _injector.SendMouseWheel(120);
                return;
            case ShortcutKind.MouseWheelDown:
                _injector.SendMouseWheel(-120);
                return;
            case ShortcutKind.Keys:
                foreach (int key in parsed.Keys)
                {
                    _keyRefs.TryGetValue(key, out int count);
                    _keyRefs[key] = count + 1;
                    if (count == 0)
                        _injector.SendKey(key, true);
                }
                _held[source] = new Held(parsed);
                return;
        }
    }

    public void Release(int source)
    {
        if (!_held.Remove(source, out var held))
            return;
        switch (held.Parsed.Kind)
        {
            case ShortcutKind.MouseLeft:
                _injector.SendMouseButton(true, false, false, false);
                break;
            case ShortcutKind.MouseRight:
                _injector.SendMouseButton(false, true, false, false);
                break;
            case ShortcutKind.MouseMiddle:
                _injector.SendMouseButton(false, false, true, false);
                break;
            case ShortcutKind.Keys:
                for (int i = held.Parsed.Keys.Length - 1; i >= 0; i--)
                {
                    int key = held.Parsed.Keys[i];
                    if (!_keyRefs.TryGetValue(key, out int count))
                        continue;
                    if (count <= 1)
                    {
                        _keyRefs.Remove(key);
                        _injector.SendKey(key, false);
                    }
                    else
                    {
                        _keyRefs[key] = count - 1;
                    }
                }
                break;
        }
    }

    /// <summary>Снимает все удерживаемые действия. Используется при стопе, разрыве и смене режима.</summary>
    public void ReleaseAll()
    {
        foreach (int source in _held.Keys.ToArray())
        {
            try { Release(source); }
            catch { /* при исчезнувшем устройстве всё равно очищаем состояние */ }
        }
        _held.Clear();
        _keyRefs.Clear();
    }

    /// <summary>
    /// Если пользователь поменял привязку, пока кнопка была зажата, старое действие
    /// сначала корректно отпускается. Иначе клавиша могла бы «залипнуть».
    /// </summary>
    public void UpdateBindings(IReadOnlyDictionary<int, string> bindings)
    {
        foreach (var (source, held) in _held.ToArray())
        {
            bindings.TryGetValue(source, out string? text);
            var now = ShortcutParser.Parse(text);
            if (now.Normalized != held.Parsed.Normalized)
            {
                try { Release(source); }
                catch { _held.Remove(source); }
            }
        }
    }
}
