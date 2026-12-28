using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IniaAi.FileFormats.Excel.CellCheck;

/// <summary>
/// Reads a formula as <c>xlsx-edit</c> reads it (agent-runtime <c>toolbelt/libreoffice/lok.py</c>): whether it reaches
/// outside the workbook, which newer functions lack the prefix Excel stores, and the text a shared formula gives a cell
/// of its group. The patterns are the tool's, so the check and the tool agree on every formula.
/// </summary>
internal sealed class FormulaReach
{
    private const string EMPTY_LITERAL = "\"\"";
    private const string DDE_COMMAND = "|";
    private const string OPEN_CALL = "(";
    private const string SHEET_SEPARATOR = "!";
    private const string OPEN_BRACKET = "[";
    private const string CLOSE_BRACKET = "]";
    private const string WORKSHEET_ONLY_PREFIX = "_xlfn._xlws.";
    private const string FUTURE_FUNCTION_PREFIX = "_xlfn.";
    private const string DOLLAR = "$";
    private const string SHEET = "sheet";
    private const string FIRST_COLUMN = "c1";
    private const string FIRST_ROW = "r1";
    private const string LAST_COLUMN = "c2";
    private const string LAST_ROW = "r2";
    private const string FIRST_LETTERS = "firstColumn";
    private const string LAST_LETTERS = "lastColumn";
    private const string FIRST_DIGITS = "firstRow";
    private const string LAST_DIGITS = "lastRow";
    private const string ANOTHER_WORKBOOK = "refers to another workbook";

    private static readonly RegexOptions _options = RegexOptions.CultureInvariant;

    private static readonly Regex _stringLiteral = new("\"(?:[^\"]|\"\")*\"", _options);

    // A name is matched with or without the brackets of a call, because Excel also passes a function by name
    // (_xleta.WEBSERVICE inside MAP).
    private static readonly Regex _outsideFunction = new(
        @"^(?:WEBSERVICE|HYPERLINK|RTD|CALL|REGISTER(?:\.ID)?|IMAGE|STOCKHISTORY|SQL\.REQUEST|CUBE[A-Z]*"
        + @"|TRANSLATE|DETECTLANGUAGE|COPILOT|IMPORTCSV|IMPORTTEXT|PY)$",
        _options | RegexOptions.IgnoreCase);

    private static readonly Regex _functionPrefixes = new(@"^(?:_xl[a-z]+\.)*", _options | RegexOptions.IgnoreCase);

    private static readonly Regex _cellReference = new(
        @"(?<![A-Za-z0-9_.\]])(?:(?<sheet>'(?:[^']|'')+'|[A-Za-z_][A-Za-z0-9_.]*)!)?"
        + @"(?<c1>\$?[A-Z]{1,3})(?<r1>\$?[0-9]+)(?::(?<c2>\$?[A-Z]{1,3})(?<r2>\$?[0-9]+))?"
        + @"(?![A-Za-z0-9_(\[])",
        _options);

