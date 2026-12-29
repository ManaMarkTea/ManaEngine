using System.Text;

namespace ManaUI
{
    /// <summary>A coloured stretch of one line, as a <see cref="TextArea.LineColorizer"/> returns it.</summary>
    public readonly record struct TextSpanColor(int Start, int Length, Vector4 Color);

    /// <summary>A small coloured box drawn inline after <see cref="Column"/> of a line (a colour literal's preview, say).</summary>
    public readonly record struct TextSwatch(int Column, Vector4 Color);

    /// <summary>A span of the text to tint (a find match, say); <see cref="Active"/> marks the current one.</summary>
    public readonly record struct TextHighlight(int Start, int Length, bool Active);

    /// <summary>A click on a swatch: which line, the text index it follows, its colour, and where it is on screen (for placing a picker).</summary>
    public readonly record struct TextSwatchClick(int Line, int Index, Vector4 Color, UiRect Bounds);

    /// <summary>
    /// A multi-line code/text editor: monospace, line numbers, caret and selection across lines, undo and redo,
    /// auto-indent (braces open and close tidily), Tab indenting and scrolling.
    /// <para>
    /// Text is held with <c>\n</c> line ends and no tab characters (tabs become spaces as they come in), so an
    /// index into the text and a column on screen always agree. It never wraps: long lines scroll sideways, which
    /// is what code wants. <see cref="ErrorLine"/> marks a line red; <see cref="LineColorizer"/> lets the host
    /// colour tokens without ManaUI knowing any language.
    /// </para>
    /// </summary>
    public class TextArea : Control
    {
        private const int MaxUndo = 300;

        private readonly TextLayout _layout = new();
        private readonly List<int> _lineStarts = new() { 0 };
        private readonly Stack<Snapshot> _undo = new();
        private readonly Stack<Snapshot> _redo = new();

        private string _text = string.Empty;
        private int _caret;
        private int _anchor;
        private float _desiredX = -1.0f;
        private float _scrollX;
        private float _scrollY;
        private bool _revealCaret;
        private bool _selecting;
        private string? _lastEditKind;
        private int _errorLine;
        private bool _showLineNumbers = true;
        private int _tabSize = 4;

        private readonly record struct Snapshot(string Text, int Caret, int Anchor);

        public TextArea()
        {
            Focusable = true;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            ClipToBounds = true;
        }

        /// <summary>Raised after every edit, including undo and redo.</summary>
        public event EventHandler<string>? TextChanged;

        public string Text
        {
            get => _text;
            set
            {
                var normalized = Normalize(value ?? string.Empty);
                if (_text == normalized)
                {
                    return;
                }

                // Setting the text from outside is a fresh start, not something Ctrl+Z should walk back into.
                _undo.Clear();
                _redo.Clear();
                _lastEditKind = null;
                SetTextCore(normalized);
                _caret = Math.Clamp(_caret, 0, _text.Length);
                _anchor = _caret;
                InvalidateVisual();
                TextChanged?.Invoke(this, _text);
            }
        }

        public bool IsReadOnly { get; set; }

        /// <summary>
        /// When true, pressing Enter after a <c>{</c> that follows other text on its line moves the brace to a line of its own (Allman
        /// style), indented like the line it came from, and opens the block below it.
        /// </summary>
        public bool BraceOnNewLine { get; set; }

        private string? _editorFontFamily;
        private float? _editorFontSize;

        /// <summary>The editor's own font (a family name or a path to a font file) instead of the theme's monospace face; null uses the theme's.</summary>
        public string? EditorFontFamily
        {
            get => _editorFontFamily;
            set
            {
                _editorFontFamily = value;
                InvalidateVisual();
            }
        }

        /// <summary>The editor's own text size in logical pixels instead of the theme's; null uses the theme's.</summary>
        public float? EditorFontSize
        {
            get => _editorFontSize;
            set
            {
                _editorFontSize = value;
                InvalidateVisual();
            }
        }

        public int TabSize
        {
            get => _tabSize;
            set => _tabSize = Math.Clamp(value, 1, 16);
        }

        public bool ShowLineNumbers
        {
            get => _showLineNumbers;
            set => SetVisualProperty(ref _showLineNumbers, value);
        }

        /// <summary>1-based line to mark as holding an error; 0 for none.</summary>
        public int ErrorLine
        {
            get => _errorLine;
            set => SetVisualProperty(ref _errorLine, Math.Max(value, 0));
        }

        /// <summary>Optional: the coloured spans of one line (its text without the line end). Uncovered text uses the theme's colour.</summary>
        public Func<string, IReadOnlyList<TextSpanColor>>? LineColorizer { get; set; }

        private Func<string, IReadOnlyList<TextSwatch>>? _lineSwatches;
        private readonly Dictionary<string, IReadOnlyList<TextSwatch>> _swatchCache = new();

        /// <summary>
        /// Optional: inline swatches of one line, drawn after the given column and pushing the rest of the line along, so
        /// the caret, selection and clicks stay in step with what is seen. Results are cached per line text; set the
        /// property again to drop the cache when the rule itself changes.
        /// </summary>
        public Func<string, IReadOnlyList<TextSwatch>>? LineSwatches
        {
            get => _lineSwatches;
            set
            {
                _lineSwatches = value;
                _swatchCache.Clear();
                InvalidateVisual();
            }
        }

        /// <summary>Raised when a swatch is clicked, instead of the click moving the caret.</summary>
        public event EventHandler<TextSwatchClick>? SwatchClicked;

