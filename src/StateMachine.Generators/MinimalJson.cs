using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace StateMachine.Generators;

internal readonly record struct TextRange(int Start, int Length);

internal static class MinimalJson
{
    internal const int MaxDepth = 64;

    public static JsonValue Parse(string text, out string? error) =>
        Parse(text, out error, out _);

    public static JsonValue Parse(string text, out string? error, out TextRange errorSpan)
    {
        var reader = new Reader(text);
        try
        {
            var value = reader.ReadValue();
            reader.SkipWhitespace();
            if (!reader.AtEnd)
            {
                error = $"JSON 結尾後存在多余內容（位置 {reader.Position}）。";
                errorSpan = new TextRange(reader.Position, 1);
                return JsonValue.Null;
            }

            error = null;
            errorSpan = default;
            return value;
        }
        catch (JsonParseException ex)
        {
            error = ex.Message;
            errorSpan = new TextRange(ex.Position, 1);
            return JsonValue.Null;
        }
    }

    private sealed class JsonParseException(string message, int position) : Exception(message)
    {
        public int Position { get; } = position;
    }

    private sealed class Reader(string text)
    {
        private readonly string _text = text;
        private int _position;
        private int _depth;

        public int Position => _position;

        public bool AtEnd => _position >= _text.Length;

        public void SkipWhitespace()
        {
            while (_position < _text.Length)
            {
                var c = _text[_position];
                if (c is ' ' or '\t' or '\r' or '\n')
                    _position++;
                else
                    break;
            }
        }

        public JsonValue ReadValue()
        {
            SkipWhitespace();
            if (AtEnd)
                throw new JsonParseException("JSON 內容在值結束前即终止。", _position);

            var start = _position;
            return _text[_position] switch
            {
                '{' => ReadObject(),
                '[' => ReadArray(),
                '"' => ReadStringValue(start),
                't' => ReadLiteral("true", true),
                'f' => ReadLiteral("false", false),
                'n' => ReadLiteral("null", null),
                _ => ReadNumber(),
            };
        }

        private JsonValue ReadStringValue(int start)
        {
            var text = ReadString();
            return new JsonValue(JsonKind.String, text: text, span: new TextRange(start, _position - start));
        }

        private JsonValue ReadObject()
        {
            if (++_depth > MaxDepth)
                throw new JsonParseException($"JSON 巢狀深度超過上限 {MaxDepth}。", _position);

            try
            {
                var start = _position;
                Expect('{');
                var map = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
                SkipWhitespace();
                if (Peek() == '}')
                {
                    _position++;
                    return new JsonValue(JsonKind.Object, map: map, span: new TextRange(start, _position - start));
                }

                while (true)
                {
                    SkipWhitespace();
                    var key = ReadString();
                    SkipWhitespace();
                    Expect(':');
                    map[key] = ReadValue();
                    SkipWhitespace();
                    var errPos = _position;
                    var c = Peek();
                    _position++;
                    if (c == '}')
                        return new JsonValue(JsonKind.Object, map: map, span: new TextRange(start, _position - start));
                    if (c != ',')
                        throw new JsonParseException($"物件缺少 ',' 或 '}}'（位置 {errPos}）。", errPos);
                }
            }
            finally
            {
                _depth--;
            }
        }

        private JsonValue ReadArray()
        {
            if (++_depth > MaxDepth)
                throw new JsonParseException($"JSON 巢狀深度超過上限 {MaxDepth}。", _position);

            try
            {
                var start = _position;
                Expect('[');
                var list = new List<JsonValue>();
                SkipWhitespace();
                if (Peek() == ']')
                {
                    _position++;
                    return new JsonValue(JsonKind.Array, list: list, span: new TextRange(start, _position - start));
                }

                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    var errPos = _position;
                    var c = Peek();
                    _position++;
                    if (c == ']')
                        return new JsonValue(JsonKind.Array, list: list, span: new TextRange(start, _position - start));
                    if (c != ',')
                        throw new JsonParseException($"陣列缺少 ',' 或 ']'（位置 {errPos}）。", errPos);
                }
            }
            finally
            {
                _depth--;
            }
        }

        private string ReadString()
        {
            var start = _position;
            Expect('"');
            var builder = new StringBuilder();
            while (true)
            {
                if (AtEnd)
                    throw new JsonParseException("字串缺少結束引號。", start);

                var c = _text[_position++];
                switch (c)
                {
                    case '"':
                        return builder.ToString();
                    case '\\':
                        ReadEscape(builder);
                        break;
                    default:
                        builder.Append(c);
                        break;
                }
            }
        }

