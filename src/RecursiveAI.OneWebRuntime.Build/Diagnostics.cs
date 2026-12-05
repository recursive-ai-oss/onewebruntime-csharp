using System;
using System.Collections.Generic;
using System.Globalization;

namespace RecursiveAI.OneWebRuntime.Build;

/// <summary>How serious a build diagnostic is.</summary>
public enum BuildSeverity
{
    /// <summary>Worth knowing; the output is complete.</summary>
    Info,

    /// <summary>The output is produced but something may not work at run time.</summary>
    Warning,

    /// <summary>The build cannot produce correct output.</summary>
    Error,
}

/// <summary>A message from the npm build step. Codes are stable and documented in <c>docs/npm-build.md</c>.</summary>
/// <param name="Code">The diagnostic id, <c>OWRN</c> followed by three digits.</param>
/// <param name="Severity">How serious it is.</param>
/// <param name="Message">What happened and what to do about it.</param>
/// <param name="File">The package file the message is about, as <c>name@version/path</c>, or null.</param>
/// <param name="Line">The 1-based line in <paramref name="File"/>, or 0.</param>
public sealed record BuildDiagnostic(string Code, BuildSeverity Severity, string Message, string? File = null, int Line = 0)
{
    /// <inheritdoc />
    public override string ToString() =>
        (File is null ? "" : File + (Line > 0 ? "(" + Line.ToString(CultureInfo.InvariantCulture) + ")" : "") + ": ") + Severity.ToString().ToLowerInvariant() + " " + Code + ": " + Message;
}

/// <summary>An error that stops the npm build step. Carries the diagnostic that explains it.</summary>
public sealed class NpmBuildException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NpmBuildException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>Creates the exception.</summary>
    public NpmBuildException(string code, string message, Exception inner)
        : base(message, inner)
    {
        Code = code;
    }

    /// <summary>Creates the exception.</summary>
    public NpmBuildException()
        : this("OWRN000", "npm build failed")
    {
    }

    /// <summary>Creates the exception.</summary>
    public NpmBuildException(string message)
        : this("OWRN000", message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public NpmBuildException(string message, Exception inner)
        : this("OWRN000", message, inner)
    {
    }

    /// <summary>The diagnostic id.</summary>
    public string Code { get; }
}

/// <summary>Collects diagnostics in the order they are reported.</summary>
internal sealed class DiagnosticBag
{
    private readonly List<BuildDiagnostic> _items = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public IReadOnlyList<BuildDiagnostic> Items => _items;

    public bool HasErrors
    {
        get
        {
            foreach (BuildDiagnostic d in _items)
            {
                if (d.Severity == BuildSeverity.Error)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void Add(string code, BuildSeverity severity, string message, string? file = null, int line = 0)
    {
        var d = new BuildDiagnostic(code, severity, message, file, line);
        if (_seen.Add(d.ToString()))
        {
            _items.Add(d);
        }
    }

    public void Warn(string code, string message, string? file = null, int line = 0) => Add(code, BuildSeverity.Warning, message, file, line);

    public void Error(string code, string message, string? file = null, int line = 0) => Add(code, BuildSeverity.Error, message, file, line);
}
