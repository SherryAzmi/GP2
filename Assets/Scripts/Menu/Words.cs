using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;

/// <summary>The menu's two languages. English is the key; without an Arabic text the English one is shown.</summary>
public static partial class Words
{
    const string Key = "GP2.Arabic";
    static bool? arabic;
    public static bool Arabic
    {
        get => arabic ??= PlayerPrefs.GetInt(Key, 0) == 1;
        set { arabic = value; PlayerPrefs.SetInt(Key, value ? 1 : 0); PlayerPrefs.Save(); }
    }

    public static bool Knows(string english) => Ar.ContainsKey(english);

    public static string T(string english) => Arabic && english != null && Ar.TryGetValue(english, out var text) ? text : english;
    /// <summary>With {0}, {1}... in the text. Numbers always look the same, whatever the PC's language.</summary>
    public static string T(string english, params object[] values) => string.Format(System.Globalization.CultureInfo.InvariantCulture, T(english), values);
}

/// <summary>
/// A Text that can show Arabic. Unity's own draws every letter apart and from left to right, which would make a
/// patient's name unreadable. The text property keeps what was written; only the drawing changes.
/// </summary>
public class ShapedText : Text
{
    readonly TextGenerator lines = new TextGenerator();

    readonly UIVertex[] quad = new UIVertex[4];

    protected override void OnPopulateMesh(VertexHelper vertices)
    {
        if (!font || !ArabicText.Has(text)) { base.OnPopulateMesh(vertices); return; }
        // Like Unity's own, but the lines are already broken: breaking them again would mix up their order.
        m_DisableFontTextureRebuiltCallback = true;
        string drawn = Drawn(text);
        var settings = GetGenerationSettings(rectTransform.rect.size);
        settings.horizontalOverflow = HorizontalWrapMode.Overflow;
        cachedTextGenerator.PopulateWithErrors(drawn, settings, gameObject);
        vertices.Clear();
        var all = cachedTextGenerator.verts;
        float unit = 1f / pixelsPerUnit;
        for (int i = 0; i + 3 < all.Count; i += 4)
        {
            for (int k = 0; k < 4; k++) { quad[k] = all[i + k]; quad[k].position *= unit; }
            vertices.AddUIVertexQuad(quad);
        }
        m_DisableFontTextureRebuiltCallback = false;
    }

    // Lines are broken in reading order first; then each line is put in drawing order.
    string Drawn(string written)
    {
        string joined = ArabicText.Join(written);
        var starts = new List<int> { 0 };
        for (int i = 0; i < joined.Length - 1; i++) if (joined[i] == '\n') starts.Add(i + 1);
        if (horizontalOverflow == HorizontalWrapMode.Wrap && !resizeTextForBestFit && font)
        {
            lines.Populate(joined, GetGenerationSettings(rectTransform.rect.size));
            foreach (var l in lines.lines) if (l.startCharIdx < joined.Length) starts.Add(l.startCharIdx);
        }
        return ArabicText.Order(joined, starts, supportRichText, Words.Arabic);
    }
}

/// <summary>Joins Arabic letters and puts mixed text in drawing order (the needed part of the Unicode rules).</summary>
public static class ArabicText
{
    public static bool Has(string s)
    {
        if (s != null) foreach (char c in s) if (c >= 0x600 && c <= 0x6FF) return true;
        return false;
    }

    // First drawn form of each letter; letters with 4 forms join on both sides, with 2 only to the one before.
    static readonly Dictionary<char, (int first, int forms)> Forms = new Dictionary<char, (int, int)>();
    static ArabicText()
    {
        int form = 0xFE80;
        for (char c = '\u0621'; c <= '\u064A'; c++)
        {
            if (c > '\u063A' && c < '\u0641') continue;
            int count = c == '\u0621' ? 1 : "\u0622\u0623\u0624\u0625\u0627\u0629\u062F\u0630\u0631\u0632\u0648\u0649".IndexOf(c) >= 0 ? 2 : 4;
            Forms[c] = (form, count);
            form += count;
        }
        foreach (var (c, first, count) in new[] { ('\u067E', 0xFB56, 4), ('\u0686', 0xFB7A, 4), ('\u0698', 0xFB8A, 2), ('\u06A9', 0xFB8E, 4), ('\u06AF', 0xFB92, 4), ('\u06CC', 0xFBFC, 4) })
            Forms[c] = (first, count);
    }

