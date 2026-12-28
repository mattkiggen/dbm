using DotSchema.Core.Exceptions;

namespace DotSchema.Core.Expressions;

/// <summary>
/// Recursive-descent boolean expression evaluator supporting <c>AND</c>, <c>OR</c>,
/// <c>NOT</c>, <c>!</c>, parentheses <c>( )</c>, and comma-separated <c>OR</c> lists.
/// </summary>
public static class BooleanExpressionEvaluator
{
    public static bool Evaluate(string expression, IReadOnlySet<string> activeTerms)
    {
        ArgumentNullException.ThrowIfNull(activeTerms);
        if (string.IsNullOrWhiteSpace(expression))
        {
            return true;
        }

        var tokens = Tokenize(expression);
        if (tokens.Count == 0)
        {
            return true;
        }

        var parser = new Parser(tokens, activeTerms);
        var result = parser.ParseOr();
        if (!parser.IsAtEnd)
        {
            throw new ConfigurationException($"Unexpected token '{parser.Current.Value}' in boolean expression '{expression}'.");
        }

        return result;
    }

    public static IReadOnlyList<string> ParseTermList(string? commaSeparated)
    {
        if (string.IsNullOrWhiteSpace(commaSeparated))
        {
            return [];
        }

        var list = new List<string>();
        foreach (var part in commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0)
            {
                list.Add(part);
            }
        }

        return list;
    }

    private enum TokenKind
    {
        Identifier,
        And,
        Or,
        Not,
        LParen,
        RParen,
        Comma
    }

    private readonly record struct Token(TokenKind Kind, string Value);

    private static List<Token> Tokenize(string input)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < input.Length)
        {
            var ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            switch (ch)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.LParen, "("));
                    i++;
                    break;
                case ')':
                    tokens.Add(new Token(TokenKind.RParen, ")"));
                    i++;
                    break;
                case ',':
                    tokens.Add(new Token(TokenKind.Comma, ","));
                    i++;
                    break;
                case '!':
                    tokens.Add(new Token(TokenKind.Not, "!"));
                    i++;
                    break;
                case '"' or '\'':
                {
                    var quote = ch;
                    i++;
                    var start = i;
                    while (i < input.Length && input[i] != quote)
                    {
                        i++;
                    }

                    if (i >= input.Length)
                    {
                        throw new ConfigurationException($"Unterminated quoted term in boolean expression '{input}'.");
                    }

                    var value = input[start..i];
                    i++; // consume closing quote
                    tokens.Add(new Token(TokenKind.Identifier, value));
                    break;
                }
                default:
                {
                    var start = i;
                    while (i < input.Length && !char.IsWhiteSpace(input[i]) &&
                           input[i] is not ('(' or ')' or ',' or '!'))
                    {
                        i++;
                    }

                    var word = input[start..i];
                    if (word.Equals("AND", StringComparison.OrdinalIgnoreCase))
                    {
                        tokens.Add(new Token(TokenKind.And, word));
                    }
                    else if (word.Equals("OR", StringComparison.OrdinalIgnoreCase))
                    {
                        tokens.Add(new Token(TokenKind.Or, word));
                    }
                    else if (word.Equals("NOT", StringComparison.OrdinalIgnoreCase))
                    {
                        tokens.Add(new Token(TokenKind.Not, word));
                    }
                    else
                    {
                        tokens.Add(new Token(TokenKind.Identifier, word));
                    }

                    break;
                }
            }
        }

        return tokens;
    }

    private sealed class Parser
    {
        private readonly List<Token> _tokens;
        private readonly IReadOnlySet<string> _activeTerms;
        private int _index;

        public Parser(List<Token> tokens, IReadOnlySet<string> activeTerms)
        {
            _tokens = tokens;
            _activeTerms = activeTerms;
        }

        public bool IsAtEnd => _index >= _tokens.Count;
        public Token Current => _tokens[_index];

        public bool ParseOr()
        {
            var left = ParseAnd();
            while (!IsAtEnd && (Current.Kind == TokenKind.Or || Current.Kind == TokenKind.Comma))
            {
                _index++;
                var right = ParseAnd();
                left = left || right;
            }

            return left;
        }

        private bool ParseAnd()
        {
            var left = ParseNot();
            while (!IsAtEnd && Current.Kind == TokenKind.And)
            {
                _index++;
                var right = ParseNot();
                left = left && right;
            }

            return left;
        }

        private bool ParseNot()
        {
            if (!IsAtEnd && Current.Kind == TokenKind.Not)
            {
                _index++;
                return !ParseNot();
            }

            return ParsePrimary();
        }

        private bool ParsePrimary()
        {
            if (IsAtEnd)
            {
                throw new ConfigurationException("Unexpected end of boolean expression.");
            }

            if (Current.Kind == TokenKind.LParen)
            {
                _index++;
                var value = ParseOr();
                if (IsAtEnd || Current.Kind != TokenKind.RParen)
                {
                    throw new ConfigurationException("Missing closing parenthesis ')' in boolean expression.");
                }

                _index++;
                return value;
            }

            if (Current.Kind == TokenKind.Identifier)
            {
                var term = Current.Value;
                _index++;
                return _activeTerms.Contains(term);
            }

            throw new ConfigurationException($"Unexpected token '{Current.Value}' in boolean expression.");
        }
    }
}
