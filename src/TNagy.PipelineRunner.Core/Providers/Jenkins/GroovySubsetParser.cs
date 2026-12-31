using System.Text;

namespace TNagy.PipelineRunner.Providers.Jenkins;

/// <summary>
/// A generic node of the Groovy subset used by declarative Jenkinsfiles: a call or assignment with
/// arguments and an optional block, for example <c>sh 'make'</c>, <c>stage('Build') { ... }</c> or <c>GREETING = 'hi'</c>.
/// </summary>
internal sealed class GroovyNode
{
    public required string Name { get; init; }
    public List<GroovyArg> Args { get; } = [];
    public List<GroovyNode>? Block { get; set; }
}

/// <param name="Key">Named-argument key (<c>script:</c>), or null for a positional argument.</param>
/// <param name="Value">String content, identifier text, or <c>name()</c> for a call such as <c>credentials('x')</c>.</param>
internal sealed record GroovyArg(string? Key, string Value);

internal enum TokenKind { Word, String, Punct, Newline, End }

internal readonly record struct Token(TokenKind Kind, string Text);

/// <summary>
/// Parses the subset of Groovy that declarative pipelines use. Unknown syntax is skipped rather than
/// rejected, so the provider can report what it could not translate.
/// </summary>
internal static class GroovySubsetParser
{
    public static List<GroovyNode> Parse(string text) => new TokenParser(Tokenize(text)).ParseStatements(untilBrace: false);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is ' ' or '\t' or '\r') { i++; continue; }
            if (c == '\n') { tokens.Add(new Token(TokenKind.Newline, "\n")); i++; continue; }
            if (c == '/' && Next(text, i) == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && Next(text, i) == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }
            if (c is '\'' or '"')
            {
                var (value, after) = ReadString(text, i);
                tokens.Add(new Token(TokenKind.String, value));
                i = after;
                continue;
            }
            if ("{}()[],:=;".Contains(c))
            {
                tokens.Add(new Token(TokenKind.Punct, c.ToString()));
                i++;
                continue;
            }
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '-')) i++;
                tokens.Add(new Token(TokenKind.Word, text[start..i]));
                continue;
            }
            i++; // operators and other characters are not part of the subset
        }
        tokens.Add(new Token(TokenKind.End, ""));
        return tokens;
    }

    private static char? Next(string text, int i) => i + 1 < text.Length ? text[i + 1] : null;

    private static (string Value, int After) ReadString(string text, int start)
    {
        var quote = text[start];
        var triple = start + 2 < text.Length && text[start + 1] == quote && text[start + 2] == quote;
        var i = start + (triple ? 3 : 1);
        var builder = new StringBuilder();
        while (i < text.Length)
        {
            if (triple && IsTripleEnd(text, i, quote)) return (builder.ToString(), i + 3);
            if (!triple && text[i] == quote) return (builder.ToString(), i + 1);
            if (text[i] == '\\' && i + 1 < text.Length)
            {
                builder.Append(text[i + 1] switch { 'n' => '\n', 't' => '\t', var other => other });
                i += 2;
                continue;
            }
            builder.Append(text[i]);
            i++;
        }
        return (builder.ToString(), text.Length);
    }

    private static bool IsTripleEnd(string text, int i, char quote) =>
        i + 2 < text.Length && text[i] == quote && text[i + 1] == quote && text[i + 2] == quote;

    private sealed class TokenParser(List<Token> tokens)
    {
        private int _position;

        public List<GroovyNode> ParseStatements(bool untilBrace)
        {
            var nodes = new List<GroovyNode>();
            while (true)
            {
                var token = Peek();
                if (token.Kind == TokenKind.End) break;
                if (token.Kind == TokenKind.Newline || IsPunct(token, ";"))
                {
                    Advance();
                }
                else if (IsPunct(token, "}"))
                {
                    Advance();
                    if (untilBrace) break;
                }
                else if (token.Kind == TokenKind.Word)
                {
                    nodes.Add(ParseStatement());
                }
                else
                {
                    Advance();
                }
            }
            return nodes;
        }

        private GroovyNode ParseStatement()
        {
            var node = new GroovyNode { Name = Advance().Text };

            if (IsPunct(Peek(), "="))
            {
                Advance();
                if (ParseValue() is { } assigned) node.Args.Add(new GroovyArg(null, assigned));
                return node;
            }

            if (IsPunct(Peek(), "("))
            {
                Advance();
                node.Args.AddRange(ParseParenArguments());
            }

            while (IsValueStart(Peek()) && ParseValue() is { } value)
                node.Args.Add(new GroovyArg(null, value));

            if (IsPunct(Peek(), "{"))
            {
                Advance();
                node.Block = ParseStatements(untilBrace: true);
            }
            return node;
        }

        private List<GroovyArg> ParseParenArguments()
        {
            var args = new List<GroovyArg>();
            while (true)
            {
                var token = Peek();
                if (token.Kind == TokenKind.End) break;
                if (token.Kind == TokenKind.Newline || IsPunct(token, ",")) { Advance(); continue; }
                if (IsPunct(token, ")")) { Advance(); break; }

                string? key = null;
                if (token.Kind == TokenKind.Word && IsPunct(PeekAt(1), ":"))
                {
                    key = token.Text;
                    Advance();
                    Advance();
                }
                if (ParseValue() is { } value)
                    args.Add(new GroovyArg(key, value));
                else
                    Advance();
            }
            return args;
        }

        private string? ParseValue()
        {
            var token = Peek();
            if (token.Kind == TokenKind.String)
            {
                Advance();
                return token.Text;
            }
            if (token.Kind == TokenKind.Word)
            {
                Advance();
                if (IsPunct(Peek(), "("))
                {
                    Advance();
                    ParseParenArguments();
                    return token.Text + "()";
                }
                return token.Text;
            }
            if (IsPunct(token, "["))
            {
                // List literals are not interpreted; they are skipped and read as "[]".
                Advance();
                while (Peek().Kind != TokenKind.End && !IsPunct(Peek(), "]")) Advance();
                if (Peek().Kind != TokenKind.End) Advance();
                return "[]";
            }
            return null;
        }

        private static bool IsValueStart(Token token) =>
            token.Kind is TokenKind.String or TokenKind.Word || IsPunct(token, "[");

        private static bool IsPunct(Token token, string text) => token.Kind == TokenKind.Punct && token.Text == text;

        private Token Peek() => PeekAt(0);

        private Token PeekAt(int offset) => tokens[Math.Min(_position + offset, tokens.Count - 1)];

        private Token Advance()
        {
            var token = tokens[_position];
            if (_position < tokens.Count - 1) _position++;
            return token;
        }
    }
}