        private void ReadEscape(StringBuilder builder)
        {
            if (AtEnd)
                throw new JsonParseException("跳脫字元不完整。", _position);

            var c = _text[_position++];
            switch (c)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u':
                    var code = ReadHex4();
                    if (char.IsHighSurrogate((char)code)
                        && _position + 1 < _text.Length
                        && _text[_position] == '\\' && _text[_position + 1] == 'u')
                    {
                        _position += 2;
                        var low = ReadHex4();
                        if (char.IsLowSurrogate((char)low))
                        {
                            builder.Append(char.ConvertToUtf32((char)code, (char)low));
                            return;
                        }
                    }

                    builder.Append((char)code);
                    break;
                default:
                    throw new JsonParseException($"未知跳脫字元 '\\{c}'（位置 {_position - 1}）。", _position - 1);
            }
        }

        private int ReadHex4()
        {
            if (_position + 4 > _text.Length)
                throw new JsonParseException("\\u 跳脫 needing 4 個 hex 數字但提前結束。", _position);

            var hex = _text.Substring(_position, 4);
            if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                throw new JsonParseException($"无效 \\u 跳脫 '{hex}'。", _position);

            _position += 4;
            return code;
        }

        private JsonValue ReadLiteral(string literal, object? payload)
        {
            var start = _position;
            if (_position + literal.Length > _text.Length
                || string.CompareOrdinal(_text, _position, literal, 0, literal.Length) != 0)
                throw new JsonParseException($"预期字面量 '{literal}'（位置 {_position}）。", _position);

            _position += literal.Length;
            var span = new TextRange(start, literal.Length);
            return new JsonValue(payload is null ? JsonKind.Null : (payload is true ? JsonKind.True : JsonKind.False), span: span);
        }

        private JsonValue ReadNumber()
        {
            var start = _position;
            while (_position < _text.Length && "+-0123456789.eE".IndexOf(_text[_position]) >= 0)
                _position++;

            if (_position == start)
                throw new JsonParseException($"无法解析的值（位置 {_position}）。", _position);

            var raw = _text.Substring(start, _position - start);
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                return new JsonValue(JsonKind.Number, number: d, span: new TextRange(start, _position - start));

            throw new JsonParseException($"无效数字 '{raw}'（位置 {start}）。", start);
        }

        private char Peek()
        {
            if (AtEnd)
                throw new JsonParseException("JSON 内容意外結束。", _position);
            return _text[_position];
        }

        private void Expect(char expected)
        {
            if (Peek() != expected)
                throw new JsonParseException($"预期 '{expected}' 但發現 '{Peek()}'（位置 {_position}）。", _position);
            _position++;
        }
    }
}

internal enum JsonKind
{
    Null,
    True,
    False,
    Number,
    String,
    Array,
    Object,
}

internal sealed class JsonValue
{
    public JsonValue(JsonKind kind) => Kind = kind;

    internal JsonValue(JsonKind kind, Dictionary<string, JsonValue>? map = null, List<JsonValue>? list = null, double? number = null, string? text = null, TextRange span = default)
    {
        Kind = kind;
        Map = map;
        List = list;
        Number = number;
        Text = text;
        Span = span;
    }

    public JsonKind Kind { get; }

    public Dictionary<string, JsonValue>? Map { get; }

    public List<JsonValue>? List { get; }

    public double? Number { get; }

    public string? Text { get; }

    public TextRange Span { get; }

    public static JsonValue Null { get; } = new(JsonKind.Null);

    public bool TryGetObject(out Dictionary<string, JsonValue> value)
    {
        if (Kind == JsonKind.Object && Map is not null)
        {
            value = Map;
            return true;
        }

        value = null!;
        return false;
    }

    public bool TryGetString(out string value)
    {
        if (Kind == JsonKind.String && Text is not null)
        {
            value = Text;
            return true;
        }

        value = string.Empty;
        return false;
    }

    public bool TryGetArray(out List<JsonValue> value)
    {
        if (Kind == JsonKind.Array && List is not null)
        {
            value = List;
            return true;
        }

        value = null!;
        return false;
    }

    public bool TryGetNumber(out double value)
    {
        if (Kind == JsonKind.Number && Number.HasValue)
        {
            value = Number.Value;
            return true;
        }

        value = 0;
        return false;
    }
}