    static bool Mark(char c) => c >= 0x64B && c <= 0x65F || c == 0x670;
    static bool JoinsNext(char c) => c == '\u0640' || Forms.TryGetValue(c, out var f) && f.forms == 4;
    static bool JoinsBefore(char c) => c == '\u0640' || Forms.TryGetValue(c, out var f) && f.forms > 1;

    /// <summary>Every letter in the form that fits its neighbours, still in reading order. Vowel marks are left out.</summary>
    public static string Join(string s)
    {
        var clean = new StringBuilder();
        foreach (char c in s) if (!Mark(c)) clean.Append(c);
        s = clean.ToString();
        var done = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            bool before = i > 0 && JoinsNext(s[i - 1]);
            if (c == '\u0644' && i + 1 < s.Length && "\u0622\u0623\u0625\u0627".IndexOf(s[i + 1]) is int alef && alef >= 0)
            {
                done.Append((char)(0xFEF5 + alef * 2 + (before ? 1 : 0))); // lam and alef are one drawing
                i++;
                continue;
            }
            if (!Forms.TryGetValue(c, out var f)) { done.Append(c); continue; }
            bool after = f.forms == 4 && i + 1 < s.Length && JoinsBefore(s[i + 1]);
            before &= f.forms > 1;
            done.Append((char)(f.first + (after ? (before ? 3 : 2) : before ? 1 : 0)));
        }
        return done.ToString();
    }

    static readonly Regex Tag = new Regex(@"\G<(/?)(b|i|size|color)(=[^<>]*)?>");
    static bool IsArabic(char c) => c >= 0x600 && c <= 0x6FF || c >= 0xFB50 && c <= 0xFDFF || c >= 0xFE70 && c <= 0xFEFC;
    static bool IsDigit(char c) => c >= '0' && c <= '9';

    /// <summary>Puts each line (starting at <paramref name="starts"/>) in drawing order, keeping colours and sizes on their letters.</summary>
    public static string Order(string joined, List<int> starts, bool rich, bool arabicPage)
    {
        var letters = new List<char>();
        var styles = new List<string>(); // the open tags of each letter
        var firsts = new HashSet<int>();
        var open = new List<string>();
        for (int i = 0; i < joined.Length;)
        {
            if (starts.Contains(i)) firsts.Add(letters.Count);
            var tag = rich && joined[i] == '<' ? Tag.Match(joined, i) : null;
            if (tag != null && tag.Success)
            {
                if (tag.Groups[1].Length == 0) open.Add(tag.Value); else if (open.Count > 0) open.RemoveAt(open.Count - 1);
                for (int k = 1; k < tag.Length; k++) if (starts.Contains(i + k)) firsts.Add(letters.Count);
                i += tag.Length;
                continue;
            }
            letters.Add(joined[i++]);
            styles.Add(string.Concat(open));
        }

        var text = new StringBuilder();
        string style = "";
        void put(char c, string s)
        {
            if (s != style) { Close(text, style); text.Append(s); style = s; }
            text.Append(c);
        }
        for (int from = 0; from < letters.Count;)
        {
            int to = from + 1;
            while (to < letters.Count && !firsts.Contains(to)) to++;
            int end = to;
            while (end > from && (letters[end - 1] == '\n' || letters[end - 1] == ' ')) end--;
            foreach (int i in LineOrder(letters, from, end, arabicPage, out var level)) put(level[i - from] % 2 == 1 ? Mirror(letters[i]) : letters[i], styles[i]);
            if (to < letters.Count || letters[to - 1] == '\n') put('\n', style);
            from = to;
        }
        Close(text, style);
        return text.ToString();
    }

    static void Close(StringBuilder text, string style)
    {
        var tags = Regex.Matches(style, "<(b|i|size|color)");
        for (int i = tags.Count - 1; i >= 0; i--) text.Append("</").Append(tags[i].Groups[1].Value).Append('>');
    }

    static char Mirror(char c)
    {
        const string pairs = "()[]<>{}«»→←‹›";
        int i = pairs.IndexOf(c);
        return i < 0 ? c : pairs[i ^ 1];
    }

    // A number with a Latin word right after it, such as 5 kg.
    static bool Unit(char[] kind, int i)
    {
        while (i < kind.Length && kind[i] == 'E') i++;
        return i + 1 < kind.Length && kind[i] == 'N' && kind[i + 1] == 'L';
    }

    static List<int> LineOrder(List<char> all, int from, int to, bool arabicPage, out int[] level)
    {
        int n = to - from;
        level = new int[n];
        var order = new List<int>();
        for (int i = from; i < to; i++) order.Add(i);
        // R = Arabic, L = Latin, E = number, S = between two parts ("·" or a gap), N = the rest.
        var kind = new char[n];
        bool any = false, parts = false;
        char first = 'N';
        for (int i = 0; i < n; i++)
        {
            char c = all[from + i];
            bool gap = c == ' ' && (i > 0 && all[from + i - 1] == ' ' || i < n - 1 && all[from + i + 1] == ' ');
            kind[i] = IsArabic(c) ? 'R' : IsDigit(c) ? 'E' : char.IsLetter(c) ? 'L' : c == '·' || gap ? 'S' : 'N';
            parts |= kind[i] == 'S';
            any |= kind[i] == 'R';
            if (first == 'N' && kind[i] is 'R' or 'L') first = first == 'N' ? kind[i] : first;
        }
        int page = arabicPage || first == 'R' && !parts ? 1 : 0; // a list of parts follows the page, a sentence its first word
        if (!any && page == 0) return order;
        for (int i = 1; i < n - 1; i++) // 12.5, 12:30, 26/12
            if (kind[i] == 'N' && kind[i - 1] == 'E' && kind[i + 1] == 'E' && ".,:/-".IndexOf(all[from + i]) >= 0) kind[i] = 'E';
        for (int i = 0; i < n; i++) // 80%, 45°, +5
            if (kind[i] == 'N' && "%°+#".IndexOf(all[from + i]) >= 0 && (i > 0 && kind[i - 1] == 'E' || i < n - 1 && kind[i + 1] == 'E')) kind[i] = 'E';
        char strong = page == 1 ? 'R' : 'L';
        for (int i = 0; i < n; i++) // a number after a Latin word belongs to it
        {
            if (kind[i] is 'R' or 'L') strong = kind[i];
            else if (kind[i] == 'S') strong = page == 1 ? 'R' : 'L';
            else if (kind[i] == 'E' && (strong == 'L' || Unit(kind, i))) kind[i] = 'L';
        }
        for (int i = 0; i < n; i++)
        {
            if (kind[i] == 'S') { level[i] = page; continue; }
            if (kind[i] != 'N') { level[i] = kind[i] == 'R' ? 1 : kind[i] == 'E' ? 2 : page == 1 ? 2 : 0; continue; }
            int end = i;
            while (end < n && kind[end] == 'N') end++;
            bool before = i == 0 || kind[i - 1] == 'S' ? page == 1 : kind[i - 1] != 'L', after = end == n || kind[end] == 'S' ? page == 1 : kind[end] != 'L';
            int l = before == after ? (before ? 1 : page == 1 ? 2 : 0) : page;
            for (; i < end; i++) level[i] = l;
            i--;
        }
        for (int l = 2; l >= 1; l--)
            for (int i = 0; i < n; i++)
            {
                if (level[i] < l) continue;
                int end = i;
                while (end < n && level[end] >= l) end++;
                order.Reverse(i, end - i);
                i = end;
            }
        return order;
    }
}
