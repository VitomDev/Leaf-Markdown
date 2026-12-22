using System.Globalization;
using System.Text;

namespace LeafMarkdown;

// Lines up a GitHub-style pipe table so it reads as a table in the source too.
internal static class TableFormatter
{
    private enum Align { None, Left, Center, Right }

    // Returns the formatted table, or null when the lines aren't a pipe table
    // (a header row followed by a delimiter row such as | --- | :-: |).
    public static string? Format(IReadOnlyList<string> lines, string newLine = "\n")
    {
        if (lines.Count < 2) return null;

        string indent = lines[0][..(lines[0].Length - lines[0].TrimStart().Length)];
        var rows = new List<List<string>>(lines.Count);
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0) return null;
            rows.Add(SplitRow(line.Trim()));
        }

        var aligns = new List<Align>();
        foreach (var cell in rows[1])
        {
            var a = ParseDelimiter(cell);
            if (a == null) return null;
            aligns.Add(a.Value);
        }
        if (rows[0].Count == 0) return null;

        int columns = Math.Max(rows.Max(r => r.Count), 1);
        while (aligns.Count < columns) aligns.Add(Align.None);

        var widths = new int[columns];
        for (int r = 0; r < rows.Count; r++)
        {
            if (r == 1) continue;
            for (int c = 0; c < rows[r].Count; c++)
                widths[c] = Math.Max(widths[c], DisplayWidth(rows[r][c]));
        }
        for (int c = 0; c < columns; c++)
            widths[c] = Math.Max(widths[c], aligns[c] == Align.Center ? 5 : 3);

        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            if (r > 0) sb.Append(newLine);
            sb.Append(indent).Append('|');
            for (int c = 0; c < columns; c++)
            {
                sb.Append(' ');
                if (r == 1) sb.Append(Delimiter(aligns[c], widths[c]));
                else sb.Append(Pad(c < rows[r].Count ? rows[r][c] : "", widths[c], aligns[c]));
                sb.Append(" |");
            }
        }
        return sb.ToString();
    }

    // Splits on pipes that aren't escaped (\|) or inside a code span. A backtick run that is never
    // closed doesn't start a code span, so the pipes after it still separate cells.
    private static List<string> SplitRow(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool endsWithPipe = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            endsWithPipe = false;
            if (ch == '\\' && i + 1 < line.Length)
            {
                cell.Append(ch).Append(line[++i]);
                continue;
            }
            if (ch == '`')
            {
                int run = TickRun(line, i);
                int close = i + run;
                while (close < line.Length && TickRun(line, close) != run) close += Math.Max(TickRun(line, close), 1);
                int end = close < line.Length ? close + run : i + run;
                cell.Append(line, i, end - i);
                i = end - 1;
                continue;
            }
            if (ch == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                endsWithPipe = true;
                continue;
            }
            cell.Append(ch);
        }
        cells.Add(cell.ToString().Trim());

        // The outer pipes are optional: "| a | b |" and "a | b" are the same row.
        if (line.StartsWith('|')) cells.RemoveAt(0);
        if (endsWithPipe && cells.Count > 0) cells.RemoveAt(cells.Count - 1);
        return cells;
    }

    private static int TickRun(string line, int start)
    {
        int end = start;
        while (end < line.Length && line[end] == '`') end++;
        return end - start;
    }

    private static Align? ParseDelimiter(string cell)
    {
        string s = cell.Trim();
        if (s.Length == 0) return null;
        bool left = s.StartsWith(':'), right = s.EndsWith(':');
        string dashes = s.Trim(':');
        if (dashes.Length == 0 || dashes.Any(c => c != '-')) return null;
        return (left, right) switch
        {
            (true, true) => Align.Center,
            (true, false) => Align.Left,
            (false, true) => Align.Right,
            _ => Align.None,
        };
    }

    private static string Delimiter(Align align, int width) => align switch
    {
        Align.Left => ":" + new string('-', width - 1),
        Align.Right => new string('-', width - 1) + ":",
        Align.Center => ":" + new string('-', width - 2) + ":",
        _ => new string('-', width),
    };

    private static string Pad(string text, int width, Align align)
    {
        int gap = width - DisplayWidth(text);
        if (gap <= 0) return text;
        return align switch
        {
            Align.Right => new string(' ', gap) + text,
            Align.Center => new string(' ', gap / 2) + text + new string(' ', gap - gap / 2),
            _ => text + new string(' ', gap),
        };
    }

    // Columns a monospace font gives the text: wide East Asian characters and emoji take two,
    // combining marks none.
    public static int DisplayWidth(string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) continue;
            width += IsWide(rune.Value) ? 2 : 1;
        }
        return width;
    }

    private static bool IsWide(int cp) =>
        cp is >= 0x1100 and <= 0x115F
        or >= 0x2E80 and <= 0x303E
        or >= 0x3041 and <= 0x33FF
        or >= 0x3400 and <= 0x4DBF
        or >= 0x4E00 and <= 0x9FFF
        or >= 0xA000 and <= 0xA4CF
        or >= 0xAC00 and <= 0xD7A3
        or >= 0xF900 and <= 0xFAFF
        or >= 0xFE30 and <= 0xFE4F
        or >= 0xFF00 and <= 0xFF60
        or >= 0xFFE0 and <= 0xFFE6
        or >= 0x1F300 and <= 0x1F64F
        or >= 0x1F900 and <= 0x1F9FF
        or >= 0x20000 and <= 0x3FFFD;
}
