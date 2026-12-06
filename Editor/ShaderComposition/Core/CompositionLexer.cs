using System.Collections.Generic;
using System.Text;

namespace InfinityTech.Rendering.ShaderComposition
{
    internal enum ECompositionToken
    {
        Identifier = 0,
        String = 1,
        Number = 2,
        Symbol = 3,
        End = 4
    }

    // One token of a composition source and where it starts.
    internal readonly struct CompositionToken
    {
        internal readonly ECompositionToken kind;
        internal readonly string text;
        internal readonly CompositionLocation location;

        internal CompositionToken(ECompositionToken kind, string text, CompositionLocation location)
        {
            this.kind = kind;
            this.text = text;
            this.location = location;
        }

        internal bool Is(ECompositionToken expectedKind, string expectedText)
        {
            return kind == expectedKind && text == expectedText;
        }
    }

    // Splits a composition source into identifiers, strings, numbers and the symbols { } ( ) , ; = ||.
    internal static class CompositionLexer
    {
        // Repeat groups substitute their index for this placeholder inside identifiers and strings.
        internal const string IndexPlaceholder = "{i}";

        internal static List<CompositionToken> Tokenize(string path, string text, CompositionDiagnostics diagnostics)
        {
            var tokens = new List<CompositionToken>();
            int position = 0;
            int line = 1;
            int column = 1;
            int length = text.Length;

            while (position < length)
            {
                char current = text[position];

                // Whitespace

                if (current == '\n')
                {
                    position += 1;
                    line += 1;
                    column = 1;
                    continue;
                }
                if (char.IsWhiteSpace(current))
                {
                    position += 1;
                    column += 1;
                    continue;
                }

                // Comments

                if (current == '/' && position + 1 < length && text[position + 1] == '/')
                {
                    while (position < length && text[position] != '\n')
                    {
                        position += 1;
                    }
                    continue;
                }
                if (current == '/' && position + 1 < length && text[position + 1] == '*')
                {
                    var commentStart = new CompositionLocation(path, line, column);
                    position += 2;
                    column += 2;
                    bool closed = false;
                    while (position < length)
                    {
                        if (text[position] == '*' && position + 1 < length && text[position + 1] == '/')
                        {
                            position += 2;
                            column += 2;
                            closed = true;
                            break;
                        }
                        if (text[position] == '\n')
                        {
                            line += 1;
                            column = 1;
                        }
                        else
                        {
                            column += 1;
                        }
                        position += 1;
                    }
                    if (!closed)
                    {
                        diagnostics.Error(commentStart, "unterminated block comment");
                    }
                    continue;
                }

                var location = new CompositionLocation(path, line, column);

                // Strings

                if (current == '"')
                {
                    var builder = new StringBuilder();
                    position += 1;
                    column += 1;
                    bool closed = false;
                    while (position < length)
                    {
                        char character = text[position];
                        if (character == '"')
                        {
                            position += 1;
                            column += 1;
                            closed = true;
                            break;
                        }
                        if (character == '\n')
                        {
                            break;
                        }
                        if (character == '\\' && position + 1 < length && (text[position + 1] == '"' || text[position + 1] == '\\'))
                        {
                            builder.Append(text[position + 1]);
                            position += 2;
                            column += 2;
                            continue;
                        }
                        builder.Append(character);
                        position += 1;
                        column += 1;
                    }
                    if (!closed)
                    {
                        diagnostics.Error(location, "unterminated string");
                    }
                    tokens.Add(new CompositionToken(ECompositionToken.String, builder.ToString(), location));
                    continue;
                }

                // Numbers

                if (char.IsDigit(current) || (current == '-' && position + 1 < length && (char.IsDigit(text[position + 1]) || text[position + 1] == '.'))
                    || (current == '.' && position + 1 < length && char.IsDigit(text[position + 1])))
                {
                    int start = position;
                    position += 1;
                    while (position < length && (char.IsDigit(text[position]) || text[position] == '.'))
                    {
                        position += 1;
                    }
                    if (position < length && (text[position] == 'e' || text[position] == 'E'))
                    {
                        int exponent = position + 1;
                        if (exponent < length && (text[exponent] == '+' || text[exponent] == '-'))
                        {
                            exponent += 1;
                        }
                        if (exponent < length && char.IsDigit(text[exponent]))
                        {
                            position = exponent;
                            while (position < length && char.IsDigit(text[position]))
                            {
                                position += 1;
                            }
                        }
                    }
                    string number = text.Substring(start, position - start);
                    column += position - start;
                    tokens.Add(new CompositionToken(ECompositionToken.Number, number, location));
                    continue;
                }

                // Identifiers

                if (IsIdentifierStart(current))
                {
                    var builder = new StringBuilder();
                    while (position < length)
                    {
                        char character = text[position];
                        if (IsIdentifierPart(character))
                        {
                            builder.Append(character);
                            position += 1;
                            column += 1;
                            continue;
                        }
                        if (character == '{' && string.CompareOrdinal(text, position, IndexPlaceholder, 0, IndexPlaceholder.Length) == 0)
                        {
                            builder.Append(IndexPlaceholder);
                            position += IndexPlaceholder.Length;
                            column += IndexPlaceholder.Length;
                            continue;
                        }
                        break;
                    }
                    tokens.Add(new CompositionToken(ECompositionToken.Identifier, builder.ToString(), location));
                    continue;
                }

                // Symbols

                if (current == '|' && position + 1 < length && text[position + 1] == '|')
                {
                    tokens.Add(new CompositionToken(ECompositionToken.Symbol, "||", location));
                    position += 2;
                    column += 2;
                    continue;
                }
                if (current == '{' || current == '}' || current == '(' || current == ')' || current == ',' || current == ';' || current == '=')
                {
                    tokens.Add(new CompositionToken(ECompositionToken.Symbol, current.ToString(), location));
                    position += 1;
                    column += 1;
                    continue;
                }

                diagnostics.Error(location, "unexpected character '" + current + "'");
                position += 1;
                column += 1;
            }

            tokens.Add(new CompositionToken(ECompositionToken.End, string.Empty, new CompositionLocation(path, line, column)));
            return tokens;
        }

        private static bool IsIdentifierStart(char character)
        {
            return character == '_' || (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z');
        }

        private static bool IsIdentifierPart(char character)
        {
            return IsIdentifierStart(character) || (character >= '0' && character <= '9');
        }
    }
}
