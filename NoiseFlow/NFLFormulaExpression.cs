using System;
using System.Collections.Generic;
using System.Globalization;
using PiDev.WorldFlow.Noise;

namespace PiDev.WorldFlow.Noise.Graph
{
    internal abstract class NFLFormulaExpression { }

    internal class NFLFormulaConstant : NFLFormulaExpression
    {
        public float Value;
        public NFLFormulaConstant(float value) { Value = value; }
    }

    internal class NFLFormulaVariable : NFLFormulaExpression
    {
        public string Name;
        public NFLFormulaVariable(string name) { Name = name; }
    }

    internal class NFLFormulaOperation : NFLFormulaExpression
    {
        public NFLRegisterOpcode Opcode;
        public NFLFormulaExpression Left;
        public NFLFormulaExpression Right;
        public NFLFormulaExpression Third;

        public NFLFormulaOperation(NFLRegisterOpcode opcode, NFLFormulaExpression left,
            NFLFormulaExpression right = null, NFLFormulaExpression third = null)
        {
            Opcode = opcode;
            Left = left;
            Right = right;
            Third = third;
        }
    }

    internal class NFLFormulaParseResult
    {
        public NFLFormulaExpression Expression;
        public readonly List<string> Variables = new List<string>();
        public string Error;
    }

    internal class NFLFormulaParser
    {
        private readonly string text;
        private readonly NFLFormulaParseResult result = new NFLFormulaParseResult();
        private int position;

        private NFLFormulaParser(string text) { this.text = text ?? string.Empty; }

        public static NFLFormulaParseResult Parse(string text)
        {
            var parser = new NFLFormulaParser(text);
            try
            {
                parser.result.Expression = parser.ParseExpression();
                parser.SkipWhitespace();
                if (parser.position != parser.text.Length)
                    parser.Fail("Unexpected token.");
            }
            catch (FormatException exception)
            {
                parser.result.Expression = null;
                parser.result.Error = exception.Message;
            }
            return parser.result;
        }

        private NFLFormulaExpression ParseExpression()
        {
            NFLFormulaExpression expression = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (TryConsume('+')) expression = new NFLFormulaOperation(NFLRegisterOpcode.Add, expression, ParseTerm());
                else if (TryConsume('-')) expression = new NFLFormulaOperation(NFLRegisterOpcode.Subtract, expression, ParseTerm());
                else return expression;
            }
        }

        private NFLFormulaExpression ParseTerm()
        {
            NFLFormulaExpression expression = ParseUnary();
            while (true)
            {
                SkipWhitespace();
                if (TryConsume('*')) expression = new NFLFormulaOperation(NFLRegisterOpcode.Multiply, expression, ParseUnary());
                else if (TryConsume('/')) expression = new NFLFormulaOperation(NFLRegisterOpcode.Divide, expression, ParseUnary());
                else return expression;
            }
        }

        private NFLFormulaExpression ParseUnary()
        {
            SkipWhitespace();
            if (TryConsume('+')) return ParseUnary();
            if (TryConsume('-'))
                return new NFLFormulaOperation(NFLRegisterOpcode.Multiply,
                    new NFLFormulaConstant(-1f), ParseUnary());
            return ParsePrimary();
        }

        private NFLFormulaExpression ParsePrimary()
        {
            SkipWhitespace();
            if (TryConsume('('))
            {
                NFLFormulaExpression expression = ParseExpression();
                SkipWhitespace();
                if (!TryConsume(')')) Fail("Expected closing parenthesis.");
                return expression;
            }

            if (position >= text.Length) return FailExpression("Expected a value.");
            if (char.IsDigit(text[position]) || text[position] == '.') return ParseNumber();
            if (IsIdentifierStart(text[position])) return ParseIdentifier();
            return FailExpression("Expected a number, variable, or parenthesized expression.");
        }

