using System.Globalization;
using System.Text;

namespace Misi.Native.Core.Terminal;

public readonly record struct TerminalStyle(int? Foreground = null, int? Background = null,
    bool Bold = false, bool Underline = false, bool Inverse = false);

public readonly record struct TerminalCell(string? Text, TerminalStyle Style, bool Continuation = false);

/// <summary>Incremental VT screen. Coordinates are zero-based. Colors are packed RGB.</summary>
public sealed class TerminalGrid
{
    private enum Mode { Text, Escape, Csi, String, StringEscape, Charset }
    private Mode _mode;
    private readonly StringBuilder _parameters = new();
    private TerminalCell[][] _lines;
    private TerminalGrid? _primary;
    private TerminalStyle _style;
    private (int X, int Y, TerminalStyle Style) _saved;
    private int _top, _bottom;
    private bool _wrap = true, _pendingWrap;
    private char? _surrogate;
    private readonly Queue<TerminalCell[]> _history = new();

    public int Columns => _lines[0].Length;
    public int Rows => _lines.Length;
    public int X { get; private set; }
    public int Y { get; private set; }
    public bool CursorVisible { get; private set; } = true;
    public bool ApplicationCursor { get; private set; }
    public int HistoryCount => _primary == null ? _history.Count : 0;
    public TerminalCell this[int row, int column] => _lines[row][column];

    public TerminalGrid(int columns, int rows)
    {
        _lines = Allocate(columns, rows);
        _bottom = rows - 1;
    }

    private static TerminalCell[][] Allocate(int columns, int rows)
    {
        if (columns is < 2 or > 1000 || rows is < 1 or > 500)
            throw new InvalidDataException("Unsupported PTY dimensions.");
        return Enumerable.Range(0, rows).Select(_ => new TerminalCell[columns]).ToArray();
    }

    public IEnumerable<TerminalCell[]> Viewport(int offset)
    {
        offset = Math.Clamp(offset, 0, HistoryCount);
        return _history.Skip(_history.Count - offset).Take(Rows).Concat(_lines.Take(Math.Max(0, Rows - offset)));
    }

    public void Resize(int columns, int rows)
    {
        if (columns == Columns && rows == Rows) return;
        var next = Allocate(columns, rows);
        int shift = Math.Max(0, Y - rows + 1);
        for (int i = 0; i < shift; i++) Remember(_lines[i]);
        for (int i = 0; i < Math.Min(rows, Rows - shift); i++)
        {
            Array.Copy(_lines[i + shift], next[i], Math.Min(columns, Columns));
            if (columns < Columns && _lines[i + shift][columns].Continuation) next[i][^1] = default;
        }
        _lines = next;
        _top = 0;
        _bottom = rows - 1;
        Move(X, Y - shift);
        _primary?.Resize(columns, rows);
    }

    private void Remember(TerminalCell[] line)
    {
        if (_primary != null) return;
        _history.Enqueue(line);
        while (_history.Count > 64000 / Columns) _history.Dequeue();
    }

    public void Feed(string chunk)
    {
        if (_surrogate is char high)
        {
            chunk = high + chunk;
            _surrogate = null;
        }
        if (chunk.Length > 0 && char.IsHighSurrogate(chunk[^1]))
        {
            _surrogate = chunk[^1];
            chunk = chunk[..^1];
        }
        foreach (var rune in chunk.EnumerateRunes())
        {
            int c = rune.Value;
            if (c is 0x18 or 0x1a) { _mode = Mode.Text; continue; }
            if (_mode is Mode.String or Mode.StringEscape)
            {
                if (c is 7 or 0x9c || (_mode == Mode.StringEscape && c == '\\')) _mode = Mode.Text;
                else _mode = c == 27 ? Mode.StringEscape : Mode.String;
                continue;
            }
            if (c == 27) { _mode = Mode.Escape; continue; }
            if (c == 0x9b) { StartCsi(); continue; }
            if (c is 0x90 or 0x9d or 0x9e or 0x9f) { _mode = Mode.String; continue; }
            if (c < 32 || c is >= 127 and <= 159)
            {
                switch (c)
                {
                    case 8: Move(X - 1, Y); break;
                    case 9: Move((X / 8 + 1) * 8, Y); break;
                    case 10 or 11 or 12: LineFeed(); break;
                    case 13: Move(0, Y); break;
                }
                continue;
            }
            switch (_mode)
            {
                case Mode.Text: Print(rune); break;
                case Mode.Charset: _mode = Mode.Text; break;
                case Mode.Escape:
                    _mode = Mode.Text;
                    switch (c)
                    {
                        case '[': StartCsi(); break;
                        case ']' or 'P' or '_' or '^' or 'X': _mode = Mode.String; break;
                        case '(' or ')' or '*' or '+' or '#' or '%': _mode = Mode.Charset; break;
                        case '7': Save(); break;
                        case '8': Restore(); break;
                        case 'D': LineFeed(); break;
                        case 'E': X = 0; LineFeed(); break;
                        case 'M': if (Y == _top) Scroll(_top, -1); else Move(X, Y - 1); break;
                        case 'c':
                            _primary = null;
                            _history.Clear();
                            _style = default;
                            _saved = default;
                            _wrap = CursorVisible = true;
                            ApplicationCursor = false;
                            _top = 0;
                            _bottom = Rows - 1;
                            Move(0, 0);
                            Clear(0, Columns * Rows);
                            break;
                    }
                    break;
                case Mode.Csi:
                    if (c is >= 64 and <= 126)
                    {
                        _mode = Mode.Text;
                        if (_parameters.Length <= 256) Csi((char)c, _parameters.ToString());
                    }
                    else if (_parameters.Length <= 256) _parameters.Append((char)c);
                    break;
            }
        }
    }

