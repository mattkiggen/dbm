using System.Collections.Concurrent;
using DotSchema.Core.Exceptions;

namespace DotSchema.Core.Expressions;

/// <summary>
/// Recursive-descent boolean expression evaluator supporting <c>AND</c>, <c>OR</c>,
/// <c>NOT</c>, <c>!</c>, parentheses <c>( )</c>, and comma-separated <c>OR</c> lists.
/// Caches parsed ASTs and term lists for zero-reparse repeated evaluations.
/// </summary>
public static class BooleanExpressionEvaluator
{
    private const int MaxCacheSize = 512;

    private static readonly ConcurrentDictionary<string, ExprNode?> AstCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string[]> TermListCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, HashSet<string>> TermSetCache = new(StringComparer.Ordinal);

    public static bool Evaluate(string expression, IReadOnlySet<string> activeTerms)
    {
        ArgumentNullException.ThrowIfNull(activeTerms);
        if (string.IsNullOrWhiteSpace(expression))
        {
            return true;
        }

        if (!AstCache.TryGetValue(expression, out var ast))
        {
            var tokens = Tokenize(expression);
            if (tokens.Count == 0)
            {
                ast = null;
            }
            else
            {
                var parser = new Parser(tokens);
                ast = parser.ParseOr();
                if (!parser.IsAtEnd)
                {
                    throw new ConfigurationException($"Unexpected token '{parser.Current.Value}' in boolean expression '{expression}'.");
                }
            }

            if (AstCache.Count < MaxCacheSize)
            {
                AstCache.TryAdd(expression, ast);
            }
        }

        return ast is null || ast.Evaluate(activeTerms);
    }

    public static IReadOnlyList<string> ParseTermList(string? commaSeparated)
    {
        if (string.IsNullOrWhiteSpace(commaSeparated))
        {
            return [];
        }

        if (TermListCache.TryGetValue(commaSeparated, out var cached))
        {
            return cached;
        }

        var parts = commaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (TermListCache.Count < MaxCacheSize)
        {
            TermListCache.TryAdd(commaSeparated, parts);
        }

        return parts;
    }

    internal static HashSet<string>? GetCachedTermSet(string? commaSeparated)
    {
        if (string.IsNullOrWhiteSpace(commaSeparated))
        {
            return null;
        }

        if (TermSetCache.TryGetValue(commaSeparated, out var cached))
        {
            return cached.Count == 0 ? null : cached;
        }

        var parts = ParseTermList(commaSeparated);
        var set = new HashSet<string>(parts.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < parts.Count; i++)
        {
            set.Add(parts[i]);
        }

        if (TermSetCache.Count < MaxCacheSize)
        {
            TermSetCache.TryAdd(commaSeparated, set);
        }

        return set.Count == 0 ? null : set;
    }

    private abstract class ExprNode
    {
        public abstract bool Evaluate(IReadOnlySet<string> activeTerms);
    }

    private sealed class TermNode(string term) : ExprNode
    {
        public override bool Evaluate(IReadOnlySet<string> activeTerms) => activeTerms.Contains(term);
    }

    private sealed class NotNode(ExprNode operand) : ExprNode
    {
        public override bool Evaluate(IReadOnlySet<string> activeTerms) => !operand.Evaluate(activeTerms);
    }

    private sealed class AndNode(ExprNode left, ExprNode right) : ExprNode
    {
        public override bool Evaluate(IReadOnlySet<string> activeTerms) =>
            left.Evaluate(activeTerms) && right.Evaluate(activeTerms);
    }

    private sealed class OrNode(ExprNode left, ExprNode right) : ExprNode
    {
        public override bool Evaluate(IReadOnlySet<string> activeTerms) =>
            left.Evaluate(activeTerms) || right.Evaluate(activeTerms);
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

    private sealed class Parser(List<Token> tokens)
    {
        private int _index;

        public bool IsAtEnd => _index >= tokens.Count;
        public Token Current => tokens[_index];

        public ExprNode ParseOr()
        {
            var left = ParseAnd();
            while (!IsAtEnd && (Current.Kind == TokenKind.Or || Current.Kind == TokenKind.Comma))
            {
                _index++;
                var right = ParseAnd();
                left = new OrNode(left, right);
            }

            return left;
        }

        private ExprNode ParseAnd()
        {
            var left = ParseNot();
            while (!IsAtEnd && Current.Kind == TokenKind.And)
            {
                _index++;
                var right = ParseNot();
                left = new AndNode(left, right);
            }

            return left;
        }

        private ExprNode ParseNot()
        {
            if (!IsAtEnd && Current.Kind == TokenKind.Not)
            {
                _index++;
                return new NotNode(ParseNot());
            }

            return ParsePrimary();
        }

        private ExprNode ParsePrimary()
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
                return new TermNode(term);
            }

            throw new ConfigurationException($"Unexpected token '{Current.Value}' in boolean expression.");
        }
    }
}