        private IReadOnlyList<TextSwatch> SwatchesFor(string text)
        {
            if (_lineSwatches == null || text.Length == 0)
            {
                return Array.Empty<TextSwatch>();
            }
            if (!_swatchCache.TryGetValue(text, out var found))
            {
                if (_swatchCache.Count > 4000)
                {
                    _swatchCache.Clear();
                }
                found = _lineSwatches(text).Where(sw => sw.Column >= 0 && sw.Column <= text.Length).OrderBy(sw => sw.Column).ToArray();
                _swatchCache[text] = found;
            }
            return found;
        }

        private static float SwatchSlot(ManaFont font)
        {
            return MathF.Round(font.LineHeight * 0.7f) + 8.0f;
        }

        // Width added before a column by the swatches on its line. A caret at a swatch's own column sits before it
        // (inclusive false); text that starts at that column is drawn after it (inclusive true).
        private float ExtraWidth(ManaFont font, string text, int column, bool inclusive)
        {
            var swatches = SwatchesFor(text);
            if (swatches.Count == 0)
            {
                return 0.0f;
            }

            var count = 0;
            foreach (var swatch in swatches)
            {
                if (swatch.Column < column || (inclusive && swatch.Column == column))
                {
                    count++;
                }
            }
            return count * SwatchSlot(font);
        }

        private UiRect SwatchRect(ManaFont font, string text, TextSwatch swatch, float originX, float y)
        {
            var size = MathF.Round(font.LineHeight * 0.7f);
            var x = originX + font.MeasureWidth(text.AsSpan(0, swatch.Column)) + ExtraWidth(font, text, swatch.Column, inclusive: false) + 4.0f;
            return new UiRect(x, y + (font.LineHeight - size) / 2.0f, size, size);
        }

        public override bool WantsAllKeyboardInput => true;

        /// <summary>
        /// False to keep the background still while the pointer is over the editor. A code editor that flashes whenever the
        /// mouse crosses it is distracting; the default stays true so the control matches TextBox.
        /// </summary>
        public bool ShowHoverTint { get; set; } = true;

        /// <summary>
        /// The caret's rectangle in root coordinates (where a completion popup belongs), or null before the first layout.
        /// Follows scrolling; the caret may be outside <see cref="UiElement.Bounds"/> if scrolled out of view.
        /// </summary>
        public UiRect? CaretBounds
        {
            get
            {
                if (ResolveFont() is not { } font)
                {
                    return null;
                }

                var area = TextRect(font);
                var line = LineOf(_caret);
                var x = area.X - _scrollX + XOf(font, line, _caret - _lineStarts[line]);
                var y = area.Y + line * font.LineHeight - _scrollY;
                return new UiRect(x, y, 1.0f, font.LineHeight);
            }
        }

        public int LineCount => _lineStarts.Count;

        public int CaretIndex
        {
            get => _caret;
            set
            {
                _caret = Math.Clamp(value, 0, _text.Length);
                _anchor = _caret;
                _desiredX = -1.0f;
                _revealCaret = true;
                InvalidateVisual();
            }
        }

        /// <summary>1-based, for a status line.</summary>
        public int CaretLine => LineOf(_caret) + 1;

        /// <summary>1-based, for a status line.</summary>
        public int CaretColumn => _caret - _lineStarts[LineOf(_caret)] + 1;

        public bool HasSelection => _anchor != _caret;
        public string SelectedText
        {
            get
            {
                if (!HasSelection)
                {
                    return string.Empty;
                }
                return _text.Substring(SelectionStart, SelectionLength);
            }
        }
        private int SelectionStart => Math.Min(_caret, _anchor);
        private int SelectionLength => Math.Abs(_caret - _anchor);

        /// <summary>Selects a span (caret at its end) and scrolls to it.</summary>
        public void Select(int start, int length)
        {
            _anchor = Math.Clamp(start, 0, _text.Length);
            _caret = Math.Clamp(start + length, 0, _text.Length);
            _desiredX = -1.0f;
            _revealCaret = true;
            InvalidateVisual();
        }

        private IReadOnlyList<TextHighlight>? _highlights;

        /// <summary>Spans drawn with a tint behind the text, shown even when the editor is not focused (a find box has the focus).</summary>
        public IReadOnlyList<TextHighlight>? Highlights
        {
            get => _highlights;
            set
            {
                _highlights = value;
                InvalidateVisual();
            }
        }

        public void SelectAll()
        {
            _anchor = 0;
            _caret = _text.Length;
            _revealCaret = true;
            InvalidateVisual();
        }

        /// <summary>Puts the caret at the start of a 1-based line and scrolls to it.</summary>
        public void GoToLine(int line)
        {
            CaretIndex = _lineStarts[Math.Clamp(line - 1, 0, _lineStarts.Count - 1)];
        }

        protected override Thickness ContentInset => Padding.IsZero ? Theme.ControlPadding : Padding;

        // ----- text model ------------------------------------------------------------------------------

        private string Normalize(string text)
        {
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (text.Contains('\t'))
            {
                text = text.Replace("\t", new string(' ', _tabSize));
            }
            return text;
        }

        private void SetTextCore(string text)
        {
            _text = text;
            _lineStarts.Clear();
            _lineStarts.Add(0);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                {
                    _lineStarts.Add(i + 1);
                }
            }
        }