    private void StartCsi()
    {
        _parameters.Clear();
        _mode = Mode.Csi;
    }

    private void Save() => _saved = (X, Y, _style);
    private void Restore()
    {
        Move(_saved.X, _saved.Y);
        _style = _saved.Style;
    }

    private void Move(int x, int y)
    {
        X = Math.Clamp(x, 0, Columns - 1);
        Y = Math.Clamp(y, 0, Rows - 1);
        _pendingWrap = false;
    }

    private void LineFeed()
    {
        _pendingWrap = false;
        if (Y == _bottom) Scroll(_top, 1);
        else Move(X, Y + 1);
    }

    private void Scroll(int start, int distance)
    {
        int count = Math.Min(Math.Abs(distance), _bottom - start + 1);
        int length = _bottom - start + 1 - count;
        if (distance > 0 && start == 0 && _bottom == Rows - 1)
            for (int i = 0; i < count; i++) Remember(_lines[i]);
        int from = distance > 0 ? start + count : start;
        int to = distance > 0 ? start : start + count;
        Array.Copy(_lines, from, _lines, to, length);
        for (int i = 0; i < count; i++)
        {
            int row = distance > 0 ? _bottom - i : start + i;
            _lines[row] = new TerminalCell[Columns];
            if (_style.Background != null) Array.Fill(_lines[row], Blank);
        }
    }

    private TerminalCell Blank => new(null, new(Background: _style.Background));

    private void Clear(int start, int end)
    {
        while (start < end)
        {
            var line = _lines[start / Columns];
            int x = start % Columns;
            int count = Math.Min(end - start, Columns - x);
            if (x > 0 && line[x].Continuation) line[x - 1] = Blank;
            if (x + count < Columns && line[x + count].Continuation) line[x + count] = Blank;
            Array.Fill(line, Blank, x, count);
            start += count;
        }
    }

