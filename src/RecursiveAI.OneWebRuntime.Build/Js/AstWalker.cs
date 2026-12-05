using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneWebRuntime.Build.Js;

/// <summary>
/// Pre-order traversal of OneEcma syntax trees. The parser exposes no visitor, so children are found through the public node
/// properties (cached per node type). This runs inside the MSBuild task, which is neither trimmed nor AOT-compiled.
/// The traversal is iterative: minified code nests deeply.
/// </summary>
internal static class AstWalker
{
    private static readonly Dictionary<Type, PropertyInfo[]> ChildProps = [];

    /// <summary>Visits <paramref name="root"/> and its descendants. <paramref name="visit"/> returns false to skip a node's children.</summary>
    public static void Walk(Node root, Func<Node, bool> visit)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        var buffer = new List<Node>();
        while (stack.Count > 0)
        {
            Node n = stack.Pop();
            if (!visit(n))
            {
                continue;
            }

            buffer.Clear();
            Children(n, buffer);
            for (int i = buffer.Count - 1; i >= 0; i--)
            {
                stack.Push(buffer[i]);
            }
        }
    }

    public static void Children(Node n, List<Node> into)
    {
        Type t = n.GetType();
        PropertyInfo[] props;
        lock (ChildProps)
        {
            if (!ChildProps.TryGetValue(t, out props!))
            {
                var list = new List<PropertyInfo>();
                foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.GetIndexParameters().Length > 0 || p.Name is "Kind" or "Span")
                    {
                        continue;
                    }

                    Type pt = p.PropertyType;
                    if (typeof(Node).IsAssignableFrom(pt) || (typeof(IEnumerable).IsAssignableFrom(pt) && pt != typeof(string) && IsNodeList(pt)))
                    {
                        list.Add(p);
                    }
                }

                ChildProps[t] = props = [.. list];
            }
        }

        foreach (PropertyInfo p in props)
        {
            object? v = p.GetValue(n);
            if (v is Node c)
            {
                into.Add(c);
            }
            else if (v is IEnumerable e)
            {
                foreach (object? item in e)
                {
                    if (item is Node cn)
                    {
                        into.Add(cn);
                    }
                }
            }
        }
    }

    private static bool IsNodeList(Type t)
    {
        foreach (Type i in t.IsInterface ? [t, .. t.GetInterfaces()] : t.GetInterfaces())
        {
            if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>) && typeof(Node).IsAssignableFrom(i.GetGenericArguments()[0]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the function declares one of <paramref name="names"/> as a parameter or local, shadowing a free variable of that name.</summary>
    public static bool Declares(FunctionNode f, ICollection<string> names)
    {
        foreach (Binding b in f.Scope.Bindings)
        {
            if (names.Contains(b.Name))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>A set of text replacements over a source string, applied together.</summary>
internal sealed class TextEdits
{
    private readonly List<(int Start, int End, string Text)> _edits = [];

    public int Count => _edits.Count;

    public void Replace(int start, int end, string text) => _edits.Add((start, end, text));

    public string Apply(string source)
    {
        _edits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        var sb = new System.Text.StringBuilder(source.Length);
        int pos = 0;
        foreach (var (start, end, text) in _edits)
        {
            if (start < pos)
            {
                continue; // nested inside an edit already applied
            }

            sb.Append(source, pos, start - pos).Append(text);
            pos = end;
        }

        sb.Append(source, pos, source.Length - pos);
        return sb.ToString();
    }
}