        private int LineOf(int index)
        {
            var found = _lineStarts.BinarySearch(index);
            if (found >= 0)
            {
                return found;
            }
            return ~found - 1;
        }

        private int LineEnd(int line)
        {
            if (line + 1 < _lineStarts.Count)
            {
                return _lineStarts[line + 1] - 1;
            }
            return _text.Length;
        }

        private string LineText(int line)
        {
            var start = _lineStarts[line];
            return _text.Substring(start, LineEnd(line) - start);
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_';
        }

        // ----- edits -----------------------------------------------------------------------------------

        private void PushUndo(string? kind)
        {
            // A run of typing (or of deleting) is one undo step.
            if (kind == null || kind != _lastEditKind)
            {
                _undo.Push(new Snapshot(_text, _caret, _anchor));
                if (_undo.Count > MaxUndo)
                {
                    var keep = _undo.ToArray().Take(MaxUndo).Reverse().ToArray();
                    _undo.Clear();
                    foreach (var snapshot in keep)
                    {
                        _undo.Push(snapshot);
                    }
                }
            }
            _lastEditKind = kind;
            _redo.Clear();
        }

        /// <summary>Replaces a range and puts the caret at <paramref name="caretAfter"/>, as one edit.</summary>
        private void Edit(int start, int length, string insert, int caretAfter, string? kind = null)
        {
            if (IsReadOnly)
            {
                return;
            }

            PushUndo(kind);
            var builder = new StringBuilder(_text.Length - length + insert.Length);
            builder.Append(_text, 0, start).Append(insert).Append(_text, start + length, _text.Length - start - length);
            SetTextCore(builder.ToString());
            _caret = Math.Clamp(caretAfter, 0, _text.Length);
            _anchor = _caret;
            _desiredX = -1.0f;
            _revealCaret = true;
            InvalidateVisual();
            TextChanged?.Invoke(this, _text);
        }

        public void Copy()
        {
            if (HasSelection)
            {
                Clipboard.Text = SelectedText;
            }
        }

        public void Cut()
        {
            if (HasSelection && !IsReadOnly)
            {
                Clipboard.Text = SelectedText;
                DeleteSelection();
            }
        }

        public void Paste()
        {
            var pasted = Clipboard.Text;
            if (!IsReadOnly && !string.IsNullOrEmpty(pasted))
            {
                InsertText(pasted);
            }
        }

        public void Undo()
        {
            RestoreFrom(_undo, _redo);
        }

        public void Redo()
        {
            RestoreFrom(_redo, _undo);
        }

        public bool CanUndo => _undo.Count > 0 && !IsReadOnly;

        public bool CanRedo => _redo.Count > 0 && !IsReadOnly;

        /// <summary>Types text over the selection.</summary>
        public void InsertText(string text, string? kind = null)
        {
            text = Normalize(text);
            Edit(SelectionStart, SelectionLength, text, SelectionStart + text.Length, kind);
        }

        /// <summary>
        /// Replaces <paramref name="length"/> characters from <paramref name="start"/> and leaves the caret after the new text --
        /// for a host that completes the word being typed. One undo step.
        /// </summary>
        public void ReplaceRange(int start, int length, string text, string? kind = null)
        {
            start = Math.Clamp(start, 0, _text.Length);
            length = Math.Clamp(length, 0, _text.Length - start);
            text = Normalize(text);
            Edit(start, length, text, start + text.Length, kind);
        }

        private void DeleteSelection()
        {
            Edit(SelectionStart, SelectionLength, string.Empty, SelectionStart);
        }

        private void RestoreFrom(Stack<Snapshot> source, Stack<Snapshot> opposite)
        {
            if (source.Count == 0 || IsReadOnly)
            {
                return;
            }

            opposite.Push(new Snapshot(_text, _caret, _anchor));
            var snapshot = source.Pop();
            SetTextCore(snapshot.Text);
            _caret = Math.Clamp(snapshot.Caret, 0, _text.Length);
            _anchor = Math.Clamp(snapshot.Anchor, 0, _text.Length);
            _lastEditKind = null;
            _revealCaret = true;
            InvalidateVisual();
            TextChanged?.Invoke(this, _text);
        }

        private string LeadingWhitespace(int line)
        {
            var text = LineText(line);
            var count = 0;
            while (count < text.Length && text[count] == ' ')
            {
                count++;
            }
            return text.Substring(0, count);
        }

        private void InsertNewline()
        {
            var line = LineOf(SelectionStart);
            var indent = LeadingWhitespace(line);
            var before = _text.Substring(0, SelectionStart).TrimEnd(' ');
            var after = _text.Substring(SelectionStart + SelectionLength);

            // After an opening brace go one level deeper; if its closing brace is right there, give it its own line.
            if (before.EndsWith('{'))
            {
                var inner = indent + new string(' ', _tabSize);

                // Brace on its own line: a brace that follows code on its line moves down, so the line keeps only the code.
                var lineStart = _lineStarts[line];
                var lineBefore = _text.Substring(lineStart, SelectionStart - lineStart).TrimEnd(' ');
                var code = lineBefore.Substring(0, lineBefore.Length - 1).TrimEnd(' ');
                if (BraceOnNewLine && code.Trim().Length > 0)
                {
                    var from = lineStart + code.Length;
                    var opened = "\n" + indent + "{\n" + inner;
                    var caretAt = from + opened.Length;
                    if (after.StartsWith('}'))
                    {
                        opened += "\n" + indent;
                    }
                    Edit(from, SelectionStart + SelectionLength - from, opened, caretAt);
                    return;
                }

                if (after.StartsWith('}'))
                {
                    var insert = "\n" + inner + "\n" + indent;
                    Edit(SelectionStart, SelectionLength, insert, SelectionStart + 1 + inner.Length);
                    return;
                }
                indent = inner;
            }

            Edit(SelectionStart, SelectionLength, "\n" + indent, SelectionStart + 1 + indent.Length);
        }