    private void Print(Rune rune)
    {
        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            int previous = _pendingWrap ? X : X - 1;
            if (previous > 0 && _lines[Y][previous].Continuation) previous--;
            if (previous >= 0 && _lines[Y][previous].Text is { Length: < 32 } text)
                _lines[Y][previous] = new(text + rune, _lines[Y][previous].Style);
            return;
        }
        bool wide = rune.Value is >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0xa4cf
            or >= 0xac00 and <= 0xd7a3 or >= 0xf900 and <= 0xfaff or >= 0xfe30 and <= 0xfe6f
            or >= 0xff01 and <= 0xff60 or >= 0x1f300 and <= 0x1faff or >= 0x20000 and <= 0x3fffd;
        if (_wrap && (_pendingWrap || (wide && X == Columns - 1))) { X = 0; LineFeed(); }
        if (wide && X == Columns - 1) return;
        int position = Y * Columns + X;
        Clear(position, position + (wide ? 2 : 1));
        _lines[Y][X] = new(rune.ToString(), _style);
        if (wide) _lines[Y][++X] = new(null, _style, true);
        _pendingWrap = X == Columns - 1;
        if (!_pendingWrap) X++;
    }

    private void Csi(char command, string parameters)
    {
        bool dec = parameters.StartsWith('?');
        if (dec) parameters = parameters[1..];
        if (parameters.Any(c => !char.IsAsciiDigit(c) && c != ';')) return;
        var p = parameters.Split(';').Select(s => int.TryParse(s, out int v) ? Math.Min(v, 65535) : 0).ToArray();
        int n = Math.Max(1, p[0]);
        int second = Math.Max(1, p.ElementAtOrDefault(1));
        int start = Y * Columns, pos = start + X, end = start + Columns;
        if (dec)
        {
            if (command is 'h' or 'l')
                foreach (int mode in p) SetMode(mode, command == 'h');
            return;
        }
        switch (command)
        {
            case 'A': Move(X, Y - n); break;
            case 'B' or 'e': Move(X, Y + n); break;
            case 'C' or 'a': Move(X + n, Y); break;
            case 'D': Move(X - n, Y); break;
            case 'E': Move(0, Y + n); break;
            case 'F': Move(0, Y - n); break;
            case 'G' or '\x60': Move(n - 1, Y); break;
            case 'd': Move(X, n - 1); break;
            case 'H' or 'f': Move(second - 1, n - 1); break;
            case 's': Save(); break;
            case 'u': Restore(); break;
            case 'J':
                if (p[0] == 0) Clear(pos, Rows * Columns);
                if (p[0] == 1) Clear(0, pos + 1);
                if (p[0] == 2) Clear(0, Rows * Columns);
                if (p[0] == 3) _history.Clear();
                break;
            case 'K':
                if (p[0] == 0) Clear(pos, end);
                if (p[0] == 1) Clear(start, pos + 1);
                if (p[0] == 2) Clear(start, end);
                break;
            case 'X': Clear(pos, Math.Min(pos + n, end)); break;
            case '@' or 'P':
                n = Math.Min(n, Columns - X);
                int source = command == '@' ? X : X + n;
                int target = command == '@' ? X + n : X;
                Array.Copy(_lines[Y], source, _lines[Y], target, Columns - X - n);
                if (command == '@') Clear(pos, pos + n);
                else Clear(end - n, end);
                break;
            case 'L' or 'M':
                if (Y >= _top && Y <= _bottom) Scroll(Y, command == 'L' ? -n : n);
                break;
            case 'S' or 'T': Scroll(_top, command == 'S' ? n : -n); break;
            case 'r':
                int bottom = p.ElementAtOrDefault(1) == 0 ? Rows : Math.Min(second, Rows);
                if (n < bottom) { _top = n - 1; _bottom = bottom - 1; Move(0, 0); }
                break;
            case 'm': Graphics(p); break;
        }
    }

    private void SetMode(int mode, bool enabled)
    {
        switch (mode)
        {
            case 1: ApplicationCursor = enabled; break;
            case 7: _wrap = enabled; break;
            case 25: CursorVisible = enabled; break;
            case 47 or 1047 or 1049:
                if (enabled && _primary == null)
                {
                    _primary = new TerminalGrid(Columns, Rows) { _lines = _lines, X = X, Y = Y, _style = _style, _saved = _saved };
                    _lines = Allocate(Columns, Rows);
                    Move(0, 0);
                }
                else if (!enabled && _primary != null)
                {
                    _lines = _primary._lines;
                    _style = _primary._style;
                    _saved = _primary._saved;
                    Move(_primary.X, _primary.Y);
                    _primary = null;
                }
                _top = 0;
                _bottom = Rows - 1;
                break;
        }
    }

    private void Graphics(int[] codes)
    {
        for (int i = 0; i < codes.Length; i++)
        {
            int code = codes[i];
            switch (code)
            {
                case 0: _style = default; break;
                case 1 or 22: _style = _style with { Bold = code == 1 }; break;
                case 4 or 24: _style = _style with { Underline = code == 4 }; break;
                case 7 or 27: _style = _style with { Inverse = code == 7 }; break;
                case 39: _style = _style with { Foreground = null }; break;
                case 49: _style = _style with { Background = null }; break;
                case >= 30 and <= 37 or >= 90 and <= 97:
                    _style = _style with { Foreground = Palette(code < 90 ? code - 30 : code - 82) };
                    break;
                case >= 40 and <= 47 or >= 100 and <= 107:
                    _style = _style with { Background = Palette(code < 100 ? code - 40 : code - 92) };
                    break;
                case 38 or 48:
                    if (++i >= codes.Length) return;
                    int color;
                    if (codes[i] == 5 && i + 1 < codes.Length) color = Palette(Math.Min(255, codes[++i]));
                    else if (codes[i] == 2 && i + 3 < codes.Length)
                        color = Math.Min(255, codes[++i]) << 16 | Math.Min(255, codes[++i]) << 8 | Math.Min(255, codes[++i]);
                    else return;
                    _style = code == 38 ? _style with { Foreground = color } : _style with { Background = color };
                    break;
            }
        }
    }

    private static int Palette(int index)
    {
        ReadOnlySpan<int> ansi = [0x000000, 0xcd3131, 0x0dbc79, 0xe5e510, 0x2472c8, 0xbc3fbc, 0x11a8cd, 0xe5e5e5,
            0x666666, 0xf14c4c, 0x23d18b, 0xf5f543, 0x3b8eea, 0xd670d6, 0x29b8db, 0xffffff];
        if (index < 16) return ansi[index];
        if (index >= 232) return (8 + (index - 232) * 10) * 0x010101;
        static int Level(int value) => value == 0 ? 0 : 55 + 40 * value;
        int cube = index - 16;
        return Level(cube / 36) << 16 | Level(cube / 6 % 6) << 8 | Level(cube % 6);
    }
}
