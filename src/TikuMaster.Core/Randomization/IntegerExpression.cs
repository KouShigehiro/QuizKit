using System.Globalization;

namespace TikuMaster.Core.Randomization;

/// <summary>整数四则表达式求值器，仅支持 + - * / % 与括号，并限制结果边界。</summary>
internal static class IntegerExpression
{
    private const long MaxAbsResult = 1_000_000_000;

    public static bool TryEvaluate(string expression, IReadOnlyDictionary<string, string> variables, out long result, out string? error)
    {
        try
        {
            var parser = new Parser(expression, variables);
            var value = parser.Parse();
            if (value < -MaxAbsResult || value > MaxAbsResult)
                throw new EvalException("表达式结果超出允许范围");
            result = value;
            error = null;
            return true;
        }
        catch (EvalException ex)
        {
            result = 0;
            error = ex.Message;
            return false;
        }
        catch (OverflowException)
        {
            result = 0;
            error = "表达式计算溢出";
            return false;
        }
    }

    private sealed class EvalException : Exception
    {
        public EvalException(string message) : base(message) { }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private readonly IReadOnlyDictionary<string, string> _variables;
        private int _pos;

        public Parser(string text, IReadOnlyDictionary<string, string> variables)
        {
            _text = text ?? string.Empty;
            _variables = variables;
        }

        public long Parse()
        {
            var value = ParseExpression();
            SkipWhitespace();
            if (_pos != _text.Length)
                throw new EvalException("表达式包含无法识别的内容");
            return value;
        }

        private long ParseExpression()
        {
            var value = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (_pos >= _text.Length) break;
                var op = _text[_pos];
                if (op != '+' && op != '-') break;
                _pos++;
                var right = ParseTerm();
                value = op == '+' ? checked(value + right) : checked(value - right);
            }
            return value;
        }

        private long ParseTerm()
        {
            var value = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (_pos >= _text.Length) break;
                var op = _text[_pos];
                if (op != '*' && op != '/' && op != '%') break;
                _pos++;
                var right = ParseUnary();
                if (op == '*')
                {
                    value = checked(value * right);
                }
                else
                {
                    if (right == 0) throw new EvalException("表达式除数不能为 0");
                    if (op == '/' && value % right != 0) throw new EvalException("表达式除法必须整除");
                    value = op == '/' ? value / right : value % right;
                }
            }
            return value;
        }

        private long ParseUnary()
        {
            SkipWhitespace();
            if (_pos < _text.Length && _text[_pos] == '+')
            {
                _pos++;
                return ParseUnary();
            }
            if (_pos < _text.Length && _text[_pos] == '-')
            {
                _pos++;
                return checked(-ParseUnary());
            }
            return ParsePrimary();
        }

        private long ParsePrimary()
        {
            SkipWhitespace();
            if (_pos >= _text.Length) throw new EvalException("表达式不完整");
            var ch = _text[_pos];
            if (ch == '(')
            {
                _pos++;
                var value = ParseExpression();
                SkipWhitespace();
                if (_pos >= _text.Length || _text[_pos] != ')') throw new EvalException("表达式括号不匹配");
                _pos++;
                return value;
            }
            if (char.IsDigit(ch))
            {
                var start = _pos;
                while (_pos < _text.Length && char.IsDigit(_text[_pos])) _pos++;
                var token = _text[start.._pos];
                if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var literal))
                    throw new EvalException("表达式数字超出范围");
                if (literal > MaxAbsResult) throw new EvalException("表达式数字超出允许范围");
                return literal;
            }
            if (char.IsLetter(ch) || ch == '_')
            {
                var start = _pos;
                while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
                var name = _text[start.._pos];
                if (!_variables.TryGetValue(name, out var raw))
                    throw new EvalException($"表达式引用了未定义的变量 {name}");
                if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    throw new EvalException($"变量 {name} 不是整数，无法参与计算");
                if (value < -MaxAbsResult || value > MaxAbsResult)
                    throw new EvalException("变量取值超出允许范围");
                return value;
            }
            throw new EvalException("表达式包含无法识别的字符");
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }
    }
}