        private void InsertTab()
        {
            var line = LineOf(SelectionStart);
            var column = SelectionStart - _lineStarts[line];
            var spaces = _tabSize - column % _tabSize;
            InsertText(new string(' ', spaces));
        }

        /// <summary>Indents or dedents every line the selection touches.</summary>
        private void ShiftLines(bool dedent)
        {
            var first = LineOf(SelectionStart);
            var last = LineOf(SelectionStart + SelectionLength);
            if (SelectionLength > 0 && SelectionStart + SelectionLength == _lineStarts[last] && last > first)
            {
                last--;
            }

            var builder = new StringBuilder();
            var anchor = _anchor;
            var caret = _caret;
            var rangeStart = _lineStarts[first];
            var rangeEnd = LineEnd(last);
            var delta = 0;
            for (var line = first; line <= last; line++)
            {
                var text = LineText(line);
                var lineStart = _lineStarts[line];
                if (dedent)
                {
                    var remove = 0;
                    while (remove < _tabSize && remove < text.Length && text[remove] == ' ')
                    {
                        remove++;
                    }
                    text = text.Substring(remove);
                    Shift(ref anchor, lineStart + delta, -remove);
                    Shift(ref caret, lineStart + delta, -remove);
                    delta -= remove;
                }
                else if (text.Length > 0)
                {
                    text = new string(' ', _tabSize) + text;
                    Shift(ref anchor, lineStart + delta, _tabSize);
                    Shift(ref caret, lineStart + delta, _tabSize);
                    delta += _tabSize;
                }

                if (line > first)
                {
                    builder.Append('\n');
                }
                builder.Append(text);
            }

            Edit(rangeStart, rangeEnd - rangeStart, builder.ToString(), caret);
            _anchor = Math.Clamp(anchor, 0, _text.Length);
        }

        // Moves an offset that sits at or after a line's start by the change made to that line.
        private static void Shift(ref int offset, int lineStart, int by)
        {
            if (offset >= lineStart)
            {
                offset = Math.Max(lineStart, offset + by);
            }
        }

        // ----- movement --------------------------------------------------------------------------------

        private void MoveCaret(int index, bool extend, bool keepDesiredX = false)
        {
            _caret = Math.Clamp(index, 0, _text.Length);
            if (!extend)
            {
                _anchor = _caret;
            }
            if (!keepDesiredX)
            {
                _desiredX = -1.0f;
            }
            _revealCaret = true;
            InvalidateVisual();
        }

        private int WordLeft(int index)
        {
            while (index > 0 && !IsWordChar(_text[index - 1]) && _text[index - 1] != '\n')
            {
                index--;
            }
            while (index > 0 && IsWordChar(_text[index - 1]))
            {
                index--;
            }
            if (index > 0 && index == _caret && _text[index - 1] == '\n')
            {
                index--;
            }
            return index;
        }

        private int WordRight(int index)
        {
            while (index < _text.Length && !IsWordChar(_text[index]) && _text[index] != '\n')
            {
                index++;
            }
            while (index < _text.Length && IsWordChar(_text[index]))
            {
                index++;
            }
            if (index < _text.Length && index == _caret && _text[index] == '\n')
            {
                index++;
            }
            return index;
        }

        private void MoveVertically(int lines, bool extend)
        {
            var font = ResolveFont();
            var line = LineOf(_caret);
            var target = line + lines;

            if (target < 0)
            {
                MoveCaret(0, extend);
                return;
            }
            if (target >= _lineStarts.Count)
            {
                MoveCaret(_text.Length, extend);
                return;
            }

            if (font == null)
            {
                return;
            }

            // Remembered, so passing over a short line and on to a long one returns to the original column.
            if (_desiredX < 0.0f)
            {
                _desiredX = XOf(font, line, _caret - _lineStarts[line]);
            }
            MoveCaret(_lineStarts[target] + ColumnAt(font, target, _desiredX), extend, keepDesiredX: true);
        }

        private void SmartHome(bool extend)
        {
            var line = LineOf(_caret);
            var start = _lineStarts[line];
            var firstText = start + LeadingWhitespace(line).Length;

            // First press goes to the first character, the next to the true start.
            if (_caret == firstText || firstText >= LineEnd(line))
            {
                MoveCaret(start, extend);
            }
            else
            {
                MoveCaret(firstText, extend);
            }
        }

        // ----- metrics ---------------------------------------------------------------------------------

        private ManaFont? ResolveFont()
        {
            var root = Root;
            if (root == null)
            {
                return null;
            }

            var size = _editorFontSize ?? ActiveTheme!.FontSize;
            if (_editorFontFamily != null)
            {
                try
                {
                    return root.Fonts.Get(_editorFontFamily, size, root.Scale);
                }
                catch (Exception)
                {
                    // The font asked for is not on this machine: fall back to the theme's.
                }
            }

            try
            {
                return root.Fonts.Get(ActiveTheme!.FontFamilyMono, size, root.Scale);
            }
            catch (Exception)
            {
                // A machine without the mono face still gets an editor, just not an aligned one.
                return root.Fonts.Get(ActiveTheme!.FontFamily, size, root.Scale);
            }
        }