        private NFLFormulaExpression ParseNumber()
        {
            int start = position;
            bool hasDigits = false;
            while (position < text.Length && char.IsDigit(text[position]))
            {
                hasDigits = true;
                position++;
            }
            if (position < text.Length && text[position] == '.')
            {
                position++;
                while (position < text.Length && char.IsDigit(text[position]))
                {
                    hasDigits = true;
                    position++;
                }
            }
            if (!hasDigits) return FailExpression("Invalid number.");
            if (position < text.Length && (text[position] == 'e' || text[position] == 'E'))
            {
                position++;
                if (position < text.Length && (text[position] == '+' || text[position] == '-')) position++;
                int exponentStart = position;
                while (position < text.Length && char.IsDigit(text[position])) position++;
                if (exponentStart == position) return FailExpression("Invalid number exponent.");
            }
            string numberText = text.Substring(start, position - start);
            if (!float.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                return FailExpression("Invalid number.");
            return new NFLFormulaConstant(value);
        }

        private NFLFormulaExpression ParseIdentifier()
        {
            int start = position++;
            while (position < text.Length && IsIdentifierPart(text[position])) position++;
            string name = text.Substring(start, position - start);
            SkipWhitespace();
            if (!TryConsume('('))
            {
                foreach (string variable in result.Variables)
                    if (string.Equals(variable, name, StringComparison.OrdinalIgnoreCase))
                        return new NFLFormulaVariable(variable);
                result.Variables.Add(name);
                return new NFLFormulaVariable(name);
            }

            NFLRegisterOpcode opcode;
            int arity;
            if (!TryGetFunction(name, out opcode, out arity))
                return FailExpression("Unknown function '" + name + "'.");
            NFLFormulaExpression left = ParseExpression();
            NFLFormulaExpression right = null;
            NFLFormulaExpression third = null;
            SkipWhitespace();
            if (arity >= 2)
            {
                if (!TryConsume(',')) return FailExpression("Function '" + name + "' requires " + arity + " arguments.");
                right = ParseExpression();
                SkipWhitespace();
            }
            if (arity >= 3)
            {
                if (!TryConsume(',')) return FailExpression("Function '" + name + "' requires " + arity + " arguments.");
                third = ParseExpression();
                SkipWhitespace();
            }
            if (!TryConsume(')')) return FailExpression("Expected closing parenthesis after '" + name + "'.");
            return new NFLFormulaOperation(opcode, left, right, third);
        }

        private static bool TryGetFunction(string name, out NFLRegisterOpcode opcode, out int arity)
        {
            arity = 1;
            switch (name.ToLowerInvariant())
            {
                case "min": opcode = NFLRegisterOpcode.Min; arity = 2; return true;
                case "max": opcode = NFLRegisterOpcode.Max; arity = 2; return true;
                case "clamp": opcode = NFLRegisterOpcode.Clamp; arity = 3; return true;
                case "abs": opcode = NFLRegisterOpcode.Abs; return true;
                case "pow": opcode = NFLRegisterOpcode.Pow; arity = 2; return true;
                case "sin": opcode = NFLRegisterOpcode.Sin; return true;
                case "cos": opcode = NFLRegisterOpcode.Cos; return true;
                case "tan": opcode = NFLRegisterOpcode.Tan; return true;
                case "asin": opcode = NFLRegisterOpcode.ASin; return true;
                case "acos": opcode = NFLRegisterOpcode.ACos; return true;
                case "atan": opcode = NFLRegisterOpcode.ATan; return true;
                default: opcode = default; return false;
            }
        }

        private bool TryConsume(char value)
        {
            if (position >= text.Length || text[position] != value) return false;
            position++;
            return true;
        }

        private void SkipWhitespace()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        }

        private void Fail(string message) => throw new FormatException(message + " At character " + position + ".");

        private NFLFormulaExpression FailExpression(string message)
        {
            Fail(message);
            return null;
        }

        private static bool IsIdentifierStart(char value) => char.IsLetter(value) || value == '_';
        private static bool IsIdentifierPart(char value) => char.IsLetterOrDigit(value) || value == '_';
    }
}
