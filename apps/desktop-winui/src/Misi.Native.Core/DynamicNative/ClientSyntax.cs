using Misi.Native.Core.Experience;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.DynamicNative;

/// <summary>All diagnostics crossing the RPC boundary are fixed messages, independent of script data.</summary>
internal sealed class ClientGuard(string? message = null) : Exception(message ?? AppStrings.Current[AppStringKeys.NativeUnsupportedClientSyntaxOrCapability]);

/// <summary>Parses a closed expression language. No source or property name is passed to a JS or CLR evaluator.</summary>
internal sealed class ClientSyntax
{
    internal abstract record Expression;
    internal sealed record Literal(object? Value) : Expression;
    internal sealed record Reference(string Name) : Expression;
    internal sealed record Member(Expression Target, string Key) : Expression;
    internal sealed record Call(Expression Target, Expression[] Args) : Expression;
    internal sealed record Add(Expression Left, Expression Right) : Expression;
    internal sealed record ArrayLiteral(Expression[] Elements) : Expression;
    internal sealed record ObjectLiteral(Dictionary<string, Expression> Fields) : Expression;
    internal sealed record Lambda(string[] Parameters, Statement[] Body) : Expression;
    internal sealed record Statement(string Kind, string[] Names, Expression Value);

    private static readonly Regex Token = new(
        """\s+|//[^\r\n]*|/\*(?:[^*]|\*+[^*/])*\*+/|=>|[a-zA-Z_$][a-zA-Z_$0-9]*|-?(?:0|[1-9]\d*)(?:\.\d+)?|"(?:[^"\\\r\n]|\\.)*"|'(?:[^'\\\r\n]|\\.)*'|[{}()\[\];:,.=+]""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    private readonly List<string> tokens = [];
    private int index;
    private int depth;
    private string Current => index < tokens.Count ? tokens[index] : "";

    internal ClientSyntax(string code)
    {
        if (code.Length > 32768) throw new ClientGuard(AppStrings.Current[AppStringKeys.NativeClientSourceTooLarge]);
        var offset = 0;
        foreach (Match match in Token.Matches(code))
        {
            if (match.Index != offset || tokens.Count >= 4096) throw new ClientGuard();
            offset += match.Length;
            if (!char.IsWhiteSpace(match.Value[0]) && match.Value[0] != '/') tokens.Add(match.Value);
        }
        if (offset != code.Length) throw new ClientGuard();
    }

    private bool Take(string expected)
    {
        if (Current != expected) return false;
        index++;
        return true;
    }

    private void Require(string expected)
    {
        if (!Take(expected)) throw new ClientGuard();
    }

    private string Identifier()
    {
        var name = Current;
        if (name.Length == 0 || !(char.IsAsciiLetter(name[0]) || name[0] is '_' or '$'))
            throw new ClientGuard();
        index++;
        return name;
    }

    private string StringLiteral()
    {
        var token = tokens[index++];
        var text = new StringBuilder();
        for (var i = 1; i < token.Length - 1; i++)
        {
            if (token[i] != '\\') text.Append(token[i]);
            else text.Append(token[++i] switch
            {
                '"' => '"', '\'' => '\'', '\\' => '\\', 'n' => '\n', 'r' => '\r', 't' => '\t',
                _ => throw new ClientGuard()
            });
        }
        return text.ToString();
    }

    internal Statement[] Parse()
    {
        var body = Statements();
        if (Current != "") throw new ClientGuard();
        return body;
    }

    private Statement[] Statements()
    {
        var statements = new List<Statement>();
        while (Current is not ("" or "}"))
        {
            if (Take(";")) continue;
            var kind = "expression";
            string[] names = [];
            if (Take("return")) kind = "return";
            else if (Take("throw")) kind = "throw";
            else if (Take("const"))
            {
                if (Take("["))
                {
                    kind = "unpack";
                    names = Sequence("]", Identifier);
                }
                else
                {
                    kind = "const";
                    names = [Identifier()];
                }
                Require("=");
            }
            else if (Take("function"))
            {
                var name = Identifier();
                statements.Add(new("const", [name], Function()));
                continue;
            }
            statements.Add(new(kind, names, ReadExpression()));
            Take(";");
        }
        return statements.ToArray();
    }

    private T[] Sequence<T>(string end, Func<T> item)
    {
        var values = new List<T>();
        while (!Take(end))
        {
            values.Add(item());
            if (Take(end)) break;
            Require(",");
        }
        return values.ToArray();
    }

    private Statement[] Block()
    {
        if (++depth > 40) throw new ClientGuard();
        Require("{");
        var body = Statements();
        Require("}");
        depth--;
        return body;
    }

    private Lambda Function()
    {
        Require("(");
        var parameters = Sequence(")", Identifier);
        return new(parameters, Block());
    }

    private Lambda Arrow(string[] names) =>
        new(names, Current == "{" ? Block() : [new("return", [], ReadExpression())]);

    private Expression ReadExpression()
    {
        if (++depth > 40) throw new ClientGuard();
        var result = Operand();
        while (Take("+")) result = new Add(result, Operand());
        depth--;
        return result;
    }

    private Expression Operand()
    {
        Take("await");
        Take("void");
        var result = Primary();
        while (true)
        {
            if (Take(".")) result = new Member(result, Identifier());
            else if (Take("(")) result = new Call(result, Sequence(")", ReadExpression));
            else return result;
        }
    }

    private Expression Primary()
    {
        if (Take("null")) return new Literal(null);
        if (Take("true")) return new Literal(true);
        if (Take("false")) return new Literal(false);
        if (Current.StartsWith('"') || Current.StartsWith('\'')) return new Literal(StringLiteral());
        if (double.TryParse(Current, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            double.IsFinite(number))
        {
            index++;
            return new Literal(number);
        }
        if (Take("[")) return new ArrayLiteral(Sequence("]", ReadExpression));
        if (Take("{"))
        {
            var fields = new Dictionary<string, Expression>();
            while (!Take("}"))
            {
                Take("async");
                var key = Current.StartsWith('"') || Current.StartsWith('\'') ? StringLiteral() : Identifier();
                Expression value = Current == "(" ? Function() : Take(":") ? ReadExpression() : new Reference(key);
                if (!fields.TryAdd(key, value)) throw new ClientGuard();
                if (Take("}")) break;
                Require(",");
            }
            return new ObjectLiteral(fields);
        }
        Take("async");
        if (Take("function")) return Function();
        if (Take("("))
        {
            var args = Sequence(")", ReadExpression);
            if (Take("=>")) return Arrow(args.Select(x => x is Reference r ? r.Name : throw new ClientGuard()).ToArray());
            return args.Length == 1 ? args[0] : throw new ClientGuard();
        }
        if (Take("new")) Require("Error");
        else
        {
            var id = Identifier();
            return Take("=>") ? Arrow([id]) : new Reference(id);
        }
        Require("(");
        return new Call(new Reference("Error"), Sequence(")", ReadExpression));
    }
}