        private float XOf(ManaFont font, int line, int column)
        {
            var text = LineText(line);
            column = Math.Clamp(column, 0, text.Length);
            return font.MeasureWidth(text.AsSpan(0, column)) + ExtraWidth(font, text, column, inclusive: false);
        }

        // The column whose boundary is nearest x; past a glyph's midpoint the caret belongs after it.
        private int ColumnAt(ManaFont font, int line, float x)
        {
            var text = LineText(line);
            var swatches = SwatchesFor(text);
            var slot = SwatchSlot(font);
            var next = 0;
            var width = 0.0f;
            for (var i = 0; i <= text.Length; i++)
            {
                // A swatch after column i sits between the caret positions i and i + 1.
                while (next < swatches.Count && swatches[next].Column == i)
                {
                    if (x < width + slot * 0.5f)
                    {
                        return i;
                    }
                    width += slot;
                    next++;
                }

                if (i == text.Length)
                {
                    break;
                }
                var advance = font.GetGlyph(text[i]).Advance;
                if (x < width + advance * 0.5f)
                {
                    return i;
                }
                width += advance;
            }
            return text.Length;
        }

        private float GutterWidth(ManaFont font)
        {
            if (!_showLineNumbers)
            {
                return 0.0f;
            }

            var digits = Math.Max(2, _lineStarts.Count.ToString().Length);
            return digits * font.GetGlyph('0').Advance + 20.0f;
        }

        private UiRect TextRect(ManaFont font)
        {
            var inner = Bounds.Deflate(ContentInset);
            var gutter = GutterWidth(font);
            return new UiRect(Bounds.X + gutter + 4.0f, inner.Y, MathF.Max(0.0f, Bounds.Right - Bounds.X - gutter - 4.0f - ContentInset.Right), inner.Height);
        }

        // ----- layout and rendering --------------------------------------------------------------------

        protected override Vector2 MeasureOverride(Vector2 availableSize)
        {
            var width = 320.0f;
            var height = 160.0f;
            if (!float.IsInfinity(availableSize.X))
            {
                width = availableSize.X;
            }
            if (!float.IsInfinity(availableSize.Y))
            {
                height = availableSize.Y;
            }
            return new Vector2(width, height);
        }

        protected override void OnRender(ManaUiDrawList drawList)
        {
            var theme = Theme;
            var font = ResolveFont();
            var enabled = IsEffectivelyEnabled;

            drawList.DrawBox(
                Bounds,
                BackgroundColor(enabled),
                IsFocused ? theme.Accent : theme.Border,
                theme.BorderThickness,
                theme.CornerRadius);

            if (font == null)
            {
                return;
            }

            var lineHeight = font.LineHeight;
            var area = TextRect(font);
            var gutter = GutterWidth(font);
            ClampScroll(font, area, lineHeight);

            var firstLine = Math.Max(0, (int)MathF.Floor(_scrollY / lineHeight));
            var lastLine = Math.Min(_lineStarts.Count - 1, (int)MathF.Floor((_scrollY + area.Height) / lineHeight));
            var caretLine = LineOf(_caret);

            if (_showLineNumbers)
            {
                drawList.FillRect(new UiRect(Bounds.X + 1.0f, Bounds.Y + 1.0f, gutter, Bounds.Height - 2.0f), theme.Surface);
            }

            for (var line = firstLine; line <= lastLine; line++)
            {
                var y = area.Y + line * lineHeight - _scrollY;
                var isError = line + 1 == _errorLine;
                var rowRect = new UiRect(Bounds.X + 1.0f, y, Bounds.Width - 2.0f, lineHeight);

                if (isError)
                {
                    drawList.FillRect(rowRect, theme.Danger.WithAlpha(0.20f));
                }
                else if (IsFocused && !HasSelection && line == caretLine)
                {
                    drawList.FillRect(rowRect, theme.Accent.WithAlpha(0.08f));
                }

                if (_showLineNumbers)
                {
                    DrawLineNumber(drawList, font, line, y, gutter, isError);
                }
            }

            drawList.PushClip(area);
            var originX = area.X - _scrollX;

            if (_highlights != null)
            {
                foreach (var highlight in _highlights)
                {
                    var tint = Theme.Accent.WithAlpha(0.22f);
                    if (highlight.Active)
                    {
                        tint = Theme.Accent.WithAlpha(0.55f);
                    }
                    DrawSpan(drawList, font, firstLine, lastLine, area, lineHeight, originX, highlight.Start, highlight.Start + highlight.Length, tint);
                }
            }

            if (HasSelection && IsFocused)
            {
                DrawSpan(drawList, font, firstLine, lastLine, area, lineHeight, originX, SelectionStart, SelectionStart + SelectionLength, Theme.Selected);
            }

            for (var line = firstLine; line <= lastLine; line++)
            {
                DrawLineText(drawList, font, line, originX, area.Y + line * lineHeight - _scrollY, lineHeight, enabled, area);
            }

            if (IsFocused && !HasSelection)
            {
                var caretX = originX + XOf(font, caretLine, _caret - _lineStarts[caretLine]);
                var caretY = area.Y + caretLine * lineHeight - _scrollY;
                drawList.FillRect(new UiRect(font.SnapToPixel(caretX), caretY, 1.0f, lineHeight), theme.Text);
            }

            drawList.PopClip();
        }

