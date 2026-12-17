namespace AlongDesk;

internal readonly record struct KeySpec(ushort Code, bool Extended = false);
internal static class KeyNames
{
    internal static KeySpec Parse(string value)
    {
        string name = value.Trim().ToUpperInvariant();
        if (name.Length == 1 && (name[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) return new(name[0]);
        if (name.StartsWith('F') && int.TryParse(name[1..], out int f) && f is >= 1 and <= 24) return new((ushort)(111 + f));
        string pad = name.StartsWith("NUMPAD_") ? name[7..] : name.StartsWith("KP_") ? name[3..] : "";
        if (pad.Length == 1 && char.IsAsciiDigit(pad[0])) return new((ushort)(96 + pad[0] - '0'));
        if (pad.Length > 0) return pad switch
        {
            "ENTER" => new(13, true), "ADD" => new(107), "SUBTRACT" => new(109),
            "MULTIPLY" => new(106), "DIVIDE" => new(111, true), "DECIMAL" => new(110),
            _ => throw new ArgumentException($"不支持的小键盘键名：{value}")
        };
        return name switch
        {
            "CTRL" or "CONTROL" => new(17), "ALT" => new(18), "SHIFT" => new(16),
            "CONTROL_L" => new(162), "CONTROL_R" => new(163, true),
            "ALT_L" => new(164), "ALT_R" => new(165, true), "SHIFT_L" => new(160), "SHIFT_R" => new(161),
            "ENTER" or "RETURN" => new(13), "TAB" => new(9), "ESC" or "ESCAPE" => new(27),
            "SPACE" => new(32), "BACKSPACE" or "BACK_SPACE" => new(8), "DELETE" => new(46, true),
            "INSERT" => new(45, true), "HOME" => new(36, true), "END" => new(35, true),
            "PAGEUP" or "PAGE_UP" => new(33, true), "PAGEDOWN" or "PAGE_DOWN" => new(34, true),
            "LEFT" => new(37, true), "UP" => new(38, true), "RIGHT" => new(39, true), "DOWN" => new(40, true),
            "MENU" or "APPS" => new(93, true),
            "WIN" or "WIN_L" => new(91, true), "WIN_R" => new(92, true),
            "CAPSLOCK" => new(20), "NUMLOCK" => new(144, true), "SCROLLLOCK" => new(145),
            "PERIOD" or "." => new(190), "COMMA" or "," => new(188), "SLASH" or "/" => new(191),
            "BACKSLASH" or "\\" => new(220), "SEMICOLON" or ";" => new(186), "APOSTROPHE" or "'" => new(222),
            "MINUS" or "-" => new(189), "EQUAL" or "=" => new(187), "BRACKETLEFT" or "[" => new(219),
            "BRACKETRIGHT" or "]" => new(221), "GRAVE" or "`" => new(192),
            _ => throw new ArgumentException($"不支持的键名：{value}；输入确定文字可用 input.type。")
        };
    }
}