    // [MS-XLSX] 2.2.2.3 and the functions it leaves out, as xlsx-edit lists them (agent-runtime ADR 0170).
    private static readonly HashSet<string> _futureFunctions = new(
        """
        ACOT ACOTH AGGREGATE ARABIC BASE BETA.DIST BETA.INV BINOM.DIST BINOM.DIST.RANGE BINOM.INV BITAND BITLSHIFT
        BITOR BITRSHIFT BITXOR BYCOL BYROW CEILING.MATH CEILING.PRECISE CHISQ.DIST CHISQ.DIST.RT CHISQ.INV
        CHISQ.INV.RT CHISQ.TEST CHOOSECOLS CHOOSEROWS COMBINA CONCAT CONFIDENCE.NORM CONFIDENCE.T COT COTH
        COVARIANCE.P COVARIANCE.S CSC CSCH DAYS DECIMAL DROP ERF.PRECISE ERFC.PRECISE EXPAND EXPON.DIST F.DIST
        F.DIST.RT F.INV F.INV.RT F.TEST FIELDVALUE FILTERXML FLOOR.MATH FLOOR.PRECISE FORECAST.ETS
        FORECAST.ETS.CONFINT FORECAST.ETS.SEASONALITY FORECAST.ETS.STAT FORECAST.LINEAR FORMULATEXT GAMMA
        GAMMA.DIST GAMMA.INV GAMMALN.PRECISE GAUSS HSTACK HYPGEOM.DIST IFNA IFS IMCOSH IMCOT IMCSC IMCSCH IMSEC
        IMSECH IMSINH IMTAN ISFORMULA ISOMITTED ISOWEEKNUM LAMBDA LET LOGNORM.DIST LOGNORM.INV MAKEARRAY MAP
        MAXIFS MINIFS MODE.MULT MODE.SNGL MUNIT NEGBINOM.DIST NORM.DIST NORM.INV NORM.S.DIST NORM.S.INV
        NUMBERVALUE PDURATION PERCENTILE.EXC PERCENTILE.INC PERCENTRANK.EXC PERCENTRANK.INC PERMUTATIONA PHI
        POISSON.DIST PQSOURCE PYTHON_STR PYTHON_TYPE PYTHON_TYPENAME QUARTILE.EXC QUARTILE.INC QUERYSTRING
        RANDARRAY RANK.AVG RANK.EQ REDUCE RRI SCAN SEC SECH SEQUENCE SHEET SHEETS SKEW.P SORTBY STDEV.P STDEV.S
        SWITCH T.DIST T.DIST.2T T.DIST.RT T.INV T.INV.2T T.TEST TAKE TEXTAFTER TEXTBEFORE TEXTJOIN TEXTSPLIT TOCOL
        TOROW UNICHAR UNICODE UNIQUE VAR.P VAR.S VSTACK WEBSERVICE WEIBULL.DIST WRAPCOLS WRAPROWS XLOOKUP XMATCH
        XOR Z.TEST
        ARRAYTOTEXT GROUPBY PERCENTOF PIVOTBY REGEXEXTRACT REGEXREPLACE REGEXTEST TRIMRANGE VALUETOTEXT
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> _worksheetOnlyFunctions = new(["FILTER", "SORT"], StringComparer.OrdinalIgnoreCase);

    // A whole-column or whole-row reference, which a shared formula does not move to its other cells.
    private static readonly Regex _wholeLine = new(
        @"(?<![A-Za-z0-9_.$])(?:(?<c1>\$?)(?<firstColumn>[A-Z]{1,3}):(?<c2>\$?)(?<lastColumn>[A-Z]{1,3})"
        + @"|(?<r1>\$?)(?<firstRow>[0-9]+):(?<r2>\$?)(?<lastRow>[0-9]+))(?![A-Za-z0-9_(])",
        _options);

    // The Unicode default-ignorable code points: a renderer shows none of them.
    private static readonly (int First, int Last)[] _defaultIgnorable =
    [
        (0x00AD, 0x00AD), (0x034F, 0x034F), (0x061C, 0x061C), (0x115F, 0x1160), (0x17B4, 0x17B5), (0x180B, 0x180F),
        (0x200B, 0x200F), (0x202A, 0x202E), (0x2060, 0x206F), (0x3164, 0x3164), (0xFE00, 0xFE0F), (0xFEFF, 0xFEFF),
        (0xFFA0, 0xFFA0), (0xFFF0, 0xFFF8), (0xE0000, 0xE0FFF),
    ];

    private readonly List<(WorkbookDefinedName Name, string Key, string? Sheet)> _names;
    private readonly HashSet<string> _tables;

    public FormulaReach(IReadOnlyList<WorkbookDefinedName> names, IReadOnlyList<string> tables)
    {
        _names = [.. names.Select(name => (name, Key(name.Name), name.Sheet is null ? null : Key(name.Sheet)))];
        _tables = new HashSet<string>(tables.Select(Key), StringComparer.Ordinal);
    }

    /// <summary>Why the formula reaches outside the workbook, in words that follow "the formula", or null when it does not.</summary>
    public string? Outside(string formula, string ownSheet)
    {
        return Outside(formula, Key(ownSheet), insideWorkbookName: false, new HashSet<(WorkbookDefinedName, string)>());
    }

    /// <summary>
    /// The newer functions the formula calls without the exact prefix Excel stores, which Excel shows as #NAME?: a bare
    /// <c>XLOOKUP</c>, or <c>_xlfn.FILTER</c> without <c>_xlws.</c>. Each is given as Excel stores it.
    /// </summary>
    public static IReadOnlyList<string> UnprefixedFunctions(string formula)
    {
        List<FormulaToken> tokens = Tokens(formula);
        List<string> found = [];
        for (int index = 0; index < tokens.Count; index++)
        {
            if (!IsCall(tokens, index))
            {
                continue;
            }

            string written = tokens[index].Text;
            string bare = _functionPrefixes.Replace(written, string.Empty).ToUpperInvariant();
            string? stored = _worksheetOnlyFunctions.Contains(bare) ? WORKSHEET_ONLY_PREFIX + bare
                : _futureFunctions.Contains(bare) ? FUTURE_FUNCTION_PREFIX + bare
                : null;
            if (stored is not null && !string.Equals(written, stored, StringComparison.OrdinalIgnoreCase) && !found.Contains(stored))
            {
                found.Add(stored);
            }
        }

        return found;
    }

    /// <summary>
    /// Whether the formula has a whole-column or whole-row reference with a relative end, such as <c>SUM(1:1)</c>, which
    /// <c>xlsx-edit</c> cannot move when it hands a shared formula to the group's next cell, and so refuses to.
    /// </summary>
    public static bool HasRelativeWholeLine(string formula)
    {
        string code = _stringLiteral.Replace(formula, EMPTY_LITERAL);
        foreach (Match match in _wholeLine.Matches(code))
        {
            bool absoluteColumns = match.Groups[FIRST_COLUMN].Value == DOLLAR && match.Groups[LAST_COLUMN].Value == DOLLAR;
            bool absoluteRows = match.Groups[FIRST_ROW].Value == DOLLAR && match.Groups[LAST_ROW].Value == DOLLAR;
            if (!absoluteColumns && !absoluteRows)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The formula a cell of a shared formula group holds: the group's text with its relative references moved by the cell's offset.</summary>
    public static string Shift(string formula, CellPosition master, CellPosition cell)
    {
        int columns = cell.Column - master.Column;
        int rows = cell.Row - master.Row;

        string Moved(Match match)
        {
            string sheet = match.Groups[SHEET].Success ? match.Groups[SHEET].Value + SHEET_SEPARATOR : string.Empty;
            string text = ShiftColumn(match.Groups[FIRST_COLUMN].Value, columns) + ShiftRow(match.Groups[FIRST_ROW].Value, rows);
            if (match.Groups[LAST_COLUMN].Success)
            {
                text += ":" + ShiftColumn(match.Groups[LAST_COLUMN].Value, columns) + ShiftRow(match.Groups[LAST_ROW].Value, rows);
            }

            return sheet + text;
        }

        return OutsideStrings(formula, code => _cellReference.Replace(code, Moved));
    }

    /// <summary>
    /// The formula with its relative whole columns and rows, such as <c>A:A</c>, moved from the first cell of a shared
    /// formula to <paramref name="cell"/> as Excel moves them. <see cref="Shift"/> leaves them, as the tool does.
    /// </summary>
    public static string ShiftWholeLines(string formula, CellPosition master, CellPosition cell)
    {
        int columns = cell.Column - master.Column;
        int rows = cell.Row - master.Row;

        string Moved(Match match)
        {
            string Line(string dollar, string name) => match.Groups[dollar].Value + match.Groups[name].Value;

            return match.Groups[FIRST_LETTERS].Success
                ? ShiftColumn(Line(FIRST_COLUMN, FIRST_LETTERS), columns) + ":" + ShiftColumn(Line(LAST_COLUMN, LAST_LETTERS), columns)
                : ShiftRow(Line(FIRST_ROW, FIRST_DIGITS), rows) + ":" + ShiftRow(Line(LAST_ROW, LAST_DIGITS), rows);
        }

        return OutsideStrings(formula, code => _wholeLine.Replace(code, Moved));
    }

    /// <summary>The formula with <paramref name="change"/> made to its code and its string literals kept.</summary>
    private static string OutsideStrings(string formula, Func<string, string> change)
    {
        string[] pieces = _stringLiteral.Split(formula);
        MatchCollection literals = _stringLiteral.Matches(formula);
        string moved = change(pieces[0]);
        for (int index = 0; index < literals.Count; index++)
        {
            moved += literals[index].Value + change(pieces[index + 1]);
        }

        return moved;
    }

    /// <summary>
    /// The same text a name has however it is written: Unicode compatibility composition (a decomposed accent, a
    /// fullwidth letter) and one case.
    /// </summary>
    private static string Key(string text)
    {
        return text.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    }

    private string? Outside(string formula, string scope, bool insideWorkbookName, HashSet<(WorkbookDefinedName Name, string Scope)> visited)
    {
        List<FormulaToken> tokens = Tokens(formula);
        if (InvisibleCharacter(tokens) is { } invisible)
        {
            return $"has an invisible character (U+{invisible:X4}) outside its strings, which can hide a name or a call";
        }

        if (tokens.Any(token => token.Kind == TokenKind.Other && token.Text == DDE_COMMAND))
        {
            return "runs a DDE command";
        }

        for (int index = 0; index < tokens.Count; index++)
        {
            // A table's columns follow the table's name (Table1[Amount]); any other bracket is a workbook index, as in
            // [1]Sheet1!A1 or [1]Sheet1:Sheet3!A1, wherever it sits.
            FormulaToken token = tokens[index];
            if ((token.Kind == TokenKind.Bracket && (index == 0 || tokens[index - 1].Kind != TokenKind.Name))
                || (token.Kind == TokenKind.Other && token.Text is OPEN_BRACKET or CLOSE_BRACKET)
                || (token.Kind == TokenKind.Sheet && (token.Text.Contains('[', StringComparison.Ordinal) || token.Text.Contains(']', StringComparison.Ordinal))))
            {
                return ANOTHER_WORKBOOK;
            }
        }

        for (int index = 0; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == TokenKind.Name && !IsFollowedBy(tokens, index, SHEET_SEPARATOR)
                && _functionPrefixes.Replace(Key(tokens[index].Text), string.Empty) is { } bare && _outsideFunction.IsMatch(bare))
            {
                return $"calls {bare}";
            }
        }

        for (int index = 1; index < tokens.Count; index++)
        {
            if (tokens[index].Kind == TokenKind.Bracket && !_tables.Contains(Key(tokens[index - 1].Text)))
            {
                return $"writes a bracket after {tokens[index - 1].Text}, which is not a table of the workbook";
            }
        }

        foreach ((string written, string? sheet) in NamesUsed(tokens))
        {
            string nameScope = sheet ?? scope;
            bool inside = sheet is null && insideWorkbookName;
            foreach ((WorkbookDefinedName name, string? nameSheet) in Candidates(written, nameScope, inside))
            {
                if (!visited.Add((name, nameScope)))
                {
                    continue;
                }

                if (Outside(name.Formula, nameSheet ?? nameScope, nameSheet is null, visited) is { } reach)
                {
                    return $"uses the defined name {name.Name}, which {reach}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The defined names the formula uses, each as its key with the key of the sheet written before it, if any. The
    /// workbook's own names are found in the formula's code, outside strings, quoted sheet names and brackets, so a name
    /// the tokens would split still counts; every name token counts as well, in case a name is used that the workbook
    /// does not define. A name before <c>!</c> is a sheet, and a name before a bracket a table, not a defined name.
    /// </summary>
    private HashSet<(string Name, string? Sheet)> NamesUsed(List<FormulaToken> tokens)
    {
        HashSet<(string Name, string? Sheet)> used = [];
        int start = 0;
        while (start < tokens.Count)
        {
            if (!IsCode(tokens[start]))
            {
                start++;
                continue;
            }

            int end = start;
            while (end < tokens.Count && IsCode(tokens[end]))
            {
                end++;
            }

            string code = Key(string.Concat(tokens.Skip(start).Take(end - start).Select(token => token.Text)));
            FormulaToken? before = start > 0 ? tokens[start - 1] : null;
            bool bracketAfter = end < tokens.Count && tokens[end].Kind == TokenKind.Bracket;
            foreach (string name in _names.Select(name => name.Key).Distinct(StringComparer.Ordinal))
            {
                for (int at = code.IndexOf(name, StringComparison.Ordinal); at >= 0;
                    at = at + 1 < code.Length ? code.IndexOf(name, at + 1, StringComparison.Ordinal) : -1)
                {
                    int after = at + name.Length;
                    if ((at > 0 && IsNameCharacter(code[at - 1]))
                        || (after < code.Length && (IsNameCharacter(code[after]) || code[after] == '!'))
                        || (after == code.Length && bracketAfter))
                    {
                        continue;
                    }

                    used.Add((name, SheetBefore(code, at, before)));
                }
            }

            start = end;
        }

        for (int index = 0; index < tokens.Count; index++)
        {
            // A name called with brackets is resolved too: a defined name can hold a LAMBDA.
            if (tokens[index].Kind != TokenKind.Name || IsFollowedBy(tokens, index, SHEET_SEPARATOR)
                || (index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Bracket))
            {
                continue;
            }

            string? sheet = index >= 2 && tokens[index - 1].Text == SHEET_SEPARATOR && tokens[index - 2].Kind is TokenKind.Sheet or TokenKind.Name
                ? Key(SheetCell.Unquote(tokens[index - 2].Text))
                : null;
            used.Add((Key(tokens[index].Text), sheet));
        }

        return used;
    }

    /// <summary>The key of the sheet written before the name at the position of the code, as in <c>Inputs!Rate</c>, or null when none is.</summary>
    private static string? SheetBefore(string code, int position, FormulaToken? tokenBefore)
    {
        if (position == 0 || code[position - 1] != '!')
        {
            return null;
        }

        int sheetStart = position - 1;
        while (sheetStart > 0 && IsNameCharacter(code[sheetStart - 1]))
        {
            sheetStart--;
        }

        if (sheetStart < position - 1)
        {
            return code[sheetStart..(position - 1)];
        }

        return sheetStart == 0 && tokenBefore is { Kind: TokenKind.Sheet } sheet ? Key(SheetCell.Unquote(sheet.Text)) : null;
    }

    /// <summary>
    /// The names a use of the name can mean, each with its sheet's key. From a cell or a sheet's own name it is the
    /// sheet's name, else the workbook's. Inside a workbook-level name Excel looks it up from the calling cell's sheet,
    /// so both the workbook's name and the calling sheet's name are checked. Every name with the same key is given,
    /// since two names can differ in the file and still reduce to one key (<c>Ｄａｔａ</c> and <c>Data</c>).
    /// </summary>
    private IEnumerable<(WorkbookDefinedName Name, string? Sheet)> Candidates(string name, string sheet, bool insideWorkbookName)
    {
        bool local = false;
        foreach ((WorkbookDefinedName candidate, string key, string? candidateSheet) in _names)
        {
            if (key == name && candidateSheet == sheet)
            {
                local = true;
                yield return (candidate, candidateSheet);
            }
        }

        if (local && !insideWorkbookName)
        {
            yield break;
        }

        foreach ((WorkbookDefinedName candidate, string key, string? candidateSheet) in _names)
        {
            if (key == name && candidateSheet is null)
            {
                yield return (candidate, null);
            }
        }
    }

    /// <summary>
    /// The first invisible character in the formula's code, outside its strings, quoted sheet names and brackets: a
    /// Unicode default-ignorable code point such as U+034F or U+200B, which can hide a name or a call from the check.
    /// </summary>
    public static int? InvisibleCharacter(string formula)
    {
        return InvisibleCharacter(Tokens(formula));
    }

    private static int? InvisibleCharacter(List<FormulaToken> tokens)
    {
        foreach (FormulaToken token in tokens.Where(IsCode))
        {
            foreach (Rune rune in token.Text.EnumerateRunes())
            {
                if (_defaultIgnorable.Any(range => rune.Value >= range.First && rune.Value <= range.Last))
                {
                    return rune.Value;
                }
            }
        }

        return null;
    }

    private static bool IsCode(FormulaToken token)
    {
        return token.Kind is TokenKind.Name or TokenKind.Number or TokenKind.Other;
    }

    private static bool IsNameStart(char character)
    {
        return char.IsLetter(character) || character == '\\' || char.IsSurrogate(character)
            || CharUnicodeInfo.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.ConnectorPunctuation;
    }

    private static bool IsNameCharacter(char character)
    {
        return IsNameStart(character) || char.IsNumber(character) || character is '.' or '?';
    }

    /// <summary>
    /// The formula read once from left to right: a string literal (<c>""</c> inside it), a quoted sheet name (<c>''</c>
    /// inside it), a bracket with the brackets inside it (<c>'</c> takes the next character as written), a number, a
    /// name, or any other single character. A quote or bracket that never closes is a character of its own, so what
    /// follows it is still read as code.
    /// </summary>
    private static List<FormulaToken> Tokens(string formula)
    {
        List<FormulaToken> tokens = [];
        int index = 0;
        while (index < formula.Length)
        {
            char character = formula[index];
            int end = character switch
            {
                '"' => Closing(formula, index, '"'),
                '\'' => Closing(formula, index, '\''),
                '[' => BracketEnd(formula, index),
                _ => -1,
            };
            TokenKind kind = character switch
            {
                '"' => TokenKind.String,
                '\'' => TokenKind.Sheet,
                _ => TokenKind.Bracket,
            };
            if (end < 0 && char.IsAsciiDigit(character))
            {
                kind = TokenKind.Number;
                end = NumberEnd(formula, index);
            }
            else if (end < 0 && IsNameStart(character))
            {
                kind = TokenKind.Name;
                end = index + 1;
                while (end < formula.Length && IsNameCharacter(formula[end]))
                {
                    end++;
                }
            }
            else if (end < 0)
            {
                kind = TokenKind.Other;
                end = index + 1;
            }

            tokens.Add(new FormulaToken(kind, formula[index..end], index));
            index = end;
        }

        return tokens;
    }

    private static int Closing(string formula, int start, char quote)
    {
        for (int index = start + 1; index < formula.Length; index++)
        {
            if (formula[index] != quote)
            {
                continue;
            }

            if (index + 1 < formula.Length && formula[index + 1] == quote)
            {
                index++;
                continue;
            }

            return index + 1;
        }

        return -1;
    }

    private static int BracketEnd(string formula, int start)
    {
        int depth = 0;
        for (int index = start; index < formula.Length; index++)
        {
            switch (formula[index])
            {
                case '\'':
                    index++;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    if (depth == 0)
                    {
                        return index + 1;
                    }

                    break;
            }
        }

        return -1;
    }

    private static int NumberEnd(string formula, int start)
    {
        int index = start;
        while (index < formula.Length && char.IsAsciiDigit(formula[index]))
        {
            index++;
        }

        if (index < formula.Length && formula[index] == '.')
        {
            index++;
            while (index < formula.Length && char.IsAsciiDigit(formula[index]))
            {
                index++;
            }
        }

        if (index + 1 < formula.Length && formula[index] is 'e' or 'E')
        {
            int exponent = formula[index + 1] is '+' or '-' ? index + 2 : index + 1;
            if (exponent < formula.Length && char.IsAsciiDigit(formula[exponent]))
            {
                index = exponent;
                while (index < formula.Length && char.IsAsciiDigit(formula[index]))
                {
                    index++;
                }
            }
        }

        return index;
    }

    private static bool IsCall(List<FormulaToken> tokens, int index)
    {
        return tokens[index].Kind == TokenKind.Name && IsFollowedBy(tokens, index, OPEN_CALL) && !(index > 0 && tokens[index - 1].Text == SHEET_SEPARATOR);
    }

    private static bool IsFollowedBy(List<FormulaToken> tokens, int index, string text)
    {
        return index + 1 < tokens.Count && tokens[index + 1].Text == text;
    }

    private static string ShiftColumn(string part, int delta)
    {
        if (part.StartsWith(DOLLAR, StringComparison.Ordinal) || delta == 0)
        {
            return part;
        }

        return CellPosition.Letters(CellPosition.ColumnOf(part) + delta);
    }

    /// <summary>A row moved by the offset; a row too long to be a number is left as written, since no sheet has it.</summary>
    private static string ShiftRow(string part, int delta)
    {
        if (part.StartsWith(DOLLAR, StringComparison.Ordinal) || delta == 0
            || !long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out long row) || row > long.MaxValue - int.MaxValue)
        {
            return part;
        }

        return (row + delta).ToString(CultureInfo.InvariantCulture);
    }

    private enum TokenKind
    {
        String,
        Sheet,
        Bracket,
        Number,
        Name,
        Other,
    }

    private readonly record struct FormulaToken(TokenKind Kind, string Text, int Index);
}