        private Vector4 BackgroundColor(bool enabled)
        {
            var color = Theme.Surface;
            if (enabled)
            {
                color = Theme.SurfaceAlt;
            }
            if (!ShowHoverTint)
            {
                return color;
            }
            return ApplyStateOverlay(color);
        }

        private void DrawLineNumber(ManaUiDrawList drawList, ManaFont font, int line, float y, float gutter, bool isError)
        {
            var label = (line + 1).ToString();
            var color = Theme.TextDisabled;
            if (isError)
            {
                color = Theme.Danger;
            }
            else if (line == LineOf(_caret) && IsFocused)
            {
                color = Theme.TextMuted;
            }

            _layout.Font = font;
            _layout.Text = label;
            var width = font.MeasureWidth(label);
            _layout.Render(drawList, new UiRect(Bounds.X + gutter - 10.0f - width, y, width + 2.0f, font.LineHeight), color);
        }

        private void DrawSpan(ManaUiDrawList drawList, ManaFont font, int firstLine, int lastLine, UiRect area, float lineHeight, float originX, int start, int end, Vector4 color)
        {
            var newlineWidth = font.GetGlyph(' ').Advance;

            for (var line = firstLine; line <= lastLine; line++)
            {
                var lineStart = _lineStarts[line];
                var lineEnd = LineEnd(line);
                if (end <= lineStart || start > lineEnd)
                {
                    continue;
                }

                var from = Math.Max(start, lineStart);
                var to = Math.Min(end, lineEnd);
                var x0 = XOf(font, line, from - lineStart);
                var x1 = XOf(font, line, to - lineStart);

                // A selection running on past the line end shows the newline as a space's width.
                if (end > lineEnd)
                {
                    x1 += newlineWidth;
                }
                if (x1 <= x0)
                {
                    continue;
                }

                drawList.FillRect(
                    new UiRect(originX + x0, area.Y + line * lineHeight - _scrollY, x1 - x0, lineHeight),
                    color);
            }
        }

        private void DrawLineText(ManaUiDrawList drawList, ManaFont font, int line, float originX, float y, float lineHeight, bool enabled, UiRect visible)
        {
            DrawLineRuns(drawList, font, line, originX, y, lineHeight, enabled, visible);

            var swatchLine = LineText(line);
            foreach (var swatch in SwatchesFor(swatchLine))
            {
                drawList.DrawBox(SwatchRect(font, swatchLine, swatch, originX, y), swatch.Color, Theme.Border, 1.0f, new CornerRadius(2.0f));
            }
        }

        // Colored runs left to right, measuring each once as the pen moves along: measuring every run from the line's start
        // was quadratic in its length, and a long generated line (hundreds of numbers, each its own color) took a second a
        // frame. Runs past the right of the view stop the line; runs scrolled off the left are measured but not drawn.
        private void DrawLineRuns(ManaUiDrawList drawList, ManaFont font, int line, float originX, float y, float lineHeight, bool enabled, UiRect visible)
        {
            var text = LineText(line);
            if (text.Length == 0)
            {
                return;
            }

            var baseColor = Theme.Text;
            if (!enabled)
            {
                baseColor = Theme.TextDisabled;
            }

            _layout.Font = font;
            var swatches = SwatchesFor(text);
            var slot = SwatchSlot(font);
            var nextSwatch = 0;
            var position = 0;
            var x = originX;

            // Where column `to` starts: the text since the last run, plus any swatch boxes at or before it (as XOf counts them).
            float Advance(int to)
            {
                if (to > position)
                {
                    if (position > 0)
                    {
                        x += font.GetKerning(text[position - 1], text[position]);
                    }
                    x += font.MeasureWidth(text.AsSpan(position, to - position));
                    position = to;
                }
                while (nextSwatch < swatches.Count && swatches[nextSwatch].Column <= to)
                {
                    x += slot;
                    nextSwatch++;
                }
                return x;
            }

            // False once the line has run off the right of the view.
            bool Run(int start, int end, Vector4 color)
            {
                var from = Advance(start);
                if (from > visible.Right)
                {
                    return false;
                }
                var to = Advance(end);
                if (to >= visible.X)
                {
                    _layout.Text = text.Substring(start, end - start);
                    _layout.Render(drawList, new UiRect(from, y, float.MaxValue / 4.0f, lineHeight), color);
                }
                return true;
            }

            var spans = LineColorizer?.Invoke(text);
            if (spans == null || spans.Count == 0)
            {
                Run(0, text.Length, baseColor);
                return;
            }

            var drawn = 0;
            foreach (var span in spans.OrderBy(s => s.Start))
            {
                var start = Math.Clamp(span.Start, drawn, text.Length);
                var end = Math.Clamp(span.Start + span.Length, start, text.Length);
                if (start > drawn && !Run(drawn, start, baseColor))
                {
                    return;
                }
                if (end > start && !Run(start, end, span.Color))
                {
                    return;
                }
                drawn = Math.Max(drawn, end);
            }

            if (drawn < text.Length)
            {
                Run(drawn, text.Length, baseColor);
            }
        }

        private float LongestLineWidth(ManaFont font)
        {
            var longest = 0;
            var longestLine = 0;
            for (var line = 0; line < _lineStarts.Count; line++)
            {
                var length = LineEnd(line) - _lineStarts[line];
                if (length > longest)
                {
                    longest = length;
                    longestLine = line;
                }
            }
            return XOf(font, longestLine, longest);
        }

