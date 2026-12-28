using System.Collections.Generic;
using System.Windows.Input;
using CaptureHub.App.Models;

namespace CaptureHub.App.Services;

/// <summary>
/// 纯逻辑的两键组合跟踪器：不按修饰键，而是按住一个普通键再按另一个普通键（如 L+A）。
/// 两个键先按哪个都生效；自动重复不会重复触发；所有按键都会被观察但不被吞掉，不影响正常输入。
/// </summary>
public sealed class ChordGestureTracker
{
    private readonly HashSet<int> _down = new HashSet<int>();

    public HotkeyAction? ProcessKeyDown(int virtualKey, IReadOnlyDictionary<HotkeyAction, HotkeyGesture> chords)
    {
        bool repeated = !_down.Add(virtualKey);
        if (repeated || chords == null || chords.Count == 0)
        {
            return null;
        }
        foreach (KeyValuePair<HotkeyAction, HotkeyGesture> pair in chords)
        {
            HotkeyGesture gesture = pair.Value;
            if (gesture == null || !gesture.IsChord)
            {
                continue;
            }
            int prefix = KeyInterop.VirtualKeyFromKey(gesture.Prefix);
            int main = KeyInterop.VirtualKeyFromKey(gesture.Key);
            if (prefix <= 0 || main <= 0 || prefix == main)
            {
                continue;
            }
            bool triggered = (virtualKey == main && _down.Contains(prefix)) || (virtualKey == prefix && _down.Contains(main));
            if (triggered)
            {
                return pair.Key;
            }
        }
        return null;
    }

    public void ProcessKeyUp(int virtualKey) => _down.Remove(virtualKey);

    public void Reset() => _down.Clear();

    public bool IsKeyDown(int virtualKey) => _down.Contains(virtualKey);
}