        private void ClampScroll(ManaFont font, UiRect area, float lineHeight)
        {
            if (_revealCaret)
            {
                _revealCaret = false;
                var line = LineOf(_caret);
                var top = line * lineHeight;
                if (top < _scrollY)
                {
                    _scrollY = top;
                }
                else if (top + lineHeight > _scrollY + area.Height)
                {
                    _scrollY = top + lineHeight - area.Height;
                }

                var caretX = XOf(font, line, _caret - _lineStarts[line]);
                var margin = font.GetGlyph('0').Advance * 2.0f;
                if (caretX - _scrollX > area.Width - margin)
                {
                    _scrollX = caretX - area.Width + margin;
                }
                else if (caretX - _scrollX < 0.0f)
                {
                    _scrollX = MathF.Max(0.0f, caretX - margin);
                }
            }

            // A little room past the last line, as editors leave, so the end is not glued to the edge.
            var maxY = MathF.Max(0.0f, _lineStarts.Count * lineHeight - area.Height * 0.5f);
            var maxX = MathF.Max(0.0f, LongestLineWidth(font) - area.Width + 24.0f);
            _scrollY = Math.Clamp(_scrollY, 0.0f, maxY);
            _scrollX = Math.Clamp(_scrollX, 0.0f, maxX);
        }

        // ----- pointer ---------------------------------------------------------------------------------

        private int IndexAt(Vector2 position)
        {
            var font = ResolveFont();
            if (font == null)
            {
                return 0;
            }

            var area = TextRect(font);
            var line = Math.Clamp((int)MathF.Floor((position.Y - area.Y + _scrollY) / font.LineHeight), 0, _lineStarts.Count - 1);
            return _lineStarts[line] + ColumnAt(font, line, position.X - area.X + _scrollX);
        }

        private TextSwatchClick? HitSwatch(Vector2 position)
        {
            if (_lineSwatches == null || ResolveFont() is not { } font)
            {
                return null;
            }

            var area = TextRect(font);
            var line = (int)MathF.Floor((position.Y - area.Y + _scrollY) / font.LineHeight);
            if (line < 0 || line >= _lineStarts.Count)
            {
                return null;
            }

            var text = LineText(line);
            var originX = area.X - _scrollX;
            var y = area.Y + line * font.LineHeight - _scrollY;
            foreach (var swatch in SwatchesFor(text))
            {
                var rect = SwatchRect(font, text, swatch, originX, y);
                if (rect.Contains(position))
                {
                    return new TextSwatchClick(line, _lineStarts[line] + swatch.Column, swatch.Color, rect);
                }
            }
            return null;
        }

        protected override void OnPointerPressed(UiPointerEventArgs e)
        {
            if (e.Button != PointerButton.Left || !IsEffectivelyEnabled)
            {
                return;
            }

            Focus();
            if (HitSwatch(e.Position) is { } clicked)
            {
                SwatchClicked?.Invoke(this, clicked);
                return;
            }
            var index = IndexAt(e.Position);

            if (e.ClickCount >= 3)
            {
                var line = LineOf(index);
                _anchor = _lineStarts[line];
                _caret = Math.Min(LineEnd(line) + 1, _text.Length);
            }
            else if (e.ClickCount == 2)
            {
                var start = index;
                var end = index;
                while (start > 0 && IsWordChar(_text[start - 1]))
                {
                    start--;
                }
                while (end < _text.Length && IsWordChar(_text[end]))
                {
                    end++;
                }
                _anchor = start;
                _caret = end;
            }
            else
            {
                _caret = index;
                if (!e.Modifiers.HasFlag(UiModifiers.Shift))
                {
                    _anchor = _caret;
                }
                _selecting = true;
                CapturePointer();
            }

            _desiredX = -1.0f;
            _revealCaret = true;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerMoved(UiPointerEventArgs e)
        {
            if (!_selecting)
            {
                return;
            }

            _caret = IndexAt(e.Position);
            _desiredX = -1.0f;
            _revealCaret = true;
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerReleased(UiPointerEventArgs e)
        {
            if (_selecting)
            {
                _selecting = false;
                ReleasePointerCapture();
                e.Handled = true;
            }
        }

        protected override void OnPointerWheel(UiPointerWheelEventArgs e)
        {
            var font = ResolveFont();
            if (font == null)
            {
                return;
            }

            // Three lines a notch; Shift turns the wheel sideways.
            if (e.Modifiers.HasFlag(UiModifiers.Shift))
            {
                _scrollX -= e.Delta.Y * font.LineHeight * 3.0f;
            }
            else
            {
                _scrollY -= e.Delta.Y * font.LineHeight * 3.0f;
                _scrollX -= e.Delta.X * font.LineHeight * 3.0f;
            }
            InvalidateVisual();
            e.Handled = true;
        }

        // ----- keyboard --------------------------------------------------------------------------------

        protected override void OnTextInput(UiTextInputEventArgs e)
        {
            if (IsReadOnly || !IsEffectivelyEnabled)
            {
                return;
            }

            foreach (var character in e.Text)
            {
                if (character < ' ' && character != '\t')
                {
                    continue;
                }

                if (character == '}' && !HasSelection && TryDedentBeforeBrace())
                {
                    continue;
                }

                // A selection is replaced as its own step; the characters after it join one typing run.
                var kind = "type";
                if (HasSelection)
                {
                    kind = null;
                }
                InsertText(character.ToString(), kind);
            }
            e.Handled = true;
        }

        // Typing } on a line holding only indent pulls it back one level, so it lines up with its opener.
        private bool TryDedentBeforeBrace()
        {
            var line = LineOf(_caret);
            var start = _lineStarts[line];
            var before = _text.Substring(start, _caret - start);
            if (before.Length < _tabSize || before.Any(c => c != ' '))
            {
                return false;
            }

            var remove = before.Length % _tabSize;
            if (remove == 0)
            {
                remove = _tabSize;
            }
            Edit(_caret - remove, remove, "}", _caret - remove + 1);
            return true;
        }

        protected override void OnKeyDown(UiKeyEventArgs e)
        {
            if (!IsEffectivelyEnabled)
            {
                return;
            }

            var shift = e.Modifiers.HasFlag(UiModifiers.Shift);
            var control = e.Modifiers.HasFlag(UiModifiers.Control) || e.Modifiers.HasFlag(UiModifiers.Meta);
            var line = LineOf(_caret);
            var pageLines = 10;
            if (ResolveFont() is { } font)
            {
                pageLines = Math.Max(1, (int)(TextRect(font).Height / font.LineHeight) - 1);
            }

            switch (e.Key)
            {
                case UiKey.Left:
                    if (HasSelection && !shift && !control)
                    {
                        MoveCaret(SelectionStart, false);
                    }
                    else if (control)
                    {
                        MoveCaret(WordLeft(_caret), shift);
                    }
                    else
                    {
                        MoveCaret(_caret - 1, shift);
                    }
                    break;

                case UiKey.Right:
                    if (HasSelection && !shift && !control)
                    {
                        MoveCaret(SelectionStart + SelectionLength, false);
                    }
                    else if (control)
                    {
                        MoveCaret(WordRight(_caret), shift);
                    }
                    else
                    {
                        MoveCaret(_caret + 1, shift);
                    }
                    break;

                case UiKey.Up:
                    MoveVertically(-1, shift);
                    break;
                case UiKey.Down:
                    MoveVertically(1, shift);
                    break;
                case UiKey.PageUp:
                    MoveVertically(-pageLines, shift);
                    break;
                case UiKey.PageDown:
                    MoveVertically(pageLines, shift);
                    break;

                case UiKey.Home when control:
                    MoveCaret(0, shift);
                    break;
                case UiKey.End when control:
                    MoveCaret(_text.Length, shift);
                    break;
                case UiKey.Home:
                    SmartHome(shift);
                    break;
                case UiKey.End:
                    MoveCaret(LineEnd(line), shift);
                    break;

                case UiKey.A when control:
                    SelectAll();
                    break;
                case UiKey.C when control:
                    Copy();
                    break;
                case UiKey.X when control && !IsReadOnly:
                    Cut();
                    break;
                case UiKey.V when control && !IsReadOnly:
                    Paste();
                    break;

                case UiKey.Z when control && shift:
                    Redo();
                    break;
                case UiKey.Z when control:
                    Undo();
                    break;
                case UiKey.Y when control:
                    Redo();
                    break;

                case UiKey.Enter when !IsReadOnly:
                    InsertNewline();
                    break;

                case UiKey.Tab when !IsReadOnly:
                    if (shift)
                    {
                        ShiftLines(dedent: true);
                    }
                    else if (HasSelection && LineOf(SelectionStart) != LineOf(SelectionStart + SelectionLength))
                    {
                        ShiftLines(dedent: false);
                    }
                    else
                    {
                        InsertTab();
                    }
                    break;

                case UiKey.Backspace when !IsReadOnly:
                    Backspace(control);
                    break;
                case UiKey.Delete when !IsReadOnly:
                    if (HasSelection)
                    {
                        DeleteSelection();
                    }
                    else if (_caret < _text.Length)
                    {
                        var end = _caret + 1;
                        if (control)
                        {
                            end = WordRight(_caret);
                        }
                        Edit(_caret, end - _caret, string.Empty, _caret, "delete");
                    }
                    break;

                case UiKey.Escape:
                    Root?.FocusManager.Focus(null);
                    break;

                default:
                    return;
            }

            InvalidateVisual();
            e.Handled = true;
        }

        private void Backspace(bool control)
        {
            if (HasSelection)
            {
                DeleteSelection();
                return;
            }
            if (_caret == 0)
            {
                return;
            }

            var line = LineOf(_caret);
            var start = _lineStarts[line];
            var before = _text.Substring(start, _caret - start);

            // Only indent before the caret: take away a whole level at once, back to the previous tab stop.
            if (!control && before.Length > 0 && before.All(c => c == ' '))
            {
                var remove = before.Length % _tabSize;
                if (remove == 0)
                {
                    remove = _tabSize;
                }
                Edit(_caret - remove, remove, string.Empty, _caret - remove, "delete");
                return;
            }

            var from = _caret - 1;
            if (control)
            {
                from = WordLeft(_caret);
            }
            Edit(from, _caret - from, string.Empty, from, "delete");
        }

        protected override void OnLostFocus()
        {
            _selecting = false;
            _lastEditKind = null;
            InvalidateVisual();
        }

        protected override void OnGotFocus()
        {
            InvalidateVisual();
        }

        /// <summary>The clipboard copy, cut and paste go through; shared with <see cref="TextBox"/> so a host sets it once.</summary>
        public static IUiClipboard Clipboard
        {
            get => TextBox.Clipboard;
            set => TextBox.Clipboard = value;
        }
    }
}